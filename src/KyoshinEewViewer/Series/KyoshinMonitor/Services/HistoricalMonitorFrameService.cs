using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinMonitorLib;
using KyoshinMonitorLib.UrlGenerator;
using SkiaSharp;
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed class HistoricalMonitorFrameService(HttpClient client)
{
	public async Task<KyoshinMonitorImageReplayData?> FetchAsync(DateTime time, CancellationToken token)
	{
		// Neither observation source depends on the other being available.
		var shindo = FetchImageAsync(time, WebApiUrlType.RealtimeImg, RealtimeDataType.Shindo, token);
		var pga = FetchImageAsync(time, WebApiUrlType.RealtimeImg, RealtimeDataType.Pga, token);
		await Task.WhenAll(shindo, pga);
		var frame = new KyoshinMonitorImageReplayData { Time = time, Images = [] };
		if (await shindo is { } intensityBytes)
			frame.Images[KyoshinMonitorImageReplayData.ImageType.Shindo] = intensityBytes;
		if (await pga is { } pgaBytes)
			frame.Images[KyoshinMonitorImageReplayData.ImageType.Pga] = pgaBytes;
		return frame.Images.Count == 0 ? null : frame;
	}

	internal async Task<byte[]?> FetchImageAsync(DateTime time, WebApiUrlType type, RealtimeDataType dataType, CancellationToken token)
	{
		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
			timeout.CancelAfter(TimeSpan.FromSeconds(5));
			using var response = await client.GetAsync(WebApiUrlGenerator.Generate(type, time, dataType, false), timeout.Token);
			if (!response.IsSuccessStatusCode)
				return null;
			var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
			using var bitmap = SKBitmap.Decode(bytes);
			return bitmap == null ? null : bytes;
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or ArgumentException or InvalidOperationException)
		{
			return null;
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
	}
}
