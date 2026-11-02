using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinMonitorLib;
using KyoshinMonitorLib.SkiaImages;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public static class KyoshinMonitorDisplay
{
	private static readonly SKColor[] PgaRamp = [new(0, 0, 205), new(0, 72, 250), new(0, 208, 139), new(63, 250, 54),
		new(189, 255, 12), new(255, 255, 0), new(255, 221, 0), new(255, 144, 0), new(255, 68, 0), new(245, 0, 0), new(170, 0, 0)];

	public static SKColor GetPgaColor(double pga)
		=> GetRampColor(double.IsFinite(pga) && pga > 0 ? (Math.Log10(pga) + 2) * 2 : 0);

	public static SKColor GetIntensityColor(double intensity)
		=> GetRampColor(double.IsFinite(intensity) ? intensity + 3 : 0);

	private static SKColor GetRampColor(double position)
	{
		position = Math.Clamp(position, 0, 10);
		var index = Math.Min(9, (int)position);
		var fraction = position - index;
		var low = PgaRamp[index];
		var high = PgaRamp[index + 1];
		return new((byte)Math.Round(low.Red + (high.Red - low.Red) * fraction),
			(byte)Math.Round(low.Green + (high.Green - low.Green) * fraction), (byte)Math.Round(low.Blue + (high.Blue - low.Blue) * fraction));
	}

	public static bool ShowsForecast(KyoshinMonitorDisplayMode mode)
		=> mode is KyoshinMonitorDisplayMode.MeasuredAndForecast or KyoshinMonitorDisplayMode.Forecast;

	public static (double? Value, SKColor? Color) GetObservation(RealtimeObservationPoint point, KyoshinMonitorDisplayMode mode)
		=> mode switch
		{
			KyoshinMonitorDisplayMode.Pga => (point.LatestPga, point.LatestPgaColor),
			KyoshinMonitorDisplayMode.Forecast => (null, null),
			_ => (point.LatestIntensity, point.LatestColor),
		};

	public static bool ShouldRenderObservation(double? value, KyoshinMonitorDisplayMode mode, double minShownIntensity, bool showInvalidPoints, bool isTemporarilyDisabled, bool hasAnyReadings)
	{
		if (mode == KyoshinMonitorDisplayMode.Forecast)
			return false;
		// A delayed or unavailable feed should not make every station disappear at once.
		if (!hasAnyReadings)
			return true;
		if (mode == KyoshinMonitorDisplayMode.Pga)
			return value is not null;
		if (value is { } intensity && intensity < minShownIntensity)
			return false;
		if (value is null && !showInvalidPoints)
			return false;
		return showInvalidPoints || !isTemporarilyDisabled;
	}

	public static Dictionary<int, JmaIntensity> GetForecastIntensities(IEnumerable<Eew> eews)
		=> eews.Where(e => !e.IsCancelled)
			.SelectMany(e => e.IntensityForecastMap ?? [])
			.Where(p => p.Value is >= JmaIntensity.Int0 and <= JmaIntensity.Int7)
			.GroupBy(p => p.Key, p => p.Value)
			.ToDictionary(p => p.Key, p => p.Max());

	public static Dictionary<int, JmaIntensity> GetMaximumIntensities(IEnumerable<(int? AreaCode, JmaIntensity Intensity)> observations)
		=> observations
			.Where(p => p.AreaCode is not null && p.Intensity is >= JmaIntensity.Int1 and <= JmaIntensity.Int7)
			.GroupBy(p => p.AreaCode!.Value, p => p.Intensity)
			.ToDictionary(p => p.Key, p => p.Max());

	public static void ApplyPgaImage(IEnumerable<RealtimeObservationPoint> points, SKBitmap? bitmap)
	{
		foreach (var point in points)
		{
			point.LatestPga = null;
			point.LatestPgaColor = null;
			var location = point.ImageLocation;
			if (bitmap == null || location.X < 0 || location.Y < 0 || location.X >= bitmap.Width || location.Y >= bitmap.Height)
				continue;
			var color = bitmap.GetPixel(location.X, location.Y);
			if (!IsDataColor(color))
				continue;
			var value = ColorConverter.ConvertToPgaFromScale(ColorConverter.ConvertToScaleAtPolynomialInterpolation(color));
			if (!double.IsFinite(value) || value < 0)
				continue;
			point.LatestPga = value;
			point.LatestPgaColor = color;
		}
	}

	public static void ApplyForecastImage(IEnumerable<RealtimeObservationPoint> points, SKBitmap? bitmap)
	{
		foreach (var point in points)
		{
			point.LatestForecastIntensity = null;
			var location = point.ImageLocation;
			if (bitmap == null || location.X < 0 || location.Y < 0 || location.X >= bitmap.Width || location.Y >= bitmap.Height)
				continue;
			var color = bitmap.GetPixel(location.X, location.Y);
			// 予測画像の白い背景・灰色の境界線は震度データではない。
			if (!IsDataColor(color))
				continue;
			var intensity = ColorConverter.ConvertToIntensityFromScale(ColorConverter.ConvertToScaleAtPolynomialInterpolation(color));
			if (double.IsFinite(intensity) && intensity is >= -3 and <= 7.5)
				point.LatestForecastIntensity = intensity;
		}
	}

	private static bool IsDataColor(SKColor color)
		=> color.Alpha == 255 && Math.Max(color.Red, Math.Max(color.Green, color.Blue)) - Math.Min(color.Red, Math.Min(color.Green, color.Blue)) >= 20;
}
