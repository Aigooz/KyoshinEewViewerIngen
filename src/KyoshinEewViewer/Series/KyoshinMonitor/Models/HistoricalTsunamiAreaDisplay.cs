using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Tsunami.Models;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

public sealed record HistoricalTsunamiAreaDisplay(string Area, string Forecast, TsunamiLevel Level)
{
	public string LevelLabel => LocalizedExtension.Get(Level switch
	{
		TsunamiLevel.MajorWarning => "HistoricalTsunamiMajorWarning",
		TsunamiLevel.Warning => "HistoricalTsunamiWarning",
		TsunamiLevel.Advisory => "HistoricalTsunamiAdvisory",
		_ => "HistoricalTsunamiForecast",
	});

	public bool IsMajorWarning => Level == TsunamiLevel.MajorWarning;
	public bool IsWarning => Level == TsunamiLevel.Warning;
	public bool IsAdvisory => Level == TsunamiLevel.Advisory;
	public bool IsForecast => Level == TsunamiLevel.Forecast;
}
