using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Layers;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using Location = KyoshinMonitorLib.Location;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public readonly record struct DebugObservationPointSnapshot(string Code, string Name, Location Location, JmaIntensity Intensity, SKColor Color);

public class KyoshinMonitorLayer(KyoshinEewViewerConfiguration config, IKyoshinMonitorDisplay hostSeries) : MapLayer
{
	private static readonly object RenderSync = new();

	private IKyoshinMonitorDisplay HostSeries { get; } = hostSeries;

	private RealtimeObservationPoint[]? _observationPoints;
	public RealtimeObservationPoint[]? ObservationPoints
	{
		get => _observationPoints;
		set {
			_observationPoints = value;
			RefreshRequest();
		}
	}

	private DebugObservationPointSnapshot[]? _debugObservationPoints;
	public DebugObservationPointSnapshot[]? DebugObservationPoints
	{
		get => System.Threading.Volatile.Read(ref _debugObservationPoints);
		set {
			System.Threading.Volatile.Write(ref _debugObservationPoints, value);
			RefreshRequest();
		}
	}

	private Location? _debugObservationHypocenter;
	public Location? DebugObservationHypocenter
	{
		get { lock (RenderSync) return _debugObservationHypocenter; }
		set {
			lock (RenderSync)
			{
				_debugObservationHypocenter = value;
				_debugObservationStartedAt = value == null ? null : DateTime.Now;
			}
			RefreshRequest();
		}
	}
	private DateTime? _debugObservationStartedAt;
	private int _debugObservationDepth = 24;
	public int DebugObservationDepth
	{
		get { lock (RenderSync) return _debugObservationDepth; }
		set { lock (RenderSync) _debugObservationDepth = value; }
	}

	// 全点分の絶対ピクセル座標のキャッシュ。配列参照+ズーム単位で再利用され、
	// 毎フレーム全観測点分発生していた投影計算(三角関数)が配列差し替え・ズーム変更時のみになる
	private readonly PointLayoutCache<RealtimeObservationPoint> _pointLayoutCache = new(p => p.Location);

	private KyoshinEvent[]? _kyoshinEvents;
	public KyoshinEvent[]? KyoshinEvents
	{
		get => _kyoshinEvents;
		set {
			_kyoshinEvents = value;
			RefreshRequest();
		}
	}

	private Eew[]? _currentEews;
	public Eew[]? CurrentEews
	{
		get => _currentEews;
		set {
			_currentEews = value;
			RefreshRequest();
		}
	}

	/// <summary>
	/// 地点予測の残り秒数など、EEWの差し替えを伴わない更新を反映する
	/// </summary>
	public void RefreshPointForecast()
		=> RefreshRequest();

	private Location? _currentLocation;
	public Location? CurrentLocation
	{
		get => _currentLocation;
		set {
			_currentLocation = value;
			RefreshRequest();
		}
	}


