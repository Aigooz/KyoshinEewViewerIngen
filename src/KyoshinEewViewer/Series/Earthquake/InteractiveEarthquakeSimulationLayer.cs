using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Layers;
using KyoshinEewViewer.Series.Earthquake.Services;
using KyoshinMonitorLib;
using SkiaSharp;
using System;
using System.Linq;
using Avalonia.Input;

namespace KyoshinEewViewer.Series.Earthquake;

public sealed class InteractiveEarthquakeSimulationLayer : MapLayer
{
	public event Action<double, double>? EpicenterSelected;

	private static readonly SKPaint[] ContourPaints =
	[
		new() { Style = SKPaintStyle.Stroke, Color = new SKColor(72, 132, 203, 110), StrokeWidth = 2, IsAntialias = true },
		new() { Style = SKPaintStyle.Stroke, Color = new SKColor(74, 166, 147, 135), StrokeWidth = 2, IsAntialias = true },
		new() { Style = SKPaintStyle.Stroke, Color = new SKColor(199, 180, 64, 160), StrokeWidth = 2, IsAntialias = true },
		new() { Style = SKPaintStyle.Stroke, Color = new SKColor(226, 129, 54, 180), StrokeWidth = 2, IsAntialias = true },
		new() { Style = SKPaintStyle.Stroke, Color = new SKColor(210, 65, 65, 205), StrokeWidth = 2.5f, IsAntialias = true },
	];
	private static readonly SKPaint SitePaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
	private static readonly SKPaint EpicenterPaint = new() { Style = SKPaintStyle.Fill, Color = new SKColor(199, 43, 52), IsAntialias = true };
	private static readonly SKPaint OutlinePaint = new() { Style = SKPaintStyle.Stroke, Color = SKColors.White, StrokeWidth = 2, IsAntialias = true };
	private static readonly SKPaint PWavePaint = new() { Style = SKPaintStyle.Stroke, Color = new SKColor(34, 174, 221, 205), StrokeWidth = 2.5f, IsAntialias = true };
	private static readonly SKPaint SWavePaint = new() { Style = SKPaintStyle.Stroke, Color = new SKColor(250, 172, 55, 225), StrokeWidth = 3, IsAntialias = true };
	private static readonly SKPaint TsunamiWavePaint = new() { Style = SKPaintStyle.Stroke, Color = new SKColor(32, 115, 223, 220), StrokeWidth = 3, IsAntialias = true };
	private static readonly SKPaint TextPaint = new() { Color = SKColors.Black, IsAntialias = true };
	private static readonly SKPaint TextOutlinePaint = new() { Style = SKPaintStyle.Stroke, Color = SKColors.White, StrokeWidth = 3, IsAntialias = true };
	private static readonly SKFont TextFont = new(KyoshinEewViewerFonts.MainRegular, 12) { Edging = SKFontEdging.SubpixelAntialias };

	private Location? _epicenter;
	private EarthquakeSimulationResult? _result;
	private double _elapsedSeconds;
	private double _depthKm;

	public override bool NeedPersistentUpdate => false;

	public void Update(double latitude, double longitude, double depthKm, EarthquakeSimulationResult result, double elapsedSeconds = 0)
	{
		_epicenter = new Location((float)latitude, (float)longitude);
		_result = result;
		_depthKm = Math.Max(0, depthKm);
		_elapsedSeconds = Math.Max(0, elapsedSeconds);
		RefreshRequest();
	}

	public void SetElapsedSeconds(double elapsedSeconds)
	{
		_elapsedSeconds = Math.Max(0, elapsedSeconds);
		RefreshRequest();
	}

	public override void RefreshResourceCache(WindowTheme targetControl) { }

	public override bool OnMouseClick(Location location, PointD screenPosition, MouseButton button, LayerRenderParameter param)
	{
		if (button != MouseButton.Left)
			return false;

		EpicenterSelected?.Invoke(location.Latitude, location.Longitude);
		return true;
	}

