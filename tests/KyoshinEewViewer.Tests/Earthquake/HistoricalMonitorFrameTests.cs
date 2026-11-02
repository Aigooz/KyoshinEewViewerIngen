using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using SkiaSharp;
using System.Net;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class HistoricalMonitorFrameTests
{
	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public async Task PgaAndIntensityLoadIndependently(bool hasPga, bool hasIntensity)
	{
		using var bitmap = new SKBitmap(2, 2);
		bitmap.Erase(SKColors.Blue);
		using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
		using var client = new HttpClient(new Handler(request =>
			(request.RequestUri!.AbsolutePath.Contains("acmap") ? hasPga : hasIntensity)
				? new(HttpStatusCode.OK) { Content = new ByteArrayContent(encoded.ToArray()) } : new(HttpStatusCode.NotFound)));
		var result = await new HistoricalMonitorFrameService(client).FetchAsync(new(2024, 1, 1, 16, 10, 23), CancellationToken.None);
		Assert.Equal(hasPga || hasIntensity, result != null);
		Assert.Equal(hasPga, result?.Images.ContainsKey(KyoshinMonitorImageReplayData.ImageType.Pga) ?? false);
		Assert.Equal(hasIntensity, result?.Images.ContainsKey(KyoshinMonitorImageReplayData.ImageType.Shindo) ?? false);
	}

	[Fact]
	public async Task InvalidIntensityDoesNotDiscardPga()
	{
		using var bitmap = new SKBitmap(2, 2);
		using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
		using var client = new HttpClient(new Handler(request => new(HttpStatusCode.OK)
		{ Content = new ByteArrayContent(request.RequestUri!.AbsolutePath.Contains("acmap") ? encoded.ToArray() : [1, 2, 3]) }));
		var result = await new HistoricalMonitorFrameService(client).FetchAsync(DateTime.Now, CancellationToken.None);
		Assert.Equal(KyoshinMonitorImageReplayData.ImageType.Pga, Assert.Single(result!.Images).Key);
	}

	private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
	}
}
