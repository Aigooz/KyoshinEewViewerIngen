using KyoshinEewViewer.Core.Models;
using KyoshinMonitorLib;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

public sealed record RegionIntensityReading(string Region, JmaIntensity Intensity);

internal static class RegionIntensityAggregator
{
	public static RegionIntensityReading[] Build(IEnumerable<RealtimeObservationPoint> points)
		=> points
			.Where(point => !string.IsNullOrWhiteSpace(point.Region) && point.LatestIntensity is { } intensity && double.IsFinite(intensity))
			.Select(point => (Region: point.Region.Trim(), Intensity: point.LatestIntensity!.Value.ToJmaIntensity()))
			.Where(point => point.Intensity >= JmaIntensity.Int4)
			.GroupBy(point => point.Region, StringComparer.OrdinalIgnoreCase)
			.Select(group => new RegionIntensityReading(group.Key, group.Max(point => point.Intensity)))
			.OrderByDescending(point => point.Intensity)
			.ThenBy(point => point.Region, StringComparer.CurrentCulture)
			.ToArray();
}
