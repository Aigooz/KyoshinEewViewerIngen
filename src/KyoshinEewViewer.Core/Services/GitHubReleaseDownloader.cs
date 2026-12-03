using KyoshinEewViewer.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Core.Services;

public sealed record GitHubReleaseDownloadProgress(
	long BytesReceived,
	long? TotalBytes,
	int ActiveSegments,
	int ReconnectCount);

public static class GitHubReleaseDownloader
{
	private const int SegmentSize = 1024 * 1024;
	private const int MaxSegments = 6;
	private static readonly TimeSpan SegmentStallTimeout = TimeSpan.FromSeconds(30);

	public static async Task DownloadAsync(
		HttpClient client,
		GitHubReleaseAsset asset,
		string targetPath,
		IProgress<GitHubReleaseDownloadProgress>? progress,
		CancellationToken cancellationToken = default)
	{
		if (asset.Id <= 0)
			throw new InvalidDataException("The GitHub release asset ID is missing.");
		if (asset.Size <= 0)
			throw new InvalidDataException("The GitHub release asset size is missing.");

		var assetUrl = ResolveAssetApiUrl(asset);
		var expectedSize = asset.Size;

		var ranges = BuildRanges(asset.Size);
		var parts = new List<Part>(ranges.Count);
		var reportLock = new object();
		var partsLock = new object();
		var lastReportedBytes = 0L;
		var activeSegments = 0;
		var reconnectCount = 0;
		var lastReportAt = DateTimeOffset.MinValue;

		void Report(bool force = false)
		{
			lock (reportLock)
			{
				var now = DateTimeOffset.UtcNow;
				if (!force && now - lastReportAt < TimeSpan.FromMilliseconds(150))
					return;
				lastReportAt = now;
				long received;
				lock (partsLock)
					received = parts.Sum(part => part.ReceivedBytes);
				if (!force && received == lastReportedBytes)
					return;
				lastReportedBytes = received;
				progress?.Report(new GitHubReleaseDownloadProgress(
					received,
					asset.Size,
					Volatile.Read(ref activeSegments),
					Volatile.Read(ref reconnectCount)));
			}
		}

		try
		{
			await Parallel.ForEachAsync(
				ranges,
				new ParallelOptions
				{
					MaxDegreeOfParallelism = Math.Min(MaxSegments, ranges.Count),
					CancellationToken = cancellationToken,
				},
				async (range, token) =>
				{
					var part = new Part(range.Start, range.End);
					lock (partsLock)
						parts.Add(part);

					try
					{
						while (part.RangeStart + part.ReceivedBytes <= range.End)
						{
							token.ThrowIfCancellationRequested();
							var finished = false;

							while (!finished)
							{
								var attemptStart = part.RangeStart + part.ReceivedBytes;
								try
								{
									using var response = await SendRangeRequestAsync(
										client,
										assetUrl,
										attemptStart,
										range.End,
										token);
									await using var stream = await response.Content.ReadAsStreamAsync(token);
									Interlocked.Increment(ref activeSegments);
									try
									{
										var buffer = new byte[32 * 1024];
										while (true)
										{
											using var stallCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
											stallCancellation.CancelAfter(SegmentStallTimeout);
											int read;
											try
											{
												read = await stream.ReadAsync(buffer, stallCancellation.Token);
											}
											catch (OperationCanceledException) when (!token.IsCancellationRequested)
											{
												throw new TimeoutException("The GitHub asset connection stalled.");
											}
											if (read == 0)
											{
												finished = part.RangeStart + part.ReceivedBytes > range.End;
												if (!finished)
													throw new IOException("The GitHub asset response ended before the requested range.");
												break;
											}

											var remaining = range.End - (part.RangeStart + part.ReceivedBytes) + 1;
											read = (int)Math.Min(read, remaining);
											await part.WriteAsync(buffer.AsMemory(0, read), token);
											Report();

											if (part.RangeStart + part.ReceivedBytes > range.End)
											{
												finished = true;
												break;
											}
										}
									}
									finally
									{
										Interlocked.Decrement(ref activeSegments);
										Report(force: true);
									}

									if (finished)
										break;
								}
								catch (Exception ex) when (
									!token.IsCancellationRequested &&
									ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
								{
									if (ex is HttpRequestException { StatusCode: { } statusCode } &&
										statusCode is not HttpStatusCode.RequestTimeout and
											not HttpStatusCode.TooManyRequests &&
										(int)statusCode is >= 400 and < 500)
										throw;

									var currentReconnectCount = Interlocked.Increment(ref reconnectCount);
									Report(force: true);
									var delayMilliseconds = Math.Min(
										5000,
										250 * Math.Pow(2, Math.Min(5, currentReconnectCount - 1)));
									await Task.Delay(TimeSpan.FromMilliseconds(delayMilliseconds), token);
								}
							}

							if (!finished)
								throw new IOException("The GitHub asset segment could not be completed.");

							Report(force: true);
						}
					}
					finally
					{
						await part.CloseAsync();
					}
				});

			long received;
			lock (partsLock)
				received = parts.Sum(part => part.ReceivedBytes);
			if (received != expectedSize)
				throw new InvalidDataException(
					$"Downloaded GitHub release asset size mismatch: {received} != {expectedSize}.");

			await using var destination = new FileStream(
				targetPath,
				FileMode.Create,
				FileAccess.Write,
				FileShare.None,
				1024 * 1024,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
			foreach (var part in parts.OrderBy(part => part.RangeStart))
			{
				await using var source = new FileStream(
					part.FilePath,
					FileMode.Open,
					FileAccess.Read,
					FileShare.Read,
					1024 * 1024,
					FileOptions.Asynchronous | FileOptions.SequentialScan);
				await source.CopyToAsync(destination, 1024 * 1024, cancellationToken);
			}
		}
		finally
		{
			foreach (var part in parts)
				part.Delete();
		}
	}

	private static List<(long Start, long End)> BuildRanges(long totalBytes)
	{
		var segmentCount = (int)Math.Clamp(
			(totalBytes + SegmentSize - 1) / SegmentSize,
			1,
			MaxSegments);
		var segmentLength = (totalBytes + segmentCount - 1) / segmentCount;
		var ranges = new List<(long Start, long End)>(segmentCount);
		for (var start = 0L; start < totalBytes; start += segmentLength)
			ranges.Add((start, Math.Min(totalBytes - 1, start + segmentLength - 1)));
		return ranges;
	}

	private static async Task<HttpResponseMessage> SendRangeRequestAsync(
		HttpClient client,
		string url,
		long start,
		long end,
		CancellationToken cancellationToken)
	{
		var request = new HttpRequestMessage(HttpMethod.Get, url);
		request.Headers.Accept.Add(new("application/octet-stream"));
		request.Headers.Range = new RangeHeaderValue(start, end);
		var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		if (response.StatusCode != HttpStatusCode.PartialContent)
		{
			response.Dispose();
			throw new HttpRequestException(
				$"GitHub release asset range request returned HTTP {(int)response.StatusCode}.",
				null,
				response.StatusCode);
		}
		return response;
	}

	private static string ResolveAssetApiUrl(GitHubReleaseAsset asset)
	{
		var candidates = new[] { asset.Url, asset.BrowserDownloadUrl }
			.Where(value => !string.IsNullOrWhiteSpace(value));
		foreach (var candidate in candidates)
		{
			if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
				uri.AbsolutePath.StartsWith("/repos/", StringComparison.Ordinal))
			{
				return uri.ToString();
			}
			if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
				uri.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal))
			{
				return $"https://api.github.com/repos/{GetRepositoryPath(uri)}/releases/assets/{asset.Id}";
			}
		}
		throw new InvalidDataException("The GitHub release asset API URL is missing or invalid.");
	}

	private static string GetRepositoryPath(Uri uri)
	{
		var segments = uri.AbsolutePath
			.Trim('/')
			.Split('/', StringSplitOptions.RemoveEmptyEntries);
		var releaseIndex = Array.FindIndex(
			segments,
			segment => string.Equals(segment, "releases", StringComparison.OrdinalIgnoreCase));
		if (releaseIndex < 2)
			throw new InvalidDataException("The GitHub release asset URL is invalid.");
		return string.Join('/', segments.Take(releaseIndex));
	}

	private sealed class Part
	{
		public Part(long rangeStart, long rangeEnd)
		{
			RangeStart = rangeStart;
			RangeEnd = rangeEnd;
			FilePath = Path.Combine(Path.GetTempPath(), $"kevi-update-{Guid.NewGuid():N}.part");
			Stream = new FileStream(
				FilePath,
				FileMode.CreateNew,
				FileAccess.Write,
				FileShare.Read,
				64 * 1024,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
		}

		public long RangeStart { get; }
		public long RangeEnd { get; }
		public string FilePath { get; }
		private FileStream Stream { get; }
		private long _receivedBytes;
		public long ReceivedBytes => Interlocked.Read(ref _receivedBytes);

		public async Task WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
		{
			await Stream.WriteAsync(buffer, cancellationToken);
			Interlocked.Add(ref _receivedBytes, buffer.Length);
		}

		public async Task CloseAsync()
			=> await Stream.DisposeAsync();

		public void Delete()
		{
			try
			{
				Stream.Dispose();
				if (File.Exists(FilePath))
					File.Delete(FilePath);
			}
			catch (IOException)
			{
				// Temporary parts are best-effort cleanup after a failed update.
			}
		}
	}
}
