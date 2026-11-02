using KyoshinMonitorLib;
using System;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

internal sealed record StationWaveform(
	Uri Source, string Code, string Name, string Region, Location Location,
	DateTime StartTime, double SamplingRate, int SampleCount, float[] PeakBins, bool HasTimingWarning)
{
	public const int BinsPerSecond = 10;
	public DateTime EndTime => StartTime.AddSeconds(SampleCount / SamplingRate);
	public double PeakAcceleration => PeakBins.Max();
	public float[] IntensityBins { get; init; } = [];

	public double? GetIntensity(DateTime time)
	{
		if (time < StartTime || time > EndTime || IntensityBins.Length == 0)
			return null;
		var index = time == EndTime ? IntensityBins.Length - 1 :
			(int)((time - StartTime).Ticks / (TimeSpan.TicksPerSecond / BinsPerSecond)) - 1;
		return index >= 0 && index < IntensityBins.Length && float.IsFinite(IntensityBins[index]) ? IntensityBins[index] : null;
	}

	// Only completed bins are visible, so seeking never reveals future samples.
	public double? GetPga(DateTime time)
	{
		if (time < StartTime || time > EndTime)
			return null;
		var last = time == EndTime ? PeakBins.Length - 1 :
			Math.Min(PeakBins.Length - 1, (int)((time - StartTime).Ticks / (TimeSpan.TicksPerSecond / BinsPerSecond)) - 1);
		if (last < 0)
			return null;
		var peak = 0f;
		for (var i = Math.Max(0, last - BinsPerSecond + 1); i <= last; i++)
			peak = Math.Max(peak, PeakBins[i]);
		return peak;
	}
}

internal sealed record StationWaveformArchive(Uri Source, StationWaveform[] Stations, int PublishedStationCount, bool IsLocalImport = false)
{
	public DateTime StartTime => Stations.Min(s => s.StartTime);
	public DateTime EndTime => Stations.Max(s => s.EndTime);
	public int LocalImportedStationCount => Stations.Count(s => s.Source.Scheme == "local-import");
	public int JmaStationCount => Stations.Length - LocalImportedStationCount;
}

public sealed record StationWaveformReading(string Name, string Value, string IntensityValue = "--");
