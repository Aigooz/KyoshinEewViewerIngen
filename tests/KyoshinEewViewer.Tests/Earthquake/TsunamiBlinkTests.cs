using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Map.Layers;
using KyoshinEewViewer.Series.Tsunami.MapLayers;
using KyoshinEewViewer.Series.Tsunami.Models;
using SkiaSharp;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class TsunamiBlinkTests
{
	private static readonly Lazy<MapData> TestMap = new(MapData.LoadDefaultMap);

	[Theory]
	[InlineData(TsunamiLevel.MajorWarning)]
	[InlineData(TsunamiLevel.Warning)]
	[InlineData(TsunamiLevel.Advisory)]
	public void EachWarningLevelShowsForTwoSecondsThenHidesForOneSecond(TsunamiLevel level)
	{
		var clock = new TestTimeProvider();
		using var layer = new TsunamiBorderLayer(clock);
		var refreshes = 0;
		layer.RefreshRequested += (_, _) => refreshes++;
		TsunamiWarningArea[] areas = [new(210, "宮城県", "", "")];
		layer.Current = new()
		{
			MajorWarningAreas = level == TsunamiLevel.MajorWarning ? areas : null,
			WarningAreas = level == TsunamiLevel.Warning ? areas : null,
			AdvisoryAreas = level == TsunamiLevel.Advisory ? areas : null,
		};
		Assert.True(layer.WarningLinesVisible);
		Assert.Equal(TimeSpan.FromSeconds(2), clock.Timer.DueTime);
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.Period);
		Assert.False(layer.NeedPersistentUpdate);
		clock.Timer.Fire();
		Assert.False(layer.WarningLinesVisible);
		Assert.Equal(TimeSpan.FromSeconds(1), clock.Timer.DueTime);
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.Period);
		clock.Timer.Fire();
		Assert.True(layer.WarningLinesVisible);
		Assert.Equal(TimeSpan.FromSeconds(2), clock.Timer.DueTime);
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.Period);
		Assert.Equal(3, refreshes);
		layer.Current = null;
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.DueTime);
		Assert.True(layer.WarningLinesVisible);
		clock.Timer.Fire();
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.DueTime);
		Assert.True(layer.WarningLinesVisible);
	}

	[Fact]
	public void ForecastOnlyDoesNotBlinkAndDisposalStopsTimer()
	{
		var clock = new TestTimeProvider();
		var layer = new TsunamiBorderLayer(clock) { Current = new() { ForecastAreas = [new(210, "宮城県", "", "")] } };
		Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.DueTime);
		layer.Dispose();
		Assert.True(clock.Timer.Disposed);
		clock.Timer.Fire();
		Assert.True(layer.WarningLinesVisible);
	}

	[Theory]
	[InlineData(TsunamiLevel.MajorWarning, 6)]
	[InlineData(TsunamiLevel.Warning, 4)]
	[InlineData(TsunamiLevel.Advisory, 4)]
	[InlineData(TsunamiLevel.Forecast, 3)]
	public void CoastlinePixelsMatchTheBlinkPhaseAndHalfWidth(TsunamiLevel level, float expectedWidth)
	{
		var clock = new TestTimeProvider();
		var map = TestMap.Value;
		Assert.True(map.TryGetLayer(LandLayerType.TsunamiForecastArea, out var coast));
		lock (map)
		{
			// Warm paths synchronously so this assertion measures blinking, not asynchronous map loading.
			foreach (var line in coast.LineFeatures)
				line.GetPoints(5);
			var asyncMode = PolylineFeature.AsyncMode;
			try
			{
				PolylineFeature.AsyncMode = false;
				foreach (var line in coast.LineFeatures)
					line.GetOrCreatePath(5);
			}
			finally { PolylineFeature.AsyncMode = asyncMode; }

			using var layer = new TsunamiBorderLayer(clock) { Map = map };
			layer.RefreshResourceCache(WindowTheme.Dark);
			TsunamiWarningArea[] areas = [new(210, "宮城県", "", "")];
			layer.Current = new()
			{
				MajorWarningAreas = level == TsunamiLevel.MajorWarning ? areas : null,
				WarningAreas = level == TsunamiLevel.Warning ? areas : null,
				AdvisoryAreas = level == TsunamiLevel.Advisory ? areas : null,
				ForecastAreas = level == TsunamiLevel.Forecast ? areas : null,
			};
			var param = new LayerRenderParameter
			{
				Zoom = 5, LeftTopLocation = new(50, 120), ViewAreaRect = new(20, 120, 30, 40),
			};
			using var bitmap = new SKBitmap(1024, 1024);
			using var canvas = new SKCanvas(bitmap);
			int DrawPixels()
			{
				canvas.Clear(SKColors.Transparent);
				layer.Render(canvas, param, false);
				return bitmap.Pixels.Count(pixel => pixel.Alpha > 0);
			}
			var visiblePixels = DrawPixels();
			Assert.True(visiblePixels > 50, $"Expected a visible coastline, found {visiblePixels} pixels.");
			using var expectedBitmap = new SKBitmap(1024, 1024);
			using var expectedCanvas = new SKCanvas(expectedBitmap);
			expectedCanvas.Clear(SKColors.Transparent);
			var leftTop = param.LeftTopLocation.CastLocation().ToPixel(5);
			expectedCanvas.Translate((float)-leftTop.X, (float)-leftTop.Y);
			using var expectedPaint = new SKPaint
			{
				Style = SKPaintStyle.Stroke, Color = SKColors.White, StrokeWidth = expectedWidth,
				IsAntialias = true, StrokeCap = SKStrokeCap.Square, StrokeJoin = SKStrokeJoin.Round,
			};
			foreach (var feature in coast.PolyFeatures.Where(f => f.Code == 210 && param.ViewAreaRect.IntersectsWith(f.BoundingBox)))
				feature.DrawAsPolyline(expectedCanvas, 5, expectedPaint);
			Assert.Equal(expectedBitmap.Pixels.Count(pixel => pixel.Alpha > 0), visiblePixels);
			if (level == TsunamiLevel.Forecast)
			{
				Assert.Equal(Timeout.InfiniteTimeSpan, clock.Timer.DueTime);
				Assert.Equal(visiblePixels, DrawPixels());
				return;
			}
			clock.Timer.Fire();
			Assert.Equal(0, DrawPixels());
			clock.Timer.Fire();
			Assert.Equal(visiblePixels, DrawPixels());
		}
	}

	private sealed class TestTimeProvider : TimeProvider
	{
		public TestTimer Timer { get; private set; } = null!;
		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
			=> Timer = new TestTimer(callback, state, dueTime, period);
	}
	private sealed class TestTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) : ITimer
	{
		public TimeSpan DueTime { get; private set; } = dueTime;
		public TimeSpan Period { get; private set; } = period;
		public bool Disposed { get; private set; }
		public bool Change(TimeSpan dueTime, TimeSpan period) { DueTime = dueTime; Period = period; return true; }
		public void Fire() => callback(state);
		public void Dispose() => Disposed = true;
		public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
	}
}
