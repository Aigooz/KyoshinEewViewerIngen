using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinMonitorLib;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed record JmaWaveformCandidate(Uri Source, DateTime Time);
internal sealed record JmaWaveformStationLink(Uri Source, string Name, string Region, bool HasTimingWarning);
internal sealed record JmaWaveformEvent(DateTime Time, bool HasSeconds, string? Place, float? Magnitude)
{
	public bool Matches(HistoricalReplayHypocenter earthquake)
		=> (HasSeconds && earthquake.OccurrenceTime.Second != 0
			? Math.Abs((Time - earthquake.OccurrenceTime).TotalSeconds) <= 2
			: Time.Ticks / TimeSpan.TicksPerMinute == earthquake.OccurrenceTime.Ticks / TimeSpan.TicksPerMinute) &&
			(string.IsNullOrWhiteSpace(Place) || string.IsNullOrWhiteSpace(earthquake.Place) ||
				Place.Normalize(NormalizationForm.FormKC).Trim() == earthquake.Place.Normalize(NormalizationForm.FormKC).Trim()) &&
			(Magnitude == null || earthquake.Magnitude == null || Math.Abs(Magnitude.Value - earthquake.Magnitude.Value) <= 0.3);
}
internal sealed record LocalWaveformImportResult(int Imported, int Duplicates, int Rejected, int TotalFiles);

internal sealed class JmaStationWaveformService(HttpClient client, Uri? archiveRoot = null, HistoricalReplayDataStore? dataStore = null)
{
	private readonly HistoricalReplayDataStore _dataStore = dataStore ?? (archiveRoot == null ? HistoricalReplayDataStore.Default : HistoricalReplayDataStore.Disabled);
	private readonly Uri _root = archiveRoot ?? new("https://www.data.jma.go.jp/eqev/data/kyoshin/jishin/");
	private readonly SemaphoreSlim _gate = new(1, 1);
	private (DateTime Fetched, JmaWaveformCandidate[] Events)? _index;
	// Persist reduced bins only, not the much larger raw acceleration CSV files.
	private readonly Dictionary<Uri, (JmaWaveformEvent Event, StationWaveformArchive Archive)> _cache = [];
	private const int MaxLocalImportFiles = 1000;
	private const long MaxLocalImportBytes = 512L * 1024 * 1024;

