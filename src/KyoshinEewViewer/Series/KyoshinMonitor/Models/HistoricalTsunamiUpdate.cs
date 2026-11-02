using System;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

public sealed record HistoricalTsunamiUpdate(
	DateTime PublishedAt,
	string Summary,
	string[]? MajorWarningAreas,
	string[]? WarningAreas,
	string[]? AdvisoryAreas,
	string[]? ForecastAreas,
	Uri? MapUri,
	bool AllAreasCleared = false,
	string[]? MajorWarningAreasCleared = null,
	string[]? WarningAreasCleared = null,
	string[]? AdvisoryAreasCleared = null,
	string[]? ForecastAreasCleared = null,
	bool IsFullSnapshot = false);

public sealed record HistoricalTsunamiState(
	string[] MajorWarningAreas,
	string[] WarningAreas,
	string[] AdvisoryAreas,
	string[] ForecastAreas)
{
	public static HistoricalTsunamiState Empty { get; } = new([], [], [], []);
}

public sealed record HistoricalTsunamiArchiveImage(string Title, Uri Source);

public sealed record HistoricalTsunamiObservation(string Area, string Forecast, string ObservedHeight);
