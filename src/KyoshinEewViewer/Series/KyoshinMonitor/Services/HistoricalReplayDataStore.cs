using KyoshinEewViewer.Core;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed record StoredHistoricalData<T>(HistoricalReplayHypocenter Earthquake, T Data);

internal sealed class HistoricalReplayDataStore
{
	internal const string TohokuEventId = "20110311144618";
	internal const string RealtimeEewDirectory = "realtime-eew";
	public static HistoricalReplayDataStore Default { get; } = new();
	internal static HistoricalReplayDataStore Disabled { get; } = new(enabled: false);
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
	};
	private readonly string[] _roots;
	internal bool IsEnabled => _roots.Length > 0;

	public HistoricalReplayDataStore(string? directory = null, bool enabled = true)
	{
		_roots = !enabled ? [] : directory != null ? [Path.GetFullPath(directory)] : new[]
		{
			Path.Combine(AppContext.BaseDirectory, "HistoricalData"),
			Path.Combine(PlatformDirectories.ApplicationData, "HistoricalData"),
		}.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	internal static string EventDirectory(DateTime time) => time.Year == 2011 && time.Month == 3 && time.Day == 11 && time.Hour == 14 && time.Minute == 46
		? "20110311-tohoku" : time.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
	internal static bool TryParseEventId(string eventId, out DateTime time)
		=> DateTime.TryParseExact(eventId, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
	internal static string EarthquakePath(string eventId)
		=> TryParseEventId(eventId, out var time)
			? $"{EventDirectory(time)}/earthquake-{eventId}.json.gz" : throw new ArgumentException("Invalid earthquake ID.", nameof(eventId));
	internal static string ImagePath(HistoricalReplayHypocenter earthquake, Uri source)
		=> $"{EventDirectory(earthquake.OccurrenceTime)}/tsunami-images/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source.AbsoluteUri)))}.png";
	public bool Contains(string relativePath) => _roots.Any(root => File.Exists(Resolve(root, relativePath)));

	public async Task<T?> ReadEventAsync<T>(HistoricalReplayHypocenter earthquake, string filename, CancellationToken token)
	{
		var stored = await ReadAsync<StoredHistoricalData<T>>($"{EventDirectory(earthquake.OccurrenceTime)}/{filename}", token);
		return stored != null && Matches(stored.Earthquake, earthquake) ? stored.Data : default;
	}

	public Task<bool> WriteEventAsync<T>(HistoricalReplayHypocenter earthquake, string filename, T data, CancellationToken token)
		=> WriteAsync($"{EventDirectory(earthquake.OccurrenceTime)}/{filename}", new StoredHistoricalData<T>(earthquake, data), token);

	internal Task<bool> WriteRealtimeEewArchiveAsync(HistoricalReplayHypocenter earthquake, JmaEewArchive archive, CancellationToken token)
		=> WriteAsync($"{RealtimeEewDirectory}/{RealtimeEewArchiveRecorder.ArchiveFilename(archive.Reports[0].Id)}",
			new StoredHistoricalData<JmaEewArchive>(earthquake, archive), token);

	internal async Task<JmaEewArchive?> ReadRealtimeEewArchiveAsync(string eventId, CancellationToken token)
	{
		if (string.IsNullOrWhiteSpace(eventId))
			return null;
		var stored = await ReadAsync<StoredHistoricalData<JmaEewArchive>>(
			$"{RealtimeEewDirectory}/{RealtimeEewArchiveRecorder.ArchiveFilename(eventId)}", token);
		return stored?.Data is { Reports.Length: > 0 } archive &&
			archive.Reports.Any(report => string.Equals(report.Id, eventId, StringComparison.Ordinal))
			? archive : null;
	}

	internal async Task<JmaEewArchive?> ReadRealtimeEewArchiveAsync(HistoricalReplayHypocenter earthquake, CancellationToken token)
	{
		foreach (var stored in await ReadRealtimeEewArchivesAsync(DateTime.MinValue, DateTime.MaxValue, token))
			if (Matches(stored.Earthquake, earthquake))
				return stored.Data;
		return null;
	}

	internal async Task<StoredHistoricalData<JmaEewArchive>[]> ReadRealtimeEewArchivesAsync(DateTime start, DateTime end, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		var filenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var root in _roots)
		{
			try
			{
				var directory = Path.Combine(root, RealtimeEewDirectory);
				if (!Directory.Exists(directory))
					continue;
				foreach (var path in Directory.EnumerateFiles(directory, "eew-realtime-*.json.gz", SearchOption.TopDirectoryOnly))
					filenames.Add(Path.GetFileName(path));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		}

		var archives = new List<StoredHistoricalData<JmaEewArchive>>();
		foreach (var filename in filenames)
		{
			token.ThrowIfCancellationRequested();
			if (await ReadAsync<StoredHistoricalData<JmaEewArchive>>($"{RealtimeEewDirectory}/{filename}", token) is not
				{ Data.Reports.Length: > 0 } stored)
				continue;
			if (stored.Earthquake.OccurrenceTime < start || stored.Earthquake.OccurrenceTime > end)
				continue;
			archives.Add(stored);
		}
		return archives
			.GroupBy(stored => stored.Data.Reports[0].Id, StringComparer.Ordinal)
			.Select(group => group.OrderByDescending(stored => stored.Data.Reports.Length).First())
			.OrderByDescending(stored => stored.Earthquake.OccurrenceTime)
			.ToArray();
	}

	public async Task<T?> ReadAsync<T>(string relativePath, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		foreach (var root in _roots)
		{
			try
			{
				await using var input = File.OpenRead(Resolve(root, relativePath));
				await using var gzip = new GZipStream(input, CompressionMode.Decompress);
				return await JsonSerializer.DeserializeAsync<T>(gzip, JsonOptions, token);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { }
		}
		return default;
	}

	public async Task<bool> WriteAsync<T>(string relativePath, T data, CancellationToken token)
	{
		foreach (var root in _roots)
		{
			var path = Resolve(root, relativePath);
			var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				await using (var output = File.Create(temporary))
				await using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
					await JsonSerializer.SerializeAsync(gzip, data, JsonOptions, token);
				token.ThrowIfCancellationRequested();
				File.Move(temporary, path, overwrite: true);
				return true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
			finally { TryDeleteTemporary(temporary); }
		}
		return false;
	}

	public async Task<byte[]?> ReadImageAsync(HistoricalReplayHypocenter earthquake, Uri source, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		foreach (var root in _roots)
		{
			try
			{
				var path = Resolve(root, ImagePath(earthquake, source));
				if (new FileInfo(path).Length is > 0 and <= 8 * 1024 * 1024)
				{
					var bytes = await File.ReadAllBytesAsync(path, token);
					if (IsPng(bytes))
						return bytes;
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		}
		return null;
	}

	public async Task<bool> WriteImageAsync(HistoricalReplayHypocenter earthquake, Uri source, byte[] bytes, CancellationToken token)
	{
		if (bytes.Length > 8 * 1024 * 1024 || !IsPng(bytes))
			return false;
		foreach (var root in _roots)
		{
			var path = Resolve(root, ImagePath(earthquake, source));
			var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				await File.WriteAllBytesAsync(temporary, bytes, token);
				token.ThrowIfCancellationRequested();
				File.Move(temporary, path, overwrite: true);
				return true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
			finally { TryDeleteTemporary(temporary); }
		}
		return false;
	}

	private static bool IsPng(byte[] data) => data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
	private static bool Matches(HistoricalReplayHypocenter stored, HistoricalReplayHypocenter requested)
		=> new JmaWaveformEvent(stored.OccurrenceTime, stored.OccurrenceTime.Second != 0, stored.Place, stored.Magnitude).Matches(requested);
	private static string Resolve(string root, string relativePath)
	{
		var path = Path.GetFullPath(Path.Combine(root, relativePath));
		if (!path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("Historical data must stay inside its data directory.", nameof(relativePath));
		return path;
	}
	private static void TryDeleteTemporary(string path)
	{
		try { File.Delete(path); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
	}
}
