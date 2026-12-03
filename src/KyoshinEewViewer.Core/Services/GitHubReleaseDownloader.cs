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
	int ReconnectCount,
	string? SourceName = null,
	int SourceCount = 0);

public static class GitHubReleaseDownloader
{
	private const int BufferSize = 64 * 1024;
	private const int ProgressReportIntervalMilliseconds = 150;
	private static readonly TimeSpan SegmentStallTimeout = TimeSpan.FromSeconds(30);

	public static async Task DownloadAsync(
		HttpClient client,
		GitHubReleaseAsset asset,
		string targetPath,
		IProgress<GitHubReleaseDownloadProgress>? progress,
		CancellationToken cancellationToken = default,
		IReadOnlyList<GitHubReleaseDownloadSource>? resolvedSources = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
		if (asset.Size <= 0)
			throw new InvalidDataException("The GitHub release asset size is missing.");

		var sources = resolvedSources is { Count: > 0 }
			? resolvedSources
			: await GitHubReleaseDownloadSourceResolver
				.ResolveAsync(client, asset, cancellationToken)
				.ConfigureAwait(false);
		var sourceSelector = new SourceSelector(sources);
		var expectedSize = asset.Size;
		var activeSegments = 0;
		var reconnectCount = 0;
		var lastReportAt = DateTimeOffset.MinValue;
		var lastSourceName = sources[0].Name;
		var tempPath = targetPath + ".part";
		DeleteFileIfExists(tempPath);
		var resumeOffset = 0L;
		FileStream output = null!;

		try
		{
			await using (output = new FileStream(
				tempPath,
				FileMode.Append,
				FileAccess.Write,
				FileShare.None,
				BufferSize,
				FileOptions.Asynchronous | FileOptions.SequentialScan))
			{
				Report(force: true);
				while (resumeOffset < expectedSize)
				{
					cancellationToken.ThrowIfCancellationRequested();
					var source = sourceSelector.Preferred;
					lastSourceName = source.Name;
					var responseStarted = false;
					try
					{
						using var response = await SendRangeRequestAsync(
							client,
							source,
							resumeOffset,
							expectedSize,
							cancellationToken)
							.ConfigureAwait(false);
						responseStarted = true;
						if (response.Content.Headers.ContentEncoding.Count > 0)
						{
							var encodings = string.Join(", ", response.Content.Headers.ContentEncoding);
							throw new IOException(
								$"The download source {source.Name} returned unsupported " +
								$"Content-Encoding {encodings}.");
						}
						sourceSelector.MarkSuccess(source);
						await using var stream = await response.Content
							.ReadAsStreamAsync(cancellationToken)
							.ConfigureAwait(false);
						Interlocked.Exchange(ref activeSegments, 1);
						try
						{
							var buffer = new byte[BufferSize];
							while (resumeOffset < expectedSize)
							{
								using var stallCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
								stallCancellation.CancelAfter(SegmentStallTimeout);
								int read;
								try
								{
									read = await stream
										.ReadAsync(buffer, stallCancellation.Token)
										.ConfigureAwait(false);
								}
								catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
								{
									throw new TimeoutException($"The download source {source.Name} stalled.");
								}
								if (read == 0)
									throw new IOException(
										$"The {source.Name} response ended before the requested range completed.");

								var remaining = expectedSize - resumeOffset;
								read = (int)Math.Min(read, remaining);
								var retryWrite = true;
								while (retryWrite)
								{
									retryWrite = false;
									try
									{
										await output
											.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
											.ConfigureAwait(false);
										resumeOffset += read;
										if (output.Length != resumeOffset)
											throw new IOException(
												$"The update file length {output.Length} does not match " +
												$"the downloaded byte count {resumeOffset}.");
									}
									catch (Exception ex) when (
										!cancellationToken.IsCancellationRequested &&
										ex is IOException or OperationCanceledException)
									{
										await ReopenOutputAsync().ConfigureAwait(false);
										retryWrite = true;
									}
								}
								Report();
							}
						}
						finally
						{
							Interlocked.Exchange(ref activeSegments, 0);
							await output.FlushAsync(cancellationToken).ConfigureAwait(false);
							Report(force: true);
						}
					}
					catch (Exception ex) when (
						!cancellationToken.IsCancellationRequested &&
						ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
					{
						await output.FlushAsync(cancellationToken).ConfigureAwait(false);
						resumeOffset = output.Length;
						sourceSelector.MarkFailure(source);
						var currentReconnectCount = Interlocked.Increment(ref reconnectCount);
						Report(force: true);
						// Once a response starts, the next request resumes from the
						// bytes that actually reached the file, so retry immediately.
						if (responseStarted)
							continue;
						var delayMilliseconds = Math.Min(
							2500,
							250 * Math.Pow(2, Math.Min(5, currentReconnectCount - 1)));
						await Task.Delay(
							TimeSpan.FromMilliseconds(delayMilliseconds),
							cancellationToken)
							.ConfigureAwait(false);
					}
				}
			}

			var completedLength = new FileInfo(tempPath).Length;
			if (completedLength != expectedSize)
				throw new InvalidDataException(
					$"Downloaded GitHub release asset size mismatch: {completedLength} != {expectedSize}.");
			File.Move(tempPath, targetPath, overwrite: true);
		}
		finally
		{
			if (File.Exists(tempPath))
				DeleteFileIfExists(tempPath);
		}

		void Report(bool force = false)
		{
			var now = DateTimeOffset.UtcNow;
			if (!force && now - lastReportAt < TimeSpan.FromMilliseconds(ProgressReportIntervalMilliseconds))
				return;
			lastReportAt = now;
			progress?.Report(new GitHubReleaseDownloadProgress(
				resumeOffset,
				expectedSize,
				Volatile.Read(ref activeSegments),
				Volatile.Read(ref reconnectCount),
				lastSourceName,
				sources.Count));
		}

		async Task ReopenOutputAsync()
		{
			if (output.CanWrite)
			{
				try
				{
					await output.DisposeAsync().ConfigureAwait(false);
				}
				catch (IOException)
				{
					// The replacement stream reopens the part file at the
					// last byte already counted in resumeOffset.
				}
			}
			output = new FileStream(
				tempPath,
				FileMode.Append,
				FileAccess.Write,
				FileShare.None,
				BufferSize,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
		}
	}

	private static void DeleteFileIfExists(string path)
	{
		if (File.Exists(path))
			File.Delete(path);
	}

	private static async Task<HttpResponseMessage> SendRangeRequestAsync(
		HttpClient client,
		GitHubReleaseDownloadSource source,
		long start,
		long expectedSize,
		CancellationToken cancellationToken)
	{
		var request = new HttpRequestMessage(HttpMethod.Get, source.Uri);
		request.Headers.Accept.Add(new("application/octet-stream"));
		request.Headers.Accept.Add(new("*/*"));
		request.Headers.AcceptEncoding.Add(new("identity"));
		request.Headers.TryAddWithoutValidation("User-Agent", "KEVi-Android-Updater");
		if (start > 0)
			request.Headers.Range = new RangeHeaderValue(start, null);
		var response = await client
			.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
			.ConfigureAwait(false);
		if (start == 0)
		{
			if (response.StatusCode != HttpStatusCode.OK)
			{
				var statusCode = response.StatusCode;
				response.Dispose();
				throw new HttpRequestException(
					$"The download source {source.Name} returned HTTP {(int)statusCode}.",
					null,
					statusCode);
			}
			if (response.Content.Headers.ContentLength != expectedSize)
			{
				var contentLength = response.Content.Headers.ContentLength;
				response.Dispose();
				throw new IOException(
					$"The download source {source.Name} returned Content-Length " +
					$"{contentLength?.ToString() ?? "<missing>"} for {expectedSize} bytes.");
			}
		}
		else
		{
			if (response.StatusCode != HttpStatusCode.PartialContent)
			{
				var statusCode = response.StatusCode;
				response.Dispose();
				throw new HttpRequestException(
					$"The download source {source.Name} returned HTTP {(int)statusCode} " +
					$"for resume offset {start}.",
					null,
					statusCode);
			}
			var contentRange = response.Content.Headers.ContentRange;
			if (contentRange?.From != start || contentRange.Length != expectedSize)
			{
				var actualRange = contentRange?.ToString() ?? "<missing>";
				response.Dispose();
				throw new IOException(
					$"The download source {source.Name} returned an unexpected range " +
					$"{actualRange} for offset {start} of {expectedSize} bytes.");
			}
		}
		return response;
	}

	private sealed class SourceSelector(IReadOnlyList<GitHubReleaseDownloadSource> sources)
	{
		private int _preferredIndex;

		public GitHubReleaseDownloadSource Preferred
			=> sources[Volatile.Read(ref _preferredIndex)];

		public void MarkSuccess(GitHubReleaseDownloadSource source)
		{
			var index = IndexOf(source);
			if (index >= 0)
				Volatile.Write(ref _preferredIndex, index);
		}

		public void MarkFailure(GitHubReleaseDownloadSource source)
		{
			var index = IndexOf(source);
			if (index < 0)
				return;
			var current = Volatile.Read(ref _preferredIndex);
			if (current == index)
				Interlocked.CompareExchange(ref _preferredIndex, (index + 1) % sources.Count, index);
		}

		private int IndexOf(GitHubReleaseDownloadSource source)
		{
			for (var i = 0; i < sources.Count; i++)
			{
				if (ReferenceEquals(sources[i], source))
					return i;
			}
			return -1;
		}
	}
}
