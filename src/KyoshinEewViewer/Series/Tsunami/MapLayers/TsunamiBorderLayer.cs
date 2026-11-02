using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Map.Layers;
using KyoshinEewViewer.Series.Tsunami.Models;
using SkiaSharp;
using System;
using System.Linq;
using System.Threading;

namespace KyoshinEewViewer.Series.Tsunami.MapLayers;
public class TsunamiBorderLayer : MapLayer, IDisposable
{
	private readonly ITimer _blinkTimer;
	private readonly object _blinkSync = new();
	private volatile bool _warningLinesVisible = true;
	private volatile bool _disposed;
	internal bool WarningLinesVisible => _warningLinesVisible;
	public TsunamiBorderLayer() : this(TimeProvider.System) { }
	internal TsunamiBorderLayer(TimeProvider timeProvider)
	{
		_blinkTimer = timeProvider.CreateTimer(OnBlinkTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
	}
	private void OnBlinkTimer(object? state)
	{
		lock (_blinkSync)
		{
			if (_disposed || _current?.Level is not >= TsunamiLevel.Advisory) return;
			_warningLinesVisible = !_warningLinesVisible;
			_blinkTimer.Change(TimeSpan.FromSeconds(_warningLinesVisible ? 2 : 1), Timeout.InfiniteTimeSpan);
		}
		RefreshRequest();
	}
	// レイヤーは複数のホストで共有されうるため、該当ズームを描画中のホストのみ更新する
	private void OnAsyncObjectGenerated(LandLayerType layerType, int zoom)
	{
		if (layerType == LandLayerType.TsunamiForecastArea)
			RefreshRequest(param => (int)Math.Ceiling(param.Zoom) == zoom);
	}


	private MapData? _map;
	public MapData? Map
	{
		get => _map;
		set {
			if (_map != null)
				_map.AsyncObjectGenerated -= OnAsyncObjectGenerated;
			_map = value;
			if (_map != null)
				_map.AsyncObjectGenerated += OnAsyncObjectGenerated;
			RefreshRequest();
		}
	}

	private TsunamiInfo? _current;
	public TsunamiInfo? Current
	{
		get => _current;
		set {
			lock (_blinkSync)
			{
				if (_disposed || _current == value) return;
				_current = value;
				_warningLinesVisible = true;
				var blink = value?.Level >= TsunamiLevel.Advisory;
				_blinkTimer.Change(blink ? TimeSpan.FromSeconds(2) : Timeout.InfiniteTimeSpan,
					Timeout.InfiniteTimeSpan);
			}
			RefreshRequest();
		}
	}

	public override bool NeedPersistentUpdate => false;

	public void Dispose()
	{
		lock (_blinkSync)
		{
			if (_disposed) return;
			_disposed = true;
			_blinkTimer.Dispose();
		}
		Map = null;
		_majorWarningPaint.Dispose();
		_warningPaint.Dispose();
		_advisoryPaint.Dispose();
		_forecastPaint.Dispose();
		GC.SuppressFinalize(this);
	}

	private SKPaint _majorWarningPaint = new();
	private SKPaint _warningPaint = new();
	private SKPaint _advisoryPaint = new();
	private SKPaint _forecastPaint = new();

	public override void RefreshResourceCache(WindowTheme windowTheme)
	{
		_majorWarningPaint.Dispose();
		_majorWarningPaint = new SKPaint
		{
			Style = SKPaintStyle.Stroke,
			Color = SKColor.Parse(windowTheme.TsunamiMajorWarningColor),
			IsAntialias = true,
			StrokeCap = SKStrokeCap.Square,
			StrokeJoin = SKStrokeJoin.Round,
		};

		_warningPaint.Dispose();
		_warningPaint = new SKPaint
		{
			Style = SKPaintStyle.Stroke,
			Color = SKColor.Parse(windowTheme.TsunamiWarningColor),
			IsAntialias = true,
			StrokeCap = SKStrokeCap.Square,
			StrokeJoin = SKStrokeJoin.Round,
		};

		_advisoryPaint.Dispose();
		_advisoryPaint = new SKPaint
		{
			Style = SKPaintStyle.Stroke,
			Color = SKColor.Parse(windowTheme.TsunamiAdvisoryColor),
			IsAntialias = true,
			StrokeCap = SKStrokeCap.Square,
			StrokeJoin = SKStrokeJoin.Round,
		};

		_forecastPaint.Dispose();
		_forecastPaint = new SKPaint
		{
			Style = SKPaintStyle.Stroke,
			Color = SKColor.Parse(windowTheme.TsunamiForecastColor),
			IsAntialias = true,
			StrokeCap = SKStrokeCap.Square,
			StrokeJoin = SKStrokeJoin.Round,
		};
	}
	public override void Render(SKCanvas canvas, LayerRenderParameter param, bool isAnimating)
	{
		if (Map == null)
			return;

		lock (Map)
		{
			if (Current == null || !Map.TryGetLayer(LandLayerType.TsunamiForecastArea, out var layer))
				return;

			canvas.Save();
			try
			{
				// 使用するキャッシュのズーム
				var baseZoom = (int)Math.Ceiling(param.Zoom);
				// 実際のズームに合わせるためのスケール
				var scale = Math.Pow(2, param.Zoom - baseZoom);
				canvas.Scale((float)scale);
				// 画面座標への変換
				var leftTop = param.LeftTopLocation.CastLocation().ToPixel(baseZoom);
				canvas.Translate((float)-leftTop.X, (float)-leftTop.Y);

				// スケールに合わせてブラシのサイズ変更
				_majorWarningPaint.StrokeWidth = (float)(6 / scale);
				_warningPaint.StrokeWidth = (float)(4 / scale);
				_advisoryPaint.StrokeWidth = (float)(4 / scale);
				_forecastPaint.StrokeWidth = (float)(3 / scale);

				if (Current.ForecastAreas != null)
				{
					for (var i = 0; i < layer.PolyFeatures.Length; i++)
					{
						var f = layer.PolyFeatures[i];
						if (Current.ForecastAreas.Any(a => a.Code == f.Code) && param.ViewAreaRect.IntersectsWith(f.BoundingBox))
							f.DrawAsPolyline(canvas, baseZoom, _forecastPaint);
					}
				}
				if (_warningLinesVisible && Current.AdvisoryAreas != null)
				{
					for (var i = 0; i < layer.PolyFeatures.Length; i++)
					{
						var f = layer.PolyFeatures[i];
						if (Current.AdvisoryAreas.Any(a => a.Code == f.Code) && param.ViewAreaRect.IntersectsWith(f.BoundingBox))
							f.DrawAsPolyline(canvas, baseZoom, _advisoryPaint);
					}
				}
				if (_warningLinesVisible && Current.WarningAreas != null)
				{
					for (var i = 0; i < layer.PolyFeatures.Length; i++)
					{
						var f = layer.PolyFeatures[i];
						if (Current.WarningAreas.Any(a => a.Code == f.Code) && param.ViewAreaRect.IntersectsWith(f.BoundingBox))
							f.DrawAsPolyline(canvas, baseZoom, _warningPaint);
					}
				}
				if (_warningLinesVisible && Current.MajorWarningAreas != null)
				{
					for (var i = 0; i < layer.PolyFeatures.Length; i++)
					{
						var f = layer.PolyFeatures[i];
						if (Current.MajorWarningAreas.Any(a => a.Code == f.Code) && param.ViewAreaRect.IntersectsWith(f.BoundingBox))
							f.DrawAsPolyline(canvas, baseZoom, _majorWarningPaint);
					}
				}
			}
			finally
			{
				canvas.Restore();
			}
		}
	}
}
