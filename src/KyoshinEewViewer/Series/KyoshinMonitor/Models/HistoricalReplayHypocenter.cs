using KyoshinMonitorLib;
using System;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

public sealed record HistoricalReplayHypocenter(
	DateTime OccurrenceTime,
	string? Place,
	Location? Location,
	float? Magnitude,
	int Depth,
	JmaIntensity Intensity)
{
	public bool IsKnownIntensity => Intensity is not JmaIntensity.Unknown and not JmaIntensity.Error;
	public bool IsKnownDepth => Depth > 0;
	public bool IsUnknownDepth => Depth < 0;
	public bool IsVeryShallow => Depth == 0;
}
