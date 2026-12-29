using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Services;
using System.Net;
using System.Net.Http;

namespace KyoshinEewViewer.Tests.Services;

public class GitHubReleaseDownloaderTests
{
	[Fact]
	public async Task DownloadsAssetThroughApiEndpointAndVerifiesRangeResponses()
	{
		var payload = Enumerable.Range(0, 6 * 1024 * 1024 + 317)
			.Select(i => (byte)(i % 251))
			.ToArray();
		using var handler = new RangeHandler(payload);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};
		var targetPath = Path.Combine(Path.GetTempPath(), $"kevi-download-test-{Guid.NewGuid():N}.apk");

		try
		{
			await GitHubReleaseDownloader.DownloadAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					Url = "https://api.github.com/repos/example/releases/assets/1",
				},
				targetPath,
				progress: null);

			Assert.Equal(payload, await File.ReadAllBytesAsync(targetPath));
			Assert.Equal(1, handler.FullRequestCount);
			Assert.True(handler.SuccessfulRangeRequestCount >= 1);
			Assert.All(handler.SuccessfulRangeResponses, response =>
			{
				Assert.Equal(payload.Length, response.Total);
			});
		}
		finally
		{
			if (File.Exists(targetPath))
				File.Delete(targetPath);
		}
	}

	[Fact]
	public async Task RetriesFromTheLastByteAfterAnInterruptedRange()
	{
		var payload = Enumerable.Range(0, 2 * 1024 * 1024 + 29)
			.Select(i => (byte)(i % 239))
			.ToArray();
		using var handler = new RangeHandler(payload, interruptFirstResponse: true);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};
		var targetPath = Path.Combine(Path.GetTempPath(), $"kevi-resume-test-{Guid.NewGuid():N}.apk");

		try
		{
			await GitHubReleaseDownloader.DownloadAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					Url = "https://api.github.com/repos/example/releases/assets/1",
				},
				targetPath,
				progress: null);

			Assert.Equal(payload, await File.ReadAllBytesAsync(targetPath));
			Assert.True(handler.InterruptedResponseSent);
			Assert.Equal(1, handler.FullRequestCount);
			Assert.True(handler.SuccessfulRangeRequestCount >= 1);
			Assert.Contains(handler.SuccessfulRangeStarts, start => start > 0);
		}
		finally
		{
			if (File.Exists(targetPath))
				File.Delete(targetPath);
		}
	}

	[Fact]
	public async Task ResolvesWebDownloadUrlToTheAssetApiEndpoint()
	{
		var payload = Enumerable.Range(0, 32 * 1024)
			.Select(i => (byte)(i % 233))
			.ToArray();
		using var handler = new RangeHandler(payload);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};
		var targetPath = Path.Combine(Path.GetTempPath(), $"kevi-api-resolve-test-{Guid.NewGuid():N}.apk");

		try
		{
			await GitHubReleaseDownloader.DownloadAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					BrowserDownloadUrl = "https://github.com/example/repository/releases/download/1.2.3/example.apk",
				},
				targetPath,
				progress: null);

			Assert.Equal(payload, await File.ReadAllBytesAsync(targetPath));
			Assert.Equal(
				new Uri("https://api.github.com/repos/example/repository/releases/assets/1"),
				handler.LastRequestUri);
		}
		finally
		{
			if (File.Exists(targetPath))
				File.Delete(targetPath);
		}
	}

	[Fact]
	public async Task FallsBackToTheOfficialWebDownloadAfterTheAssetApiReturnsForbidden()
	{
		var payload = Enumerable.Range(0, 2 * 1024 * 1024 + 17)
			.Select(i => (byte)(i % 241))
			.ToArray();
		using var handler = new RangeHandler(
			payload,
			forbiddenHosts: ["api.github.com"]);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};
		var targetPath = Path.Combine(Path.GetTempPath(), $"kevi-forbidden-fallback-test-{Guid.NewGuid():N}.apk");

		try
		{
			await GitHubReleaseDownloader.DownloadAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					Url = "https://api.github.com/repos/example/repository/releases/assets/1",
					BrowserDownloadUrl = "https://github.com/example/repository/releases/download/1.2.3/example.apk",
				},
				targetPath,
				progress: null);

			Assert.Equal(payload, await File.ReadAllBytesAsync(targetPath));
			Assert.True(handler.ForbiddenResponseCount > 0);
			Assert.Contains("github.com", handler.RequestedHosts);
		}
		finally
		{
			if (File.Exists(targetPath))
				File.Delete(targetPath);
		}
	}

	[Fact]
	public async Task RejectsARangeProbeWithTheWrongContentRange()
	{
		var payload = Enumerable.Range(0, 64 * 1024)
			.Select(i => (byte)(i % 227))
			.ToArray();
		using var handler = new RangeHandler(payload, wrongProbeRange: true);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};

		await Assert.ThrowsAsync<HttpRequestException>(() =>
			GitHubReleaseDownloadSourceResolver.ResolveAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					Url = "https://api.github.com/repos/example/repository/releases/assets/1",
					BrowserDownloadUrl = "https://github.com/example/repository/releases/download/1.2.3/example.apk",
					Digest = "sha256:test-digest",
				}));
		Assert.True(handler.WrongProbeRangeSent);
		Assert.False(handler.FullRequestCount > 0);
	}

	[Fact]
	public async Task FallsBackToAMirrorWhenBothOfficialSourcesAreUnavailableAndADigestExists()
	{
		var payload = Enumerable.Range(0, 1024 * 1024 + 73)
			.Select(i => (byte)(i % 229))
			.ToArray();
		using var handler = new RangeHandler(
			payload,
			forbiddenHosts: ["api.github.com", "github.com"]);
		using var client = new HttpClient(handler) {
			Timeout = Timeout.InfiniteTimeSpan,
		};
		var targetPath = Path.Combine(Path.GetTempPath(), $"kevi-mirror-fallback-test-{Guid.NewGuid():N}.apk");

		try
		{
			await GitHubReleaseDownloader.DownloadAsync(
				client,
				new GitHubReleaseAsset {
					Id = 1,
					Size = payload.Length,
					Url = "https://api.github.com/repos/example/repository/releases/assets/1",
					BrowserDownloadUrl = "https://github.com/example/repository/releases/download/1.2.3/example.apk",
					Digest = "sha256:test-digest",
				},
				targetPath,
				progress: null);

			Assert.Equal(payload, await File.ReadAllBytesAsync(targetPath));
			Assert.True(handler.ForbiddenResponseCount >= 2);
			Assert.Contains(
				handler.RequestedHosts,
				host => host is "gh-proxy.com" or "ghproxy.net" or "gh.nxnow.top" or "gh.monlor.com" or "ghfast.top");
		}
		finally
		{
			if (File.Exists(targetPath))
				File.Delete(targetPath);
		}
	}

	private sealed class RangeHandler(
		byte[] payload,
		bool interruptFirstResponse = false,
		IEnumerable<string>? forbiddenHosts = null,
		bool wrongProbeRange = false) : HttpMessageHandler
	{
		private int _rangeRequestCount;
		private int _fullRequestCount;
		private int _successfulRangeRequestCount;
		private int _interrupted;
		private int _forbiddenResponseCount;
		private readonly object _successfulRangeResponsesLock = new();
		private readonly HashSet<string> _forbiddenHosts = forbiddenHosts is null
			? []
			: [.. forbiddenHosts];
		private readonly object _requestedHostsLock = new();
		public int RangeRequestCount => Volatile.Read(ref _rangeRequestCount);
		public int FullRequestCount => Volatile.Read(ref _fullRequestCount);
		public int SuccessfulRangeRequestCount => Volatile.Read(ref _successfulRangeRequestCount);
		public bool InterruptedResponseSent => Volatile.Read(ref _interrupted) != 0;
		public bool WrongProbeRangeSent { get; private set; }
		public int ForbiddenResponseCount => Volatile.Read(ref _forbiddenResponseCount);
		public HashSet<string> RequestedHosts { get; } = [];
		public List<long> SuccessfulRangeStarts { get; } = [];
		public List<(long Start, long End, long Total)> SuccessfulRangeResponses { get; } = [];
		public Uri? LastRequestUri { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			Assert.Equal(HttpMethod.Get, request.Method);
			Assert.NotNull(request.RequestUri);
			Assert.Contains(
				request.RequestUri.Host,
				new[] {
					"api.github.com", "github.com",
					"gh-proxy.com", "ghproxy.net", "gh.nxnow.top", "gh.monlor.com", "ghfast.top",
				});
			lock (_requestedHostsLock)
				RequestedHosts.Add(request.RequestUri.Host);
			LastRequestUri = request.RequestUri;
			Interlocked.Increment(ref _rangeRequestCount);
			if (_forbiddenHosts.Contains(request.RequestUri.Host))
			{
				Interlocked.Increment(ref _forbiddenResponseCount);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
			}
			Assert.Contains(
				request.Headers.Accept,
				value => value.MediaType == "application/octet-stream");
			var range = request.Headers.Range?.Ranges.Single();
			if (range == null)
			{
				Assert.Contains(
					request.Headers.AcceptEncoding,
					value => string.Equals(value.Value, "identity", StringComparison.OrdinalIgnoreCase));
				Interlocked.Increment(ref _fullRequestCount);
				if (interruptFirstResponse && Interlocked.Exchange(ref _interrupted, 1) == 0)
				{
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
						Content = new InterruptingContent(
							payload.AsMemory(0, Math.Min(4096, payload.Length)).ToArray(),
							payload.Length),
					});
				}
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
					Content = new ByteArrayContent(payload),
				});
			}

			Assert.NotNull(range.From);
			var start = range.From.GetValueOrDefault();
			var end = range.To is { } requestedEnd
				? Math.Min(requestedEnd, payload.Length - 1)
				: payload.Length - 1;
			Assert.InRange(start, 0, payload.Length - 1);
			Assert.InRange(end, start, payload.Length - 1);
			var contentRangeStart = start;
			var contentRangeEnd = end;
			if (wrongProbeRange && start == 0 && end == Math.Min(1023, payload.Length - 1))
			{
				contentRangeStart++;
				contentRangeEnd--;
				WrongProbeRangeSent = true;
			}
			var bytes = payload[(int)contentRangeStart..(int)(contentRangeEnd + 1)];
			Interlocked.Increment(ref _successfulRangeRequestCount);
			lock (_successfulRangeResponsesLock)
			{
				SuccessfulRangeStarts.Add(start);
				SuccessfulRangeResponses.Add((start, end, payload.Length));
			}
			var content = new ByteArrayContent(bytes);
			content.Headers.ContentRange = new(
				contentRangeStart,
				contentRangeEnd,
				payload.Length);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) {
				Content = content,
			});
		}
	}

	private sealed class InterruptingContent(byte[] bytes, long contentLength) : HttpContent
	{
		protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
			=> Task.FromResult<Stream>(new InterruptingReadStream(bytes));

		protected override async Task SerializeToStreamAsync(
			Stream stream,
			TransportContext? context)
		{
			await stream.WriteAsync(bytes);
		}

		protected override bool TryComputeLength(out long length)
		{
			length = contentLength;
			return true;
		}
	}

	private sealed class InterruptingReadStream(byte[] bytes) : Stream
	{
		private int _position;

		public override int Read(byte[] buffer, int offset, int count)
			=> Read(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer)
		{
			if (_position < bytes.Length)
			{
				var copied = Math.Min(buffer.Length, bytes.Length - _position);
				bytes.AsSpan(_position, copied).CopyTo(buffer);
				_position += copied;
				return copied;
			}
			throw new IOException("Simulated connection loss.");
		}

		public override int ReadByte()
		{
			var buffer = new byte[1];
			return Read(buffer);
		}

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => bytes.Length;

		public override long Position
		{
			get => _position;
			set => throw new NotSupportedException();
		}

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();

		public override void SetLength(long value)
			=> throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException();
	}

}
