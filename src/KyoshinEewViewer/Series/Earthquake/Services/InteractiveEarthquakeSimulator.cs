using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.Earthquake.Services;

public sealed record SimulationSite(string Name, double Latitude, double Longitude, bool IsCoastal);
public sealed record SimulatedSiteResult(string Name, double DistanceKm, double? Intensity, TimeSpan PArrival, TimeSpan SArrival, TimeSpan? TsunamiArrival, double? WaveHeightMeters, string TsunamiLevel);
public sealed record IntensityContour(double Intensity, double RadiusKm);
public sealed record EarthquakeSimulationResult(double RuptureLengthKm, double RuptureWidthKm, double RuptureRadiusKm, bool TsunamiTriggered, string EpicenterType, string TsunamiMessage, string TsunamiLevel, IReadOnlyList<IntensityContour> Contours, IReadOnlyList<SimulatedSiteResult> Sites);

public static class InteractiveEarthquakeSimulator
{
	public static readonly SimulationSite[] PresetSites =
	[
		new("札幌", 43.0618, 141.3545, false), new("钏路沿岸", 42.985, 144.382, true),
		new("八户沿岸", 40.512, 141.488, true), new("宫古沿岸", 39.641, 141.957, true),
		new("仙台", 38.2682, 140.8694, false), new("石卷沿岸", 38.434, 141.303, true),
		new("小名滨沿岸", 36.947, 140.905, true), new("东京", 35.6812, 139.7671, false),
		new("铫子沿岸", 35.734, 140.857, true), new("御前崎沿岸", 34.603, 138.220, true),
		new("大阪", 34.6937, 135.5023, false), new("潮岬沿岸", 33.448, 135.762, true),
		new("高知", 33.559, 133.531, false), new("福冈", 33.5902, 130.4017, false),
		new("那霸沿岸", 26.212, 127.681, true), new("长野内陆参考点", 36.651, 138.181, false),
	];

	private static readonly double[] IntensityLevels = [1, 2, 3, 4, 5, 5.5, 6, 6.5, 7];
	private const double RigidityPa = 3.0e10;
	private const double ShallowSourceThresholdKm = 70;
	private const double TsunamiMagnitudeThreshold = 6.5;
	public const double TsunamiTravelSpeedKmPerSecond = 0.20;

	public static EarthquakeSimulationResult Calculate(double latitude, double longitude, double magnitude, double depthKm, bool offshoreReverseFault, bool? epicenterOnLand = null)
	{
		if (!double.IsFinite(latitude) || !double.IsFinite(longitude) || !double.IsFinite(magnitude) || !double.IsFinite(depthKm) ||
			latitude is < -90 or > 90 || longitude is < -180 or > 180 || magnitude is < 0 or > 10 || depthKm is < 0 or > 700)
			throw new ArgumentOutOfRangeException(nameof(latitude), "参数超出有效范围");

		// Wells & Coppersmith (1994), all-slip-type regressions; lengths and widths in km.
		var ruptureLength = Math.Pow(10, -2.44 + 0.59 * magnitude);
		var ruptureWidth = Math.Pow(10, -1.01 + 0.32 * magnitude);
		var ruptureRadius = Math.Sqrt(ruptureLength * ruptureWidth / Math.PI);
		var tsunami = epicenterOnLand == false && offshoreReverseFault && depthKm <= ShallowSourceThresholdKm && magnitude >= TsunamiMagnitudeThreshold;
		var epicenterType = epicenterOnLand switch { true => "陆地", false => "海域", _ => "未知（地图未就绪）" };
		var contours = IntensityLevels.Select(level => new IntensityContour(level, FindRadius(magnitude, depthKm, ruptureRadius, level))).ToArray();
		var sites = PresetSites.Select(site =>
		{
			var distance = DistanceKm(latitude, longitude, site.Latitude, site.Longitude);
			var ruptureDistance = Math.Sqrt(Math.Pow(Math.Max(0, distance - ruptureRadius), 2) + depthKm * depthKm);
			var intensity = EstimateIntensity(magnitude, depthKm, ruptureDistance);
			var pSeconds = Math.Sqrt(distance * distance + depthKm * depthKm) / 6.0;
			var sSeconds = Math.Sqrt(distance * distance + depthKm * depthKm) / 3.5;
			double? height = tsunami && site.IsCoastal ? EstimateWaveHeight(magnitude, depthKm, distance, ruptureLength, ruptureWidth) : null;
			var arrival = height.HasValue ? TimeSpan.FromSeconds(Math.Max(60, distance / TsunamiTravelSpeedKmPerSecond)) : (TimeSpan?)null;
			return new SimulatedSiteResult(site.Name, distance, intensity, TimeSpan.FromSeconds(pSeconds), TimeSpan.FromSeconds(sSeconds), arrival, height, TsunamiLevelFor(height));
		}).ToArray();
		var maxHeight = sites.Where(s => s.WaveHeightMeters.HasValue).Select(s => s.WaveHeightMeters!.Value).DefaultIfEmpty().Max();
		var levelText = TsunamiLevelFor(maxHeight);
		var message = tsunami
			? maxHeight > 0
				? $"已启动海啸情景估算（海域逆断层、深度 ≤ {ShallowSourceThresholdKm:F0} km、M ≥ {TsunamiMagnitudeThreshold:F1}）。预设沿岸站点最大估算波高 {maxHeight:F1} m，模拟等级为{levelText}；不是官方预警或数值海啸预报。"
				: $"震源条件满足海啸情景计算门槛（海域逆断层、深度 ≤ {ShallowSourceThresholdKm:F0} km、M ≥ {TsunamiMagnitudeThreshold:F1}），但预设沿岸站点没有达到可报告波高的估算结果；不是官方预警或数值海啸预报。"
		: BuildTsunamiSuppressionMessage(epicenterOnLand, offshoreReverseFault, depthKm, magnitude);
		return new(ruptureLength, ruptureWidth, ruptureRadius, tsunami, epicenterType, message, levelText, contours, sites);
	}