	public async Task<StationWaveformArchive?> FindAsync(HistoricalReplayHypocenter earthquake,
		IProgress<(int Completed, int Total)>? progress, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			if (!_dataStore.IsEnabled)
				foreach (var item in _cache.Values)
					if (item.Event.Matches(earthquake))
						return item.Archive;
			var savedArchive = NormalizeArchive(await _dataStore.ReadEventAsync<StationWaveformArchive>(earthquake, "waveforms-v1.json.gz", cancellationToken));
			if (savedArchive is { PublishedStationCount: > 0 } && savedArchive.JmaStationCount >= savedArchive.PublishedStationCount)
			{
				progress?.Report((savedArchive.Stations.Length, savedArchive.PublishedStationCount));
				return savedArchive;
			}
			if (_index == null || DateTime.UtcNow - _index.Value.Fetched > TimeSpan.FromHours(1))
			{
				var source = new Uri(_root, "index.html");
				try
				{
					_index = (DateTime.UtcNow, ParseIndex(await FetchTextAsync(source, cancellationToken) ?? "", source));
				}
				catch (Exception ex) when ((ex is HttpRequestException or IOException) && savedArchive is { Stations.Length: > 0 })
				{
					return savedArchive;
				}
			}
			var candidates = _index.Value.Events.Where(c =>
				c.Time.Ticks / TimeSpan.TicksPerMinute == earthquake.OccurrenceTime.Ticks / TimeSpan.TicksPerMinute).Take(2).ToArray();
			if (candidates.Length != 1)
				return savedArchive;
			var candidate = candidates[0];
			if (_cache.TryGetValue(candidate.Source, out var cached))
			{
				if (!cached.Event.Matches(earthquake))
					return null;
				if (savedArchive is not { IsLocalImport: true })
					return cached.Archive;
				var mergedStations = cached.Archive.Stations.Concat(savedArchive.Stations)
					.GroupBy(s => s.Code, StringComparer.Ordinal)
					.Select(group => group.OrderByDescending(s => s.Source.Scheme is "http" or "https").First())
					.OrderBy(s => s.Code, StringComparer.Ordinal).ToArray();
				return new StationWaveformArchive(candidate.Source, mergedStations, cached.Archive.PublishedStationCount, true);
			}

			string? html;
			try { html = await FetchTextAsync(candidate.Source, cancellationToken); }
			catch (Exception ex) when ((ex is HttpRequestException or IOException) && savedArchive is { Stations.Length: > 0 }) { return savedArchive; }
			if (html == null)
				return savedArchive;
			var eventMetadata = ParseEvent(html);
			if (eventMetadata?.Matches(earthquake) != true)
				return savedArchive;
			var links = ParseStationLinks(html, candidate.Source).ToList();
			var document = new HtmlParser().ParseDocument(html);
			var additionalIndexPages = document.QuerySelectorAll("a[href]")
				.Select(a => Uri.TryCreate(candidate.Source, a.GetAttribute("href"), out var u) ? u : null)
				.OfType<Uri>().Where(u => u.Host == _root.Host && u.AbsolutePath.StartsWith(new Uri(candidate.Source, ".").AbsolutePath, StringComparison.Ordinal) &&
					Regex.IsMatch(u.AbsolutePath, @"/index[2-9]\.html$")).Distinct().Take(4).ToArray();
			var additionalPages = await Task.WhenAll(additionalIndexPages.Select(async uri =>
			{
				var html = await FetchTextAsync(uri, cancellationToken);
				return html == null ? Array.Empty<JmaWaveformStationLink>() : ParseStationLinks(html, uri);
			}));
			foreach (var pageLinks in additionalPages)
				links.AddRange(pageLinks);
			links = links.DistinctBy(l => l.Source).ToList();
			progress?.Report((0, links.Count));
			var stations = new ConcurrentBag<StationWaveform>(savedArchive?.Stations ?? []);
			var knownSources = stations.Select(s => s.Source).ToHashSet();
			var missingLinks = links.Where(l => !knownSources.Contains(l.Source)).ToArray();
			var completed = stations.Count;
			Exception? failure = null;
			progress?.Report((completed, links.Count));
			await Parallel.ForEachAsync(missingLinks, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken }, async (link, token) =>
			{
				try
				{
					if (await FetchTextAsync(link.Source, token) is { } csv)
					{
						var waveform = ParseWaveform(csv, link);
						// A record must overlap this event, not an adjacent event on the same day.
						if (waveform.StartTime < earthquake.OccurrenceTime.AddMinutes(15) && waveform.EndTime > earthquake.OccurrenceTime.AddMinutes(-2))
							stations.Add(waveform);
					}
				}
				catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException || ex is OperationCanceledException && !token.IsCancellationRequested)
				{
					Interlocked.CompareExchange(ref failure, ex, null);
				}
				finally { progress?.Report((Interlocked.Increment(ref completed), links.Count)); }
			});
			if (stations.IsEmpty)
			{
				if (failure != null)
					throw new IOException("JMA station waveforms could not be loaded.", failure);
				return savedArchive;
			}
			var archiveStations = stations
				.GroupBy(s => s.Code, StringComparer.Ordinal)
				.Select(group => group.OrderByDescending(s => s.Source.Scheme is "http" or "https").First())
				.OrderBy(s => s.Code).ToArray();
			var archive = new StationWaveformArchive(candidate.Source, archiveStations, links.Count,
				savedArchive?.IsLocalImport == true || archiveStations.Any(s => s.Source.Scheme == "local-import"));
			await _dataStore.WriteEventAsync(earthquake, "waveforms-v1.json.gz", archive, cancellationToken);
			if (archiveStations.Length == links.Count)
			{
				if (_cache.Count >= 2)
					_cache.Remove(_cache.Keys.First());
				_cache[candidate.Source] = (eventMetadata, archive);
			}
			return archive;
		}
		finally { _gate.Release(); }
	}

	public async Task<LocalWaveformImportResult> ImportLocalCsvFilesAsync(HistoricalReplayHypocenter earthquake,
		IReadOnlyList<string> filePaths, CancellationToken cancellationToken)
	{
		if (filePaths.Count > MaxLocalImportFiles)
			throw new IOException($"Select no more than {MaxLocalImportFiles} CSV files at once.");
		await _gate.WaitAsync(cancellationToken);
		try
		{
			var archive = NormalizeArchive(await _dataStore.ReadEventAsync<StationWaveformArchive>(earthquake, "waveforms-v1.json.gz", cancellationToken));
			var stations = (archive?.Stations ?? []).ToDictionary(s => s.Code, StringComparer.Ordinal);
			var totalBytes = 0L;
			var imported = 0;
			var duplicates = 0;
			var rejected = 0;
			foreach (var path in filePaths)
			{
				cancellationToken.ThrowIfCancellationRequested();
				try
				{
					var info = new FileInfo(path);
					if (!info.Exists || info.Length is <= 0 or > 32 * 1024 * 1024 ||
						(totalBytes += info.Length) > MaxLocalImportBytes)
					{
						rejected++;
						continue;
					}
					var csv = DecodeCsv(await File.ReadAllBytesAsync(path, cancellationToken));
					var fileName = Path.GetFileName(path);
					var source = new Uri($"local-import://jma/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path))))}");
					var waveform = ParseWaveform(csv, new JmaWaveformStationLink(source,
						Path.GetFileNameWithoutExtension(fileName), "Local import", false));
					if (!IsRelevantToEarthquake(waveform, earthquake))
					{
						rejected++;
						continue;
					}
					if (!stations.TryAdd(waveform.Code, waveform))
					{
						duplicates++;
						continue;
					}
					imported++;
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
				{
					rejected++;
				}
			}

			if (imported > 0)
			{
				var combined = stations.Values.OrderBy(s => s.Code, StringComparer.Ordinal).ToArray();
				var updatedArchive = new StationWaveformArchive(archive?.Source ?? new Uri("local-import://jma/"), combined,
					archive?.PublishedStationCount ?? 0, true);
				if (!await _dataStore.WriteEventAsync(earthquake, "waveforms-v1.json.gz", updatedArchive, cancellationToken))
					throw new IOException("Imported station waveforms could not be saved to the historical replay cache.");
			}
			return new(imported, duplicates, rejected, filePaths.Count);
		}
		finally { _gate.Release(); }
	}

	internal static bool IsRelevantToEarthquake(StationWaveform waveform, HistoricalReplayHypocenter earthquake)
		=> waveform.StartTime < earthquake.OccurrenceTime.AddMinutes(15) && waveform.EndTime > earthquake.OccurrenceTime.AddMinutes(-2);

	private async Task<string?> FetchTextAsync(Uri uri, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(20));
		using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		if (response.StatusCode == HttpStatusCode.NotFound)
			return null;
		response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength > 32 * 1024 * 1024)
			throw new IOException("JMA waveform exceeds the supported size.");
		using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
		using var output = new MemoryStream();
		var buffer = new byte[81920];
		int read;
		while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0)
		{
			if (output.Length + read > 32 * 1024 * 1024)
				throw new IOException("JMA waveform exceeds the supported size.");
			output.Write(buffer, 0, read);
		}
		return DecodeCsv(output.ToArray());
	}

	private static string DecodeCsv(byte[] bytes)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		try { return new UTF8Encoding(false, true).GetString(bytes); }
		catch (DecoderFallbackException) { return Encoding.GetEncoding(932).GetString(bytes); }
	}

	internal static JmaWaveformCandidate[] ParseIndex(string html, Uri source)
	{
		var document = new HtmlParser().ParseDocument(html);
		var events = new List<JmaWaveformCandidate>();
		foreach (var link in document.QuerySelectorAll("a[href]"))
		{
			var text = link.TextContent.Normalize(NormalizationForm.FormKC);
			var match = Regex.Match(text, @"(\d{4})年\s*(\d{1,2})月\s*(\d{1,2})日\s*(\d{1,2})時\s*(\d{1,2})分");
			if (!match.Success || !Uri.TryCreate(source, link.GetAttribute("href"), out var uri) || uri.Host != source.Host ||
				!uri.AbsolutePath.StartsWith(new Uri(source, ".").AbsolutePath, StringComparison.Ordinal) ||
				!Regex.IsMatch(uri.AbsolutePath, @"/index\.html?$", RegexOptions.IgnoreCase))
				continue;
			if (DateTime.TryParseExact(string.Join("-", match.Groups.Cast<Group>().Skip(1).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture).ToString("D2", CultureInfo.InvariantCulture))),
				"yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
				events.Add(new(uri, time));
		}
		return events.DistinctBy(e => e.Source).ToArray();
	}

	internal static JmaWaveformStationLink[] ParseStationLinks(string html, Uri source)
	{
		var document = new HtmlParser().ParseDocument(html);
		return document.QuerySelectorAll("a[href]").Select(link =>
		{
			if (!Uri.TryCreate(source, link.GetAttribute("href"), out var uri) || uri.Host != source.Host || !uri.AbsolutePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
				return null;
			var row = link.Closest("tr");
			var cells = row?.Children.Where(c => c.LocalName == "td").ToArray() ?? [];
			var name = cells.Length >= 2 ? cells[1].TextContent.Trim() : Path.GetFileNameWithoutExtension(uri.AbsolutePath);
			return new JmaWaveformStationLink(uri, name, cells.Length >= 2 ? cells[0].TextContent.Trim() : "JMA", name.Contains("注") || name.Contains("異常"));
		}).OfType<JmaWaveformStationLink>().DistinctBy(l => l.Source).ToArray();
	}

	internal static JmaWaveformEvent? ParseEvent(string html)
	{
		var document = new HtmlParser().ParseDocument(html);
		var text = (document.QuerySelector(".ept")?.TextContent ??
			string.Join(" ", document.QuerySelectorAll("h2").Select(h => h.TextContent))).Normalize(NormalizationForm.FormKC);
		var match = Regex.Match(text, @"(\d{4})年\s*(\d{1,2})月\s*(\d{1,2})日\s*(\d{1,2})時\s*(\d{1,2})分(?:\s*(\d{1,2}(?:\.\d+)?)秒)?");
		if (!match.Success || !DateTime.TryParseExact(string.Join("-", match.Groups.Cast<Group>().Skip(1).Take(5)
			.Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture).ToString("D2", CultureInfo.InvariantCulture))),
			"yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
			return null;
		var hasSeconds = match.Groups[6].Success;
		if (hasSeconds)
		{
			var seconds = double.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture);
			if (seconds >= 60)
				return null;
			time = time.AddMilliseconds(Math.Round(seconds * 1000));
		}
		var magnitudeText = document.QuerySelector(".mag")?.TextContent.Normalize(NormalizationForm.FormKC) ??
			Regex.Match(text, @"M\s*(\d+(?:\.\d+)?)").Groups[1].Value;
		float? magnitude = float.TryParse(magnitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && float.IsFinite(m) ? m : null;
		return new(time, hasSeconds, document.QuerySelector(".epc")?.TextContent.Trim(), magnitude);
	}

	internal static StationWaveform ParseWaveform(string csv, JmaWaveformStationLink link)
	{
		ReadOnlySpan<char> source = csv.AsSpan();
		if (!source.IsEmpty && source[0] == '\uFEFF')
			source = source[1..];
		var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var foundComponents = false;
		var sampleOffset = 0;
		var headerOffset = 0;
		for (var i = 0; i < 30 && headerOffset < source.Length; i++)
		{
			var remaining = source[headerOffset..];
			var lineEnd = remaining.IndexOf('\n');
			var lineLength = lineEnd < 0 ? remaining.Length : lineEnd;
			var line = remaining[..lineLength].TrimEnd('\r');
			var nextOffset = headerOffset + lineLength + (lineEnd < 0 ? 0 : 1);
			if (Regex.IsMatch(line.ToString(), @"^\s*NS\s*,\s*EW\s*,\s*UD(?:\s*,\s*)*$", RegexOptions.IgnoreCase))
			{
				foundComponents = true;
				sampleOffset = nextOffset;
				break;
			}
			var separator = line.IndexOf('=');
			if (separator > 0)
			{
				// Older local-authority CSVs pad metadata rows with empty columns.
				var value = line[(separator + 1)..];
				var comma = value.IndexOf(',');
				headers[line[..separator].Trim().ToString()] = (comma < 0 ? value : value[..comma]).Trim().ToString();
			}
			headerOffset = nextOffset;
		}
		if (!foundComponents || !headers.TryGetValue("LAT.", out var latText) || !headers.TryGetValue("LON.", out var lonText) ||
			!double.TryParse(latText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) || lat is < -90 or > 90 || !double.IsFinite(lat) ||
			!double.TryParse(lonText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) || lon is < -180 or > 180 || !double.IsFinite(lon) ||
			!headers.TryGetValue("SAMPLING RATE", out var rateText) || !rateText.EndsWith("Hz", StringComparison.OrdinalIgnoreCase) ||
			!double.TryParse(rateText[..^2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) || rate is < 10 or > 1000 || !double.IsFinite(rate) ||
			!headers.TryGetValue("UNIT", out var unit) || !unit.StartsWith("gal", StringComparison.OrdinalIgnoreCase) ||
			!headers.TryGetValue("INITIAL TIME", out var timeText) || !DateTime.TryParseExact(Regex.Replace(timeText, @"\s+", " "),
				["yyyy MM dd HH mm ss", "yyyy MM dd HH mm ss.FFF", "yyyy MM dd HH mm ss ff"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
			throw new FormatException("Unsupported or invalid JMA acceleration header.");

		var initialSampleCapacity = Math.Clamp((source.Length - sampleOffset) / 24, 1024, 120_000);
		var peaks = new List<float>(Math.Max(1, (int)(initialSampleCapacity * StationWaveform.BinsPerSecond / rate)));
		List<float>[] components = [
			new(initialSampleCapacity),
			new(initialSampleCapacity),
			new(initialSampleCapacity),
		];
		var count = 0;
		try
		{
			var remaining = source[sampleOffset..];
			while (!remaining.IsEmpty)
			{
				var lineEnd = remaining.IndexOf('\n');
				var lineLength = lineEnd < 0 ? remaining.Length : lineEnd;
				var sampleLine = remaining[..lineLength].TrimEnd('\r');
				remaining = lineEnd < 0 ? ReadOnlySpan<char>.Empty : remaining[(lineEnd + 1)..];
				if (sampleLine.Trim().IsEmpty)
					continue;
				var firstComma = sampleLine.IndexOf(',');
				var secondCommaOffset = firstComma < 0 ? -1 : sampleLine[(firstComma + 1)..].IndexOf(',');
				var secondComma = secondCommaOffset < 0 ? -1 : firstComma + 1 + secondCommaOffset;
				var remainingColumns = secondComma < 0 ? ReadOnlySpan<char>.Empty : sampleLine[(secondComma + 1)..];
				var extraColumns = remainingColumns.IndexOf(',');
				if (firstComma < 0 || secondComma < 0 || extraColumns >= 0 && !HasOnlyEmptyColumns(remainingColumns[(extraColumns + 1)..]) ||
					!TryNumber(sampleLine[..firstComma], out var ns) ||
					!TryNumber(sampleLine[(firstComma + 1)..secondComma], out var ew) ||
					!TryNumber(FirstColumn(remainingColumns), out var ud))
					throw new FormatException("Invalid JMA acceleration sample.");
				if (count >= rate * 3600)
					throw new FormatException("JMA waveform exceeds one hour.");
				var bin = (int)Math.Floor(count * StationWaveform.BinsPerSecond / rate);
				while (peaks.Count <= bin)
					peaks.Add(0);
				peaks[bin] = Math.Max(peaks[bin], (float)Math.Sqrt(ns * ns + ew * ew + ud * ud));
				components[0].Add((float)ns);
				components[1].Add((float)ew);
				components[2].Add((float)ud);
				count++;
			}
		}
		catch (IOException ex) { throw new FormatException("Invalid JMA waveform CSV.", ex); }
		if (count < rate)
			throw new FormatException("JMA waveform contains less than one second of samples.");
		headers.TryGetValue("SITE CODE", out var siteCodeText);
		var (siteCode, siteName) = ParseSiteIdentity(siteCodeText);
		var code = NormalizeStationCode(siteCode ?? Path.GetFileNameWithoutExtension(link.Source.AbsolutePath));
		var name = link.Source.Scheme == "local-import" && !string.IsNullOrWhiteSpace(siteName) ? siteName : link.Name;
		return new(link.Source, code, name, link.Region,
			new Location((float)lat, (float)lon), start, rate, count, peaks.ToArray(), link.HasTimingWarning)
		{ IntensityBins = WaveformIntensityCalculator.Calculate(components, rate) };
	}

	private static (string? Code, string? Name) ParseSiteIdentity(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
			return (null, null);
		var normalized = value.Trim();
		var match = Regex.Match(normalized, @"^(?<code>\d{4,8})(?<name>[^\d].*)?$");
		if (!match.Success)
			return (normalized, null);
		var name = match.Groups["name"].Value.Trim();
		return (match.Groups["code"].Value, name.Length == 0 ? null : name);
	}

	private static string NormalizeStationCode(string code)
	{
		var match = Regex.Match(code.Trim(), @"^(?<code>\d{4,8})\D");
		return match.Success ? match.Groups["code"].Value : code.Trim();
	}

	private static StationWaveformArchive? NormalizeArchive(StationWaveformArchive? archive)
		=> archive == null ? null : archive with
		{
			Stations = archive.Stations
				.Select(s => s with { Code = NormalizeStationCode(s.Code) })
				.GroupBy(s => s.Code, StringComparer.Ordinal)
				.Select(group => group.OrderByDescending(s => s.Source.Scheme is "http" or "https").First())
				.OrderBy(s => s.Code, StringComparer.Ordinal)
				.ToArray(),
		};

	private static ReadOnlySpan<char> FirstColumn(ReadOnlySpan<char> columns)
	{
		var comma = columns.IndexOf(',');
		return comma < 0 ? columns : columns[..comma];
	}

	private static bool HasOnlyEmptyColumns(ReadOnlySpan<char> columns)
	{
		var comma = columns.IndexOf(',');
		if (comma < 0)
			return columns.Trim().IsEmpty;
		if (!columns[..comma].Trim().IsEmpty)
			return false;
		return HasOnlyEmptyColumns(columns[(comma + 1)..]);
	}

	private static bool TryNumber(ReadOnlySpan<char> text, out double value)
	{
		text = text.Trim();
		if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
			text = text[1..^1].Trim();
		return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && Math.Abs(value) < 100000;
	}
}
