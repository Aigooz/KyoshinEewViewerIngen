using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.Tsunami.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal static class HistoricalTsunamiTimeline
{
	private static readonly IReadOnlyDictionary<int, int[]> CompositeAreaCodes = new Dictionary<int, int[]>
	{
		[191] = [100, 101, 102], [192] = [110, 111], [281] = [200, 201, 202],
		[291] = [201, 210, 220, 250], [292] = [200, 202, 230, 240],
		[481] = [310, 311, 312], [482] = [312, 330], [483] = [340, 341],
		[484] = [360, 361], [485] = [390, 391], [486] = [391, 400],
		[491] = [300, 310, 311, 312, 330], [492] = [320, 321],
		[493] = [340, 341, 350, 360, 361, 370], [494] = [380, 390, 391, 400],
		[681] = [520, 521, 522], [682] = [550, 551], [683] = [600, 601],
		[691] = [522, 530, 580, 600, 610], [692] = [500, 520, 540, 550, 551, 700],
		[693] = [510, 521, 560, 570, 590, 601, 701], [781] = [700, 701],
		[782] = [710, 711, 712], [783] = [712, 720], [784] = [712, 730, 731],
		[785] = [712, 740], [786] = [750, 751], [787] = [770, 771, 772, 773],
		[791] = [710, 750, 751, 760, 770], [792] = [711, 712, 720, 730, 731, 740, 773],
		[793] = [771, 772], [891] = [800, 801, 802],
	};

	public static DateTime GetReplayEndTime(DateTime replayEndTime, IReadOnlyCollection<HistoricalTsunamiUpdate> updates)
		=> updates.Count == 0 ? replayEndTime : Max(replayEndTime, updates.Max(update => update.PublishedAt));

	public static DateTime[] GetPublicationTimes(IEnumerable<HistoricalTsunamiUpdate> updates)
		=> updates.Select(update => update.PublishedAt).Distinct().Order().ToArray();

	public static int GetUpdateIndexAtTime(IReadOnlyList<HistoricalTsunamiUpdate> updates, DateTime time)
	{
		var low = 0;
		var high = updates.Count;
		while (low < high)
		{
			var middle = low + (high - low) / 2;
			if (updates[middle].PublishedAt <= time)
				low = middle + 1;
			else
				high = middle;
		}
		return low - 1;
	}

	public static HistoricalTsunamiState GetStateAtIndex(IReadOnlyList<HistoricalTsunamiUpdate> updates, int index)
	{
		var major = new HashSet<string>(StringComparer.Ordinal);
		var warning = new HashSet<string>(StringComparer.Ordinal);
		var advisory = new HashSet<string>(StringComparer.Ordinal);
		var forecast = new HashSet<string>(StringComparer.Ordinal);
		for (var i = 0; i <= index && i < updates.Count; i++)
		{
			var update = updates[i];
			if (update.AllAreasCleared || update.IsFullSnapshot)
			{
				major.Clear();
				warning.Clear();
				advisory.Clear();
				forecast.Clear();
				if (update.AllAreasCleared)
					continue;
			}

			ApplyClearedAreas(update.MajorWarningAreasCleared, major);
			ApplyClearedAreas(update.WarningAreasCleared, warning);
			ApplyClearedAreas(update.AdvisoryAreasCleared, advisory);
			ApplyClearedAreas(update.ForecastAreasCleared, forecast);
			ApplyLevel(update.MajorWarningAreas, major, warning, advisory, forecast);
			ApplyLevel(update.WarningAreas, warning, major, advisory, forecast);
			ApplyLevel(update.AdvisoryAreas, advisory, major, warning, forecast);
			ApplyLevel(update.ForecastAreas, forecast, major, warning, advisory);
		}

		return new(major.Order(StringComparer.Ordinal).ToArray(), warning.Order(StringComparer.Ordinal).ToArray(),
			advisory.Order(StringComparer.Ordinal).ToArray(), forecast.Order(StringComparer.Ordinal).ToArray());
	}

	public static TsunamiInfo? ToMapInfo(HistoricalTsunamiState state)
	{
		var info = new TsunamiInfo
		{
			MajorWarningAreas = ToMapAreas(state.MajorWarningAreas),
			WarningAreas = ToMapAreas(state.WarningAreas),
			AdvisoryAreas = ToMapAreas(state.AdvisoryAreas),
			ForecastAreas = ToMapAreas(state.ForecastAreas),
		};
		return info.Level == TsunamiLevel.None ? null : info;
	}

	public static TsunamiLevel GetLevel(HistoricalTsunamiState state)
		=> state.MajorWarningAreas.Length > 0 ? TsunamiLevel.MajorWarning
			: state.WarningAreas.Length > 0 ? TsunamiLevel.Warning
			: state.AdvisoryAreas.Length > 0 ? TsunamiLevel.Advisory
			: state.ForecastAreas.Length > 0 ? TsunamiLevel.Forecast : TsunamiLevel.None;

	private static TsunamiWarningArea[]? ToMapAreas(IEnumerable<string> names)
	{
		var codes = new HashSet<int>();
		foreach (var name in names)
		{
			var match = CsvDictionary.AreaTsunami.FirstOrDefault(pair => string.Equals(pair.Value, name, StringComparison.Ordinal));
			if (match.Key == 0)
				continue;
			if (CompositeAreaCodes.TryGetValue(match.Key, out var compositeCodes))
				codes.UnionWith(compositeCodes);
			else
				codes.Add(match.Key);
		}

		var areas = codes.Order().Select(code => new TsunamiWarningArea(code,
			CsvDictionary.AreaTsunami.TryGetValue(code, out var areaName) ? areaName : code.ToString(), "", "")).ToArray();
		return areas.Length == 0 ? null : areas;
	}

	private static void ApplyLevel(string[]? areas, HashSet<string> current, params HashSet<string>[] otherLevels)
	{
		if (areas == null)
			return;

		foreach (var area in areas)
		{
			current.Add(area);
			foreach (var otherLevel in otherLevels)
				otherLevel.Remove(area);
		}
	}

	private static void ApplyClearedAreas(string[]? areas, HashSet<string> current)
	{
		if (areas == null)
			return;
		if (areas.Length == 0)
		{
			current.Clear();
			return;
		}
		current.ExceptWith(areas);
	}

	private static DateTime Max(DateTime first, DateTime second) => first >= second ? first : second;
}