	public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
	{
		const double r = 6371.0088;
		var p1 = lat1 * Math.PI / 180; var p2 = lat2 * Math.PI / 180;
		var dp = (lat2 - lat1) * Math.PI / 180; var dl = (lon2 - lon1) * Math.PI / 180;
		var a = Math.Pow(Math.Sin(dp / 2), 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Pow(Math.Sin(dl / 2), 2);
		return 2 * r * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
	}

	public static double SurfaceWavefrontRadiusKm(double elapsedSeconds, double velocityKmPerSecond, double depthKm)
	{
		if (!double.IsFinite(elapsedSeconds) || !double.IsFinite(velocityKmPerSecond) || !double.IsFinite(depthKm) ||
			elapsedSeconds <= 0 || velocityKmPerSecond <= 0 || depthKm < 0)
			return 0;

		var travelDistance = elapsedSeconds * velocityKmPerSecond;
		return travelDistance > depthKm ? Math.Sqrt(travelDistance * travelDistance - depthKm * depthKm) : 0;
	}

	private static double EstimateIntensity(double magnitude, double depthKm, double ruptureDistanceKm)
	{
		// Japan regional PGA attenuation proxy, followed by the ShakeMap WGRW12 GMICE.
		var effectiveDistance = Math.Max(1, ruptureDistanceKm);
		var logPgaCmPerSecondSquared = 0.5 * magnitude + 0.0043 * depthKm + 0.61
			- Math.Log10(effectiveDistance + 0.0055 * Math.Pow(10, 0.5 * magnitude))
			- 0.003 * effectiveDistance;

		// Worden et al. (2012), PGA coefficients as implemented by USGS ShakeMap WGRW12.
		var mmi = logPgaCmPerSecondSquared < 0.14
			? 1.71 + 2.08 * logPgaCmPerSecondSquared
			: logPgaCmPerSecondSquared < 1.57
				? 1.78 + 1.55 * logPgaCmPerSecondSquared
				: -1.60 + 3.70 * logPgaCmPerSecondSquared;
		mmi += -0.91 + 1.02 * Math.Log10(Math.Clamp(effectiveDistance, 10, 300)) - 0.17 * Math.Clamp(magnitude, 3, 7.3);
		return Math.Clamp(mmi, 1, 10);
	}

	private static double FindRadius(double magnitude, double depthKm, double ruptureRadiusKm, double target)
	{
		var low = 0d; var high = 20000d;
		for (var i = 0; i < 40; i++)
		{
			var mid = (low + high) / 2;
			var ruptureDistance = Math.Sqrt(Math.Pow(Math.Max(0, mid - ruptureRadiusKm), 2) + depthKm * depthKm);
			var intensity = EstimateIntensity(magnitude, depthKm, ruptureDistance);
			if (intensity >= target) low = mid; else high = mid;
		}
		return low;
	}

	private static double? EstimateWaveHeight(double magnitude, double depth, double distance, double length, double width)
	{
		var momentNm = Math.Pow(10, 1.5 * magnitude + 9.1);
		var ruptureAreaM2 = Math.Max(1, length * width) * 1_000_000;
		var averageSlipM = momentNm / (RigidityPa * ruptureAreaM2);
		var verticalSourceDisplacementM = averageSlipM * 0.45;
		const double nearFieldCoastalAmplification = 6;
		var height = verticalSourceDisplacementM * nearFieldCoastalAmplification * Math.Exp(-distance / 450) * Math.Exp(-depth / 120);
		return height >= 0.01 ? Math.Min(height, 20) : null;
	}

	private static string BuildTsunamiSuppressionMessage(bool? epicenterOnLand, bool offshoreReverseFault, double depthKm, double magnitude)
	{
		var reasons = new List<string>();
		if (epicenterOnLand == true)
			reasons.Add("地图判定震中位于陆地");
		else if (epicenterOnLand is null)
			reasons.Add("地图数据尚未就绪，无法确认震中位于海域");
		if (!offshoreReverseFault)
			reasons.Add("未选择海域逆断层机制");
		if (depthKm > ShallowSourceThresholdKm)
			reasons.Add($"震源深度超过 {ShallowSourceThresholdKm:F0} km");
		if (magnitude < TsunamiMagnitudeThreshold)
			reasons.Add($"震级低于 M{TsunamiMagnitudeThreshold:F1}");
		return $"未启动海啸情景：{string.Join("；", reasons)}。快速判断仅用于交互演示。";
	}

	private static string TsunamiLevelFor(double? height) => height switch
	{
		>= 3 => "大津波警报", >= 1 => "津波警报", >= 0.2 => "海啸注意报", > 0 => "低于注意报基准", _ => "无"
	};
}