	public override void Render(SKCanvas canvas, LayerRenderParameter param, bool isAnimating)
	{
		if (_epicenter is not { } epicenter || _result is not { } result)
			return;

		canvas.Save();
		try
		{
			canvas.Translate((float)-param.LeftTopPixel.X, (float)-param.LeftTopPixel.Y);
			var contours = result.Contours.Where(c => c.RadiusKm > 0).ToArray();
			for (var i = 0; i < contours.Length; i++)
			{
				using var path = PathGenerator.MakeCirclePath(epicenter, contours[i].RadiusKm * 1000, param.Zoom, 120);
				var paint = ContourPaints[Math.Min(i * ContourPaints.Length / Math.Max(1, contours.Length), ContourPaints.Length - 1)];
				paint.StrokeWidth = 1.5f;
				canvas.DrawPath(path, paint);
			}
			RenderWavefront(canvas, epicenter, InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(_elapsedSeconds, 6.0, _depthKm), PWavePaint, param, 20000);
			RenderWavefront(canvas, epicenter, InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(_elapsedSeconds, 3.5, _depthKm), SWavePaint, param, 20000);
			if (result.TsunamiTriggered)
				RenderWavefront(canvas, epicenter, _elapsedSeconds * InteractiveEarthquakeSimulator.TsunamiTravelSpeedKmPerSecond, TsunamiWavePaint, param, 20000);

			foreach (var site in InteractiveEarthquakeSimulator.PresetSites)
			{
				var point = new Location((float)site.Latitude, (float)site.Longitude).ToPixel(param.Zoom).AsSkPoint();
				var siteResult = result.Sites.FirstOrDefault(s => s.Name == site.Name);
				var intensity = siteResult?.Intensity;
				var hasSArrived = siteResult is { } s && _elapsedSeconds >= s.SArrival.TotalSeconds;
				var hasTsunamiArrived = result.TsunamiTriggered && site.IsCoastal && siteResult?.TsunamiArrival is { } tsunamiArrival && _elapsedSeconds >= tsunamiArrival.TotalSeconds;
				SitePaint.Color = hasTsunamiArrived ? new SKColor(26, 151, 173) : hasSArrived ? IntensityColor(intensity ?? 0) : _elapsedSeconds >= (siteResult?.PArrival.TotalSeconds ?? double.MaxValue)
					? new SKColor(34, 174, 221)
					: new SKColor(105, 115, 126);
				canvas.DrawCircle(point, 4, OutlinePaint);
				canvas.DrawCircle(point, 3, SitePaint);
				if (param.Zoom >= 6.5)
				{
					var label = hasTsunamiArrived ? $"{site.Name} 津波" : hasSArrived && intensity is { } value ? $"{site.Name} {value:F1}" : site.Name;
					canvas.DrawText(label, point.X + 6, point.Y - 5, SKTextAlign.Left, TextFont, TextOutlinePaint);
					canvas.DrawText(label, point.X + 6, point.Y - 5, SKTextAlign.Left, TextFont, TextPaint);
				}
			}

			var center = epicenter.ToPixel(param.Zoom).AsSkPoint();
			canvas.DrawCircle(center, 9, OutlinePaint);
			canvas.DrawCircle(center, 6, EpicenterPaint);
			var epicenterLabel = "震中";
			canvas.DrawText(epicenterLabel, center.X + 10, center.Y - 8, SKTextAlign.Left, TextFont, TextOutlinePaint);
			canvas.DrawText(epicenterLabel, center.X + 10, center.Y - 8, SKTextAlign.Left, TextFont, TextPaint);
		}
		finally
		{
			canvas.Restore();
		}
	}

	private static void RenderWavefront(SKCanvas canvas, Location epicenter, double radiusKm, SKPaint paint, LayerRenderParameter param, double maxRadiusKm)
	{
		radiusKm = Math.Clamp(radiusKm, 0, maxRadiusKm);
		if (radiusKm < 1)
			return;
		using var path = PathGenerator.MakeCirclePath(epicenter, radiusKm * 1000, param.Zoom, 180);
		canvas.DrawPath(path, paint);
	}

	private static SKColor IntensityColor(double intensity) => intensity switch
	{
		>= 7 => new SKColor(134, 37, 136),
		>= 6 => new SKColor(210, 56, 60),
		>= 5 => new SKColor(234, 128, 39),
		>= 4 => new SKColor(221, 190, 47),
		>= 3 => new SKColor(61, 155, 105),
		_ => new SKColor(53, 127, 181),
	};
}