	private static readonly SKPaint TextPaint = new()
	{
		StrokeWidth = 2,
		IsAntialias = true,
	};
	private static readonly SKFont TextFont = new(KyoshinEewViewerFonts.MainRegular, 14)
	{
		Subpixel = true,
		Edging = SKFontEdging.SubpixelAntialias,
	};
	private static readonly SKPaint TextBackgroundPaint = new()
	{
		IsAntialias = true,
		Color = SKColors.Gray,
		StrokeWidth = 2,
	};
	private SKColor EewLabelStrokeColor { get; set; }
	private SKColor EewLabelFillColor { get; set; }
	private SKColor EewLeaderLineColor { get; set; }
	private SKPaint EewLabelStrokePaint { get; } = new()
	{
		Style = SKPaintStyle.Stroke,
		StrokeWidth = 3,
		IsAntialias = true,
	};
	private SKPaint EewLabelFillPaint { get; } = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
	};
	private SKPaint EewLeaderLinePaint { get; } = new()
	{
		Style = SKPaintStyle.Stroke,
		StrokeWidth = 1.2f,
		IsAntialias = true,
	};
	private static readonly SKPaint InvalidatePaint = new()
	{
		Style = SKPaintStyle.Stroke,
		IsAntialias = true,
		Color = SKColors.Gray,
		StrokeWidth = 1,
	};
	private static readonly SKPaint PointPaint = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
		StrokeWidth = 2,
	};
	private static readonly SKPaint DebugObservationOutlinePaint = new()
	{
		Style = SKPaintStyle.Stroke,
		IsAntialias = true,
		StrokeWidth = 2.5f,
		Color = new SKColor(0, 220, 255, 245),
	};
	private static readonly SKPaint DebugObservationFillPaint = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
	};
	private static readonly SKPaint DebugObservationTextStrokePaint = new()
	{
		Style = SKPaintStyle.Stroke,
		IsAntialias = true,
		Color = SKColors.Black,
	};
	private static readonly SKPaint DebugObservationTextPaint = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
		Color = SKColors.White,
	};
	private static readonly SKFont DebugObservationTextFont = new(KyoshinEewViewerFonts.MainBold, 12)
	{
		Subpixel = true,
		Edging = SKFontEdging.SubpixelAntialias,
	};
	// 地点予測のマーカー描画用
	private static readonly SKPaint PointForecastFillPaint = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
	};
	private static readonly SKPaint PointForecastStrokePaint = new()
	{
		Style = SKPaintStyle.Stroke,
		IsAntialias = true,
		StrokeWidth = 2,
	};
	// 観測点の影描画用ペイント (ぼかし効果は動的に設定)
	private static readonly SKPaint ShadowPaint = new()
	{
		Style = SKPaintStyle.Fill,
		IsAntialias = true,
		Color = new SKColor(0, 0, 0, 80), // 半透明の黒
	};
	private static readonly SKPaint PWavePaint = new()
	{
		IsAntialias = true,
		Style = SKPaintStyle.Stroke,
		StrokeWidth = 1,
		Color = new SKColor(0, 160, 255, 200),
	};
	private static readonly SKPaint SWavePaint = new()
	{
		IsAntialias = true,
		Style = SKPaintStyle.Stroke,
		StrokeWidth = 1,
		Color = new SKColor(255, 80, 120),
	};
	private SKPaint HypocenterBorderPen { get; } = new SKPaint
	{
		Style = SKPaintStyle.Stroke,
		Color = new SKColor(255, 255, 0, 255),
		StrokeWidth = 6,
		IsAntialias = true,
	};
	private SKPaint HypocenterPen { get; } = new SKPaint
	{
		Style = SKPaintStyle.Stroke,
		Color = new SKColor(255, 0, 0, 255),
		StrokeWidth = 4,
		IsAntialias = true,
	};
	private SKPaint CurrentLocationPen { get; } = new SKPaint
	{
		Style = SKPaintStyle.Fill,
		Color = SKColors.Magenta,
		StrokeWidth = 2,
		IsAntialias = true,
	};

	public override bool NeedPersistentUpdate =>
		(!Config.Eew.DisableAnimation && (CurrentEews?.Length ?? 0) > 0) ||
		(HostSeries.ReplayFileInformationHost.IsHistoricalPropagationReplay && HostSeries.ReplayFileInformationHost.IsRunning) ||
		DebugObservationHypocenter != null;
	public void RefreshHistoricalReplay() => RefreshRequest();
	private bool IsDarkTheme { get; set; }

	private SKColor ForecastHypocenterBorder { get; set; }
	private SKColor ForecastHypocenter { get; set; }
	private SKColor ForecastPWave { get; set; }
	private SKColor ForecastSWave { get; set; }
	private bool IsForecastSWaveGradient { get; set; }
	private SKColor WarningHypocenterBorder { get; set; }
	private SKColor WarningHypocenter { get; set; }
	private SKColor WarningPWave { get; set; }
	private SKColor WarningSWave { get; set; }
	private SKColor CancelledHypocenterBorder { get; set; }
	private SKColor CancelledHypocenter { get; set; }
	private bool IsWarningSWaveGradient { get; set; }
	private bool IsHypocenterBlinkAnimation { get; set; }

	private SKPaint HypocenterRangePen { get; } = new SKPaint
	{
		Style = SKPaintStyle.Stroke,
		Color = new SKColor(255, 0, 0, 255),
		IsAntialias = true,
	};

	private KyoshinEewViewerConfiguration Config { get; } = config;

	public override void RefreshResourceCache(WindowTheme windowTheme)
	{
		lock (RenderSync)
		{
			IsDarkTheme = windowTheme.IsDark;

			ForecastHypocenterBorder = SKColor.Parse(windowTheme.EewForecastHypocenterBorderColor);
			ForecastHypocenter = SKColor.Parse(windowTheme.EewForecastHypocenterColor);
			ForecastPWave = SKColor.Parse(windowTheme.EewForecastPWaveColor);
			ForecastSWave = SKColor.Parse(windowTheme.EewForecastSWaveColor);
			IsForecastSWaveGradient = windowTheme.IsEewForecastSWaveGradient;

			WarningHypocenterBorder = SKColor.Parse(windowTheme.EewWarningHypocenterBorderColor);
			WarningHypocenter = SKColor.Parse(windowTheme.EewWarningHypocenterColor);
			WarningPWave = SKColor.Parse(windowTheme.EewWarningPWaveColor);
			WarningSWave = SKColor.Parse(windowTheme.EewWarningSWaveColor);
			IsWarningSWaveGradient = windowTheme.IsEewWarningSWaveGradient;

			var monoBorderColor = (byte)((ForecastHypocenterBorder.Red + ForecastHypocenterBorder.Green + ForecastHypocenterBorder.Blue) / 3);
			CancelledHypocenterBorder = new SKColor(monoBorderColor, monoBorderColor, monoBorderColor, 50);
			var monoColor = (byte)((ForecastHypocenter.Red + ForecastHypocenter.Green + ForecastHypocenter.Blue) / 3);
			CancelledHypocenter = new SKColor(monoColor, monoColor, monoColor, 50);

			var rangeColor = ForecastHypocenterBorder;
			HypocenterRangePen.Color = rangeColor.WithAlpha(128);

			IsHypocenterBlinkAnimation = windowTheme.IsEewHypocenterBlinkAnimation;

			EewLabelStrokeColor = windowTheme.IsDark ? SKColors.Black : SKColors.White;
			EewLabelFillColor = windowTheme.IsDark ? SKColors.White : SKColors.Black;
			EewLeaderLineColor = (windowTheme.IsDark ? SKColors.White : SKColors.Black).WithAlpha(140);
		}
	}

	public override IReadOnlyDictionary<string, object?>? GetRenderInfo()
	{
		var pointCount = ObservationPoints?.Length ?? 0;
		var eewCount = CurrentEews?.Length ?? 0;

		if (pointCount == 0 && eewCount == 0)
			return null;

		var dict = new Dictionary<string, object?>();
		if (pointCount > 0)
			dict["observationPoints"] = pointCount;
		if (eewCount > 0)
			dict["eew"] = eewCount;

		return dict;
	}

	public override void Render(SKCanvas canvas, LayerRenderParameter param, bool isAnimating)
	{
		lock (RenderSync)
			RenderCore(canvas, param, isAnimating);
	}

	private void RenderCore(SKCanvas canvas, LayerRenderParameter param, bool isAnimating)
	{
		canvas.Save();
		try
		{
			var zoom = param.Zoom;
			// 描画途中の配列差し替えで、震源・予報・ラベルが別のEEW集合を参照しないようスナップショット化する
			var currentEews = CurrentEews;
			var dimFinalEews = currentEews is not null && EewMapDisplay.ShouldDimFinalEews(currentEews);
			canvas.Translate((float)-param.LeftTopPixel.X, (float)-param.LeftTopPixel.Y);

			var pixelBound = param.PixelBound;
			// ラベルの重なり判定用 観測点と地点予測で共有する
			var fixedRect = new List<RectD>();

			RenderObservationPoints();
			RenderDebugObservationPoints();
			RenderDebugObservationHypocenter();

			void RenderDebugObservationPoints()
			{
				if (DebugObservationPoints is not { Length: > 0 } points)
					return;

				var radius = (float)Math.Max(8, zoom * 1.15);
				DebugObservationTextFont.Size = Math.Max(9, radius * .95f);
				DebugObservationTextStrokePaint.StrokeWidth = Math.Max(1.5f, radius * .16f);

				foreach (var point in points)
				{
					var center = point.Location.ToPixel(zoom);
					if (!pixelBound.Contains(center))
						continue;

					DebugObservationFillPaint.Color = point.Color;
					canvas.DrawCircle(center.AsSkPoint(), radius, DebugObservationFillPaint);
					canvas.DrawCircle(center.AsSkPoint(), radius + 3, DebugObservationOutlinePaint);

					var label = point.Intensity.ToShortString().Replace('*', '-');
					var labelWidth = DebugObservationTextFont.MeasureText(label);
					var labelOrigin = new SKPoint(center.AsSkPoint().X - labelWidth / 2, center.AsSkPoint().Y + DebugObservationTextFont.Size * .34f);
					canvas.DrawText(label, labelOrigin, SKTextAlign.Left, DebugObservationTextFont, DebugObservationTextStrokePaint);
					canvas.DrawText(label, labelOrigin, SKTextAlign.Left, DebugObservationTextFont, DebugObservationTextPaint);
				}
			}

			void RenderDebugObservationHypocenter()
			{
				if (DebugObservationHypocenter is not { } location)
					return;

				var center = location.ToPixel(zoom);
				if (_debugObservationStartedAt is { } startedAt && TravelTimeTableService.IsInitialized)
				{
					var (pDistance, sDistance) = TravelTimeTableService.CalcDistance(startedAt, DateTime.Now, DebugObservationDepth);
					if (pDistance is > 0)
					{
						PWavePaint.Color = new SKColor(0, 180, 255, 210);
						using var pWave = PathGenerator.MakeCirclePath(location, pDistance.Value * 1000, zoom);
						canvas.DrawPath(pWave, PWavePaint);
					}
					if (sDistance is > 0)
					{
						SWavePaint.Color = new SKColor(255, 95, 125, 225);
						using var sWave = PathGenerator.MakeCirclePath(location, sDistance.Value * 1000, zoom);
						canvas.DrawPath(sWave, SWavePaint);
					}
				}

				var pulse = (float)(.5 + .5 * Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds * Math.PI * 2));
				HypocenterBorderPen.Color = SKColors.White.WithAlpha(235);
				HypocenterPen.Color = SKColors.DeepPink;
				canvas.DrawCircle(center.AsSkPoint(), 8 + pulse * 5, HypocenterBorderPen);
				canvas.DrawCircle(center.AsSkPoint(), 5, HypocenterPen);
			}

			void RenderObservationPoints()
			{
				var mode = Config.KyoshinMonitor.DisplayMode;
				var isPga = mode == KyoshinMonitorDisplayMode.Pga;
				if (mode == KyoshinMonitorDisplayMode.Forecast || ObservationPoints is not { } points)
					return;
				var hasAnyReadings = points.Any(point => KyoshinMonitorDisplay.GetObservation(point, mode).Value is not null);
				var showNoDataFallback = !hasAnyReadings;

				// 全点分のピクセル座標のキャッシュを取得する(ズーム・配列が前回と同じ間は投影計算が発生しない)
				var pixels = _pointLayoutCache.Get(points, zoom).Pixels;
				var circleSize = (float)(Math.Max(1, zoom - 4) * 1.75);
				var circleVector = new PointD(circleSize, circleSize);
				var renderedPoints = new List<(RealtimeObservationPoint Point, PointD Center)>();

				// 描画対象の観測点のリストアップ
				for (var i = 0; i < points.Length; i++)
				{
					var point = points[i];
					var (value, _) = KyoshinMonitorDisplay.GetObservation(point, mode);
					if (!KyoshinMonitorDisplay.ShouldRenderObservation(
						value,
						mode,
						Config.RawIntensityObject.MinShownIntensity,
						Config.RawIntensityObject.ShowInvalidateIcon,
						point.IsTmpDisabled,
						hasAnyReadings))
						continue;

					var pointCenter = pixels[i];
					var bound = new RectD(pointCenter - circleVector, pointCenter + circleVector);
					if (!pixelBound.IntersectsWith(bound))
						continue;

					renderedPoints.Add((point, pointCenter));
					fixedRect.Add(bound);
				}

				var ordersRenderedPoints = renderedPoints.OrderByDescending(p => KyoshinMonitorDisplay.GetObservation(p.Point, mode).Value ?? -1000);
#if DEBUG
				// 観測点名の描画
				if (!isPga && zoom >= Config.RawIntensityObject.ShowNameZoomLevel)
					foreach (var (point, pixelCenter) in ordersRenderedPoints)
					{
						if (point.LatestIntensity is null && !point.HasValidHistory && Config.RawIntensityObject.ShowInvalidateIcon)
							continue;
						if (point.LatestIntensity < Config.RawIntensityObject.MinShownDetailIntensity)
							continue;

						var rawIntensity = point.LatestIntensity ?? 0;
						var intensity = Math.Clamp(rawIntensity, -3, 7);
						var origCenterPoint = pixelCenter + new PointD(circleSize + 2, TextFont.Size * .4);
						var centerPoint = origCenterPoint;

						var text =
#if DEBUG
							point.IntensityDiff.ToString("+0.0;-0.0") + " " +
#endif
							(zoom >= Config.RawIntensityObject.ShowNameZoomLevel ? point.Name + " " : "");

						if (point.IsTmpDisabled)
							text = "(異常値)" + text;

						var textWidth = TextFont.MeasureText(text);

						// デフォルトでは右側に
						var origBound = new RectD(
							centerPoint - new PointD(0, TextFont.Size * .7),
							centerPoint + new PointD(textWidth, TextFont.Size * .1));
						var bound = origBound;
						var linkOrigin = origBound.BottomLeft + new PointD(1, 1);

						// 文字の被りチェック
						if (fixedRect.Any(r => r.IntersectsWith(bound)))
						{
							// 左側での描画を試す
							var diffV = new PointD(bound.Width + (circleSize + 2) * 2, 0);
							bound = new RectD(bound.TopLeft - diffV, bound.BottomRight - diffV);
							centerPoint -= diffV;
							linkOrigin = bound.BottomRight + new PointD(-1, 1);

							if (fixedRect.Any(r => r.IntersectsWith(bound)))
							{
								// 上側での描画を試す
								var diffV2 = new PointD(bound.Width / 2 + (circleSize + 2), (circleSize + 2) * 2);
								bound = new RectD(origBound.TopLeft - diffV2, origBound.BottomRight - diffV2);
								centerPoint = origCenterPoint - diffV2;
								linkOrigin = bound.BottomRight - new PointD(bound.Width / 2, -1);

								if (fixedRect.Any(r => r.IntersectsWith(bound)))
								{
									// 下側での描画を試す
									var diffV3 = new PointD(bound.Width / 2 + (circleSize + 2), -((circleSize + 1) * 2));
									bound = new RectD(origBound.TopLeft - diffV3, origBound.BottomRight - diffV3);
									centerPoint = origCenterPoint - diffV3;
									linkOrigin = bound.BottomRight - new PointD(bound.Width / 2, 1);

									if (fixedRect.Any(r => r.IntersectsWith(bound)))
										continue;
								}
							}
						}
						fixedRect.Add(bound);

						TextBackgroundPaint.Color = point.LatestColor ?? SKColors.Gray;
						canvas.DrawLine(linkOrigin.AsSkPoint(), pixelCenter.AsSkPoint(), TextBackgroundPaint);

						canvas.DrawRect(
							(float)bound.Left,
							(float)(bound.Top + bound.Height),
							(float)bound.Width,
							2,
							TextBackgroundPaint);

						var loc = (centerPoint + new PointD(1, 0)).AsSkPoint();
						TextPaint.Style = SKPaintStyle.Stroke;
						TextPaint.Color = IsDarkTheme ? SKColors.Black : SKColors.White;
						canvas.DrawText(text, loc, SKTextAlign.Left, TextFont, TextPaint);
						TextPaint.Style = SKPaintStyle.Fill;
						TextPaint.Color = IsDarkTheme ? SKColors.White : SKColors.Black;
						canvas.DrawText(text, loc, SKTextAlign.Left, TextFont, TextPaint);
					}
#endif
				// 観測点本体の描画(リストアップ時に震度・画面内の判定は済んでいる)
				foreach (var (point, pointCenter) in ordersRenderedPoints.Reverse())
				{
					var (value, color) = KyoshinMonitorDisplay.GetObservation(point, mode);
					if (mode == KyoshinMonitorDisplayMode.MeasuredAndForecast && !point.IsTmpDisabled && value >= 0.5 && zoom >= 6)
					{
						FixedObjectRenderer.DrawIntensity(canvas, JmaIntensityExtensions.ToJmaIntensity(value.Value), pointCenter.AsSkPoint(), circleSize * 2, true, true);
						continue;
					}

					// 震度アイコンの描画
					//if (Config.RawIntensityObject.ShowIntensityIcon && !point.IsTmpDisabled && point.LatestIntensity is not null && color is not null)
					//{
					//	if (point.LatestIntensity >= 0.5)
					//	{
					//		FixedObjectRenderer.DrawIntensity(
					//			canvas,
					//			JmaIntensityExtensions.ToJmaIntensity(point.LatestIntensity),
					//			pointCenter.AsSkPoint(),
					//			circleSize * 2,
					//			true,
					//			true);
					//		continue;
					//	}
					//	// 震度1未満であればモノクロに
					//	var num = (byte)(color.Value.Red / 3 + color.Value.Green / 3 + color.Value.Blue / 3);
					//	color = new SKColor(num, num, num);
					//}
					// 無効な観測点
					if (value == null || !isPga && point.IsTmpDisabled)
					{
						// の描画
						if (Config.RawIntensityObject.ShowInvalidateIcon || showNoDataFallback)
						{
							if (point.IsTmpDisabled)
								InvalidatePaint.Color = point.LatestColor ?? SKColors.Gray;
							else if (showNoDataFallback)
								InvalidatePaint.Color = new SKColor(205, 215, 225, 205);
							canvas.DrawCircle(
								pointCenter.AsSkPoint(),
								circleSize,
								InvalidatePaint);
							if (point.IsTmpDisabled || showNoDataFallback)
								InvalidatePaint.Color = SKColors.Gray;
						}
						continue;
					}

					if (color is not null)
					{
						// ズーム6以上で影を描画（複数の半透明円で疑似的なぼかしを表現）
						if (zoom >= 6)
						{
							// 影の基本パラメータ
							var shadowOffset = circleSize * 0.15f; // 影のずれ幅
							var shadowLayers = (int)Math.Floor(zoom / 4); // 影のレイヤー数

							// 複数の半透明円を重ねて影を描画
							for (var i = shadowLayers; i > 0; i--)
							{
								var layerAlpha = (byte)(80 / shadowLayers); // 各レイヤーの透明度
								var layerSize = circleSize + (i * shadowOffset * 0.5f); // 各レイヤーのサイズ
								ShadowPaint.Color = new SKColor(0, 0, 0, layerAlpha);

								canvas.DrawCircle(
									pointCenter.AsSkPoint(),
									layerSize,
									ShadowPaint);
							}
						}

						PointPaint.Color = color.Value;
						// 観測点の色
						canvas.DrawCircle(
							pointCenter.AsSkPoint(),
							circleSize,
							PointPaint);
					}

#if DEBUG
					//if (point.Event != null)
					//{
					//	PointPaint.Color = TextPaint.Color = point.Event.DebugColor;
					//	TextPaint.Style = SKPaintStyle.Stroke;
					//	canvas.DrawCircle(
					//		pointCenter.AsSkPoint(),
					//		circleSize / 2,
					//		PointPaint);

					//	if (point.NearPoints is { } nps)
					//		foreach (var np in nps.Where(np => np.Point.IntensityDiff >= .5))
					//			if (np.Point.Event == null)
					//				canvas.DrawLine(pointCenter.AsSkPoint(), np.Point.Location.ToPixel(zoom).AsSkPoint(), TextPaint);
					//}
#endif
				}
			}

			RenderEews();
			void RenderEews()
			{
				if (currentEews == null)
					return;

				foreach (var eew in currentEews)
				{
					if (eew.Hypocenter?.Location == null)
						continue;

					// 震央
					var minSize = 8 + (zoom - 5) * 1.25;
					var maxSize = minSize + 1;

					var basePoint = eew.Hypocenter.Location.ToPixel(zoom);

					// TODO アニメーションがオフの時に点滅しない問題をなんとかする
					//   0 ~ 500 : 255 ~ 55
					// 501 ~ 999 : 55 ~ 255
					var ms = DateTime.Now.Millisecond;
					if (ms > 500)
						ms = 1000 - ms;
					var contentOpacity = EewMapDisplay.GetContentOpacity(eew, dimFinalEews);
					if (eew.IsCancelled)
					{
						// キャンセル報は従来の低彩度色を維持する
						HypocenterBorderPen.Color = CancelledHypocenterBorder;
						HypocenterPen.Color = CancelledHypocenter;
					}
					else
					{
						var pulseAlpha = IsHypocenterBlinkAnimation && !Config.Eew.DisableAnimation
							? (byte)(55 + (ms / 500.0 * 200))
							: byte.MaxValue;
						var borderColor = eew.IsWarning ? WarningHypocenterBorder : ForecastHypocenterBorder;
						var bodyColor = eew.IsWarning ? WarningHypocenter : ForecastHypocenter;
						HypocenterBorderPen.Color = EewMapDisplay.ApplyOpacity(borderColor.WithAlpha(pulseAlpha), contentOpacity);
						HypocenterPen.Color = EewMapDisplay.ApplyOpacity(bodyColor.WithAlpha(pulseAlpha), contentOpacity);
					}
					if (IsHypocenterBlinkAnimation || HostSeries.CurrentDisplayTime.Millisecond < 500 || !Config.Eew.DisableAnimation)
					{
						// 仮定震源要素もしくは精度が保証されていないときは円を表示させる
						if (eew.Hypocenter.IsTemporary || eew.Hypocenter.Accuracy?.LocationAccuracy == 1)
						{
							canvas.DrawCircle(basePoint.AsSkPoint(), (float)maxSize, HypocenterBorderPen);
							canvas.DrawCircle(basePoint.AsSkPoint(), (float)minSize, HypocenterPen);
						}
						else
						{
							canvas.DrawLine((basePoint - new PointD(maxSize, maxSize)).AsSkPoint(), (basePoint + new PointD(maxSize, maxSize)).AsSkPoint(), HypocenterBorderPen);
							canvas.DrawLine((basePoint - new PointD(-maxSize, maxSize)).AsSkPoint(), (basePoint + new PointD(-maxSize, maxSize)).AsSkPoint(), HypocenterBorderPen);
							canvas.DrawLine((basePoint - new PointD(minSize, minSize)).AsSkPoint(), (basePoint + new PointD(minSize, minSize)).AsSkPoint(), HypocenterPen);
							canvas.DrawLine((basePoint - new PointD(-minSize, minSize)).AsSkPoint(), (basePoint + new PointD(-minSize, minSize)).AsSkPoint(), HypocenterPen);
						}
					}

					// P/S波 仮定震源要素でなく、位置と精度が保証されているときのみ表示する
					if (!eew.IsCancelled && !eew.Hypocenter.IsTemporary && eew.Hypocenter.Accuracy?.LocationAccuracy != 1 && eew.Hypocenter.Accuracy?.DepthAccuracy != 1)
					{
						// 揺れの広がりを計算する
						// リプレイ中もしくは強震モニタの時刻をベースに表示するオプションが有効になっているときは強震モニタ側のタイマーを使用する
						(var p, var s) = TravelTimeTableService.CalcDistance(
							eew.Hypocenter.OccurrenceTime,
							HostSeries.CurrentDisplayTime,
							eew.Hypocenter.Depth);

						if (eew.IsWarning)
						{
							PWavePaint.Color = EewMapDisplay.ApplyOpacity(WarningPWave, contentOpacity);
							SWavePaint.Color = EewMapDisplay.ApplyOpacity(WarningSWave, contentOpacity);
						}
						else
						{
							PWavePaint.Color = EewMapDisplay.ApplyOpacity(ForecastPWave, contentOpacity);
							SWavePaint.Color = EewMapDisplay.ApplyOpacity(ForecastSWave, contentOpacity);
						}

						if (p is { } pDistance && pDistance > 0)
						{
							using var circle = PathGenerator.MakeCirclePath(eew.Hypocenter.Location, pDistance * 1000, param.Zoom);
							canvas.DrawPath(circle, PWavePaint);
						}

						if (s is { } sDistance && sDistance > 0)
						{
							using var circle = PathGenerator.MakeCirclePath(eew.Hypocenter.Location, sDistance * 1000, param.Zoom);
							if (eew.IsWarning ? IsWarningSWaveGradient : IsForecastSWaveGradient)
							{
								using var sgradPaint = new SKPaint
								{
									IsAntialias = true,
									Style = SKPaintStyle.Fill,
									Shader = SKShader.CreateRadialGradient(
										basePoint.AsSkPoint(),
										circle.Bounds.Height / 2,
										[
											EewMapDisplay.ApplyOpacity(
												(eew.IsWarning ? WarningSWave : ForecastSWave).WithAlpha(15),
												contentOpacity),
											EewMapDisplay.ApplyOpacity(
												(eew.IsWarning ? WarningSWave : ForecastSWave).WithAlpha(80),
												contentOpacity),
										],
										[.6f, 1f],
										SKShaderTileMode.Clamp
									)
								};
								canvas.DrawPath(circle, sgradPaint);
							}
							canvas.DrawPath(circle, SWavePaint);
						}
					}

					// 丸め誤差範囲の描画
					if (zoom >= 8.75)
					{
						HypocenterRangePen.Color = EewMapDisplay.ApplyOpacity(ForecastHypocenterBorder.WithAlpha(128), contentOpacity);
						var topLeft = new Location(eew.Hypocenter.Location.Latitude + 0.05f, eew.Hypocenter.Location.Longitude - 0.05f).ToPixel(zoom);
						var bottomRight = new Location(eew.Hypocenter.Location.Latitude - 0.05f, eew.Hypocenter.Location.Longitude + 0.05f).ToPixel(zoom);
						var rect = new SKRect(
							(float)topLeft.X,
							(float)topLeft.Y,
							(float)bottomRight.X,
							(float)bottomRight.Y
						);

						var widthLength = rect.Width * 0.2f;
						var heightLength = rect.Height * 0.2f;

						// 左上
						canvas.DrawLine(rect.Left, rect.Top, rect.Left + widthLength, rect.Top, HypocenterRangePen);
						canvas.DrawLine(rect.Left, rect.Top, rect.Left, rect.Top + heightLength, HypocenterRangePen);
						// 右上
						canvas.DrawLine(rect.Right, rect.Top, rect.Right - widthLength, rect.Top, HypocenterRangePen);
						canvas.DrawLine(rect.Right, rect.Top, rect.Right, rect.Top + heightLength, HypocenterRangePen);
						// 左下
						canvas.DrawLine(rect.Left, rect.Bottom, rect.Left + widthLength, rect.Bottom, HypocenterRangePen);
						canvas.DrawLine(rect.Left, rect.Bottom, rect.Left, rect.Bottom - heightLength, HypocenterRangePen);
						// 右下
						canvas.DrawLine(rect.Right, rect.Bottom, rect.Right - widthLength, rect.Bottom, HypocenterRangePen);
						canvas.DrawLine(rect.Right, rect.Bottom, rect.Right, rect.Bottom - heightLength, HypocenterRangePen);
					}
				}
			}

			RenderPointForecasts();
			void RenderPointForecasts()
			{
				if (!KyoshinMonitorDisplay.ShowsForecast(Config.KyoshinMonitor.DisplayMode) || !Config.Eew.ShowPointForecastOnMap || currentEews == null)
					return;

				var markerSize = (float)Math.Max(4, (zoom - 4) * 1.2);
				var markerVector = new PointD(markerSize, markerSize);

				foreach (var eew in currentEews)
				{
					if (eew.PointForecasts is not { } forecasts)
						continue;
					var contentOpacity = EewMapDisplay.GetContentOpacity(eew, dimFinalEews);
					var labelOpacity = EewMapDisplay.GetLabelOpacity(eew, dimFinalEews);

					foreach (var forecast in forecasts)
					{
						if (forecast.Location is not { } location)
							continue;

						var center = location.ToPixel(zoom);
						if (!pixelBound.IntersectsWith(new RectD(center - markerVector, center + markerVector)))
							continue;

						var color = EewMapDisplay.ApplyOpacity(
							FixedObjectRenderer.IntensityPaintCache[forecast.Intensity].Background.Color,
							contentOpacity);

						// 到達済みの場合は塗りをやめて枠のみにする
						if (forecast.IsArrived)
						{
							PointForecastStrokePaint.Color = color;
							canvas.DrawCircle(center.AsSkPoint(), markerSize, PointForecastStrokePaint);
						}
						else
						{
							PointForecastFillPaint.Color = color;
							canvas.DrawCircle(center.AsSkPoint(), markerSize, PointForecastFillPaint);
							PointForecastStrokePaint.Color = EewMapDisplay.ApplyOpacity(
								IsDarkTheme ? SKColors.White : SKColors.Black,
								contentOpacity);
							canvas.DrawCircle(center.AsSkPoint(), markerSize, PointForecastStrokePaint);
						}

						var text = $"{forecast.PointName} {KyoshinMonitorLib.JmaIntensityExtensions.ToShortString(forecast.Intensity).Replace('*', '-')}";
						if (forecast.RemainingSeconds is { } remaining && !forecast.IsArrived)
							text += $" / {Math.Ceiling(remaining):0}秒";

						var textWidth = TextFont.MeasureText(text);
						var textOrigin = center + new PointD(markerSize + 3, TextFont.Size * .4);
						var bound = new RectD(
							textOrigin - new PointD(0, TextFont.Size * .7),
							textOrigin + new PointD(textWidth, TextFont.Size * .1));

						TextBackgroundPaint.Color = EewMapDisplay.ApplyOpacity(new SKColor(0, 0, 0, 160), labelOpacity);
						canvas.DrawRect(
							(float)bound.Left - 2,
							(float)bound.Top - 1,
							(float)bound.Width + 4,
							(float)bound.Height + 3,
							TextBackgroundPaint);

						TextPaint.Style = SKPaintStyle.Fill;
						TextPaint.Color = EewMapDisplay.ApplyOpacity(SKColors.White, labelOpacity);
						canvas.DrawText(text, textOrigin.AsSkPoint(), SKTextAlign.Left, TextFont, TextPaint);

						fixedRect.Add(bound);
					}
				}
			}

			void RenderEewLabels()
			{
				// 単独EEWでは従来どおり地図を簡潔に保つ
				if (currentEews == null || !EewMapDisplay.ShouldShowLabels(currentEews))
					return;

				var markerRadius = (float)(8 + (zoom - 5) * 1.25 + 1);
				var viewport = new SKRect(
					(float)(param.PixelBound.Left + param.Padding.Left),
					(float)(param.PixelBound.Top + param.Padding.Top),
					(float)(param.PixelBound.Right - param.Padding.Right),
					(float)(param.PixelBound.Bottom - param.Padding.Bottom));
				var items = new List<EewMapDisplay.LabelItem>(currentEews.Length);
				foreach (var eew in currentEews)
				{
					if (eew.Hypocenter?.Location is not { } location)
						continue;
					var center = location.ToPixel(zoom).AsSkPoint();
					if (!viewport.Contains(center))
						continue;
					items.Add(new EewMapDisplay.LabelItem(items.Count, eew, center, markerRadius));
				}
				if (items.Count == 0)
					return;

				var placements = EewMapDisplay.BuildLabelLayout(items, viewport, dimFinalEews);
				foreach (var placementValue in placements)
				{
					if (placementValue is not { } placement)
						continue;

					EewLabelStrokePaint.Color = EewMapDisplay.ApplyOpacity(EewLabelStrokeColor, placement.Opacity);
					EewLabelFillPaint.Color = EewMapDisplay.ApplyOpacity(EewLabelFillColor, placement.Opacity);
					EewLeaderLinePaint.Color = EewMapDisplay.ApplyOpacity(EewLeaderLineColor, placement.Opacity);
					if (placement.LeaderLine is { } leaderLine)
						canvas.DrawLine(leaderLine.Start, leaderLine.End, EewLeaderLinePaint);
					MapLayerLabelRenderer.DrawLabelLines(
						canvas,
						placement.Lines,
						placement.Rect,
						EewLabelStrokePaint,
						EewLabelFillPaint);
				}
			}

			if (CurrentLocation != null)
			{
				var size = 5;

				var basePoint = CurrentLocation.ToPixel(param.Zoom);

				canvas.DrawLine((basePoint - new PointD(0, size)).AsSkPoint(), (basePoint + new PointD(0, size)).AsSkPoint(), CurrentLocationPen);
				canvas.DrawLine((basePoint - new PointD(size, 0)).AsSkPoint(), (basePoint + new PointD(size, 0)).AsSkPoint(), CurrentLocationPen);
			}

			// EEWラベルは地点予測や現在地マーカーに隠れないよう、EEW関連表示の最後に描画する
			RenderEewLabels();
			RenderHistoricalReplay();

			void RenderHistoricalReplay()
			{
				if (HostSeries.ReplayFileInformationHost.HistoricalReplayReportCount > 0)
					return;
				if (HostSeries.ReplayFileInformationHost.CurrentHistoricalHypocenter is not { Location: { } location } hypocenter)
					return;

				var center = location.ToPixel(zoom);
				if (HostSeries.ReplayFileInformationHost.IsHistoricalPropagationReplay && TravelTimeTableService.IsInitialized)
				{
					var depth = hypocenter.Depth >= 0 ? hypocenter.Depth : 10;
					var (pDistance, sDistance) = TravelTimeTableService.CalcDistance(
						hypocenter.OccurrenceTime,
						HostSeries.ReplayFileInformationHost.CurrentDisplayTime,
						depth);

					if (pDistance is > 0)
					{
						PWavePaint.Color = EewMapDisplay.ApplyOpacity(ForecastPWave, 230);
						using var pWave = PathGenerator.MakeCirclePath(location, pDistance.Value * 1000, zoom);
						canvas.DrawPath(pWave, PWavePaint);
					}

					if (sDistance is > 0)
					{
						SWavePaint.Color = EewMapDisplay.ApplyOpacity(ForecastSWave, 242);
						using var sWave = PathGenerator.MakeCirclePath(location, sDistance.Value * 1000, zoom);
						using var sWaveFill = new SKPaint
						{
							IsAntialias = true,
							Style = SKPaintStyle.Fill,
							Shader = SKShader.CreateRadialGradient(
								center.AsSkPoint(),
								sWave.Bounds.Height / 2,
								[ForecastSWave.WithAlpha(12), ForecastSWave.WithAlpha(55)],
								[.65f, 1f],
								SKShaderTileMode.Clamp),
						};
						canvas.DrawPath(sWave, sWaveFill);
						canvas.DrawPath(sWave, SWavePaint);
					}
				}

				var pulse = HostSeries.ReplayFileInformationHost.CurrentDisplayTime.Millisecond / 1000f;
				var markerRadius = 7 + pulse * 6;
				HypocenterBorderPen.Color = SKColors.White.WithAlpha(220);
				HypocenterPen.Color = SKColors.Tomato;
				canvas.DrawCircle(center.AsSkPoint(), markerRadius, HypocenterBorderPen);
				canvas.DrawCircle(center.AsSkPoint(), 5, HypocenterPen);
			}

#if DEBUG
			//if (KyoshinEvents != null)
			//	foreach (var evt in KyoshinEvents)
			//	{
			//		TextPaint.Color = evt.DebugColor;
			//		TextPaint.Style = SKPaintStyle.Stroke;
			//		var tl = evt.TopLeft.ToPixel(zoom).AsSkPoint();
			//		var br = evt.BottomRight.ToPixel(zoom).AsSkPoint() - tl;
			//		canvas.DrawRect(tl.X, tl.Y, br.X, br.Y, TextPaint);
			//	}
#endif
		}
		finally
		{
			canvas.Restore();
		}
	}
}
