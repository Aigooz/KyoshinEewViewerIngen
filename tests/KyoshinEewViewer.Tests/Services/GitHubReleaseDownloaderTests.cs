using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Services;
using System.Net;
using System.Net.Http;

namespace KyoshinEewViewer.Tests.Services;

public class GitHubReleaseDownloaderTests
{
	[Fact]
	public async Task DownloadsAssetThroughApiEndpointAndReassemblesRanges()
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
			Assert.True(handler.RangeRequestCount > 1);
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
			Assert.True(handler.RangeRequestCount >= 4);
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

	private sealed class RangeHandler(
		byte[] payload,
		bool interruptFirstResponse = false) : HttpMessageHandler
	{
		private int _rangeRequestCount;
		private int _interrupted;
		public int RangeRequestCount => Volatile.Read(ref _rangeRequestCount);
		public bool InterruptedResponseSent => Volatile.Read(ref _interrupted) != 0;
		public Uri? LastRequestUri { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			Assert.Equal(HttpMethod.Get, request.Method);
			Assert.NotNull(request.RequestUri);
			Assert.Equal("api.github.com", request.RequestUri.Host);
			LastRequestUri = request.RequestUri;
			Assert.Contains(
				request.Headers.Accept,
				value => value.MediaType == "application/octet-stream");
			var range = request.Headers.Range?.Ranges.Single();
			Assert.NotNull(range);
			Assert.NotNull(range.From);
			Assert.NotNull(range.To);
			var start = range.From.GetValueOrDefault();
			var end = Math.Min(range.To.GetValueOrDefault(), payload.Length - 1);
			Assert.InRange(start, 0, payload.Length - 1);
			Assert.InRange(end, start, payload.Length - 1);
			Interlocked.Increment(ref _rangeRequestCount);

			var bytes = payload[(int)start..(int)(end + 1)];
			if (interruptFirstResponse && Interlocked.Exchange(ref _interrupted, 1) == 0)
			{
				var interruptedLength = Math.Min(4096, bytes.Length);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) {
					Content = new InterruptingContent(bytes[..interruptedLength]),
				});
			}
			var content = new ByteArrayContent(bytes);
			content.Headers.ContentRange = new(
				start,
				end,
				payload.Length);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) {
				Content = content,
			});
		}
	}

	private sealed class InterruptingContent(byte[] bytes) : HttpContent
	{
		protected override async Task SerializeToStreamAsync(
			Stream stream,
			TransportContext? context)
		{
			var half = Math.Max(1, bytes.Length / 2);
			await stream.WriteAsync(bytes.AsMemory(0, half));
			throw new IOException("Simulated connection loss.");
		}

		protected override bool TryComputeLength(out long length)
		{
			length = bytes.Length;
			return true;
		}
	}
}
