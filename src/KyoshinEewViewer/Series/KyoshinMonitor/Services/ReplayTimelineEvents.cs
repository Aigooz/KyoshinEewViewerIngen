using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal static class ReplayTimelineEvents
{
	public static ReplayTimelineEvent[] Build(HistoricalReplayHypocenter? hypocenter, IEnumerable<Models.Eew> reports,
		IEnumerable<HistoricalTsunamiUpdate> tsunamiUpdates)
	{
		var events = new List<ReplayTimelineEvent>();
		if (hypocenter != null)
			events.Add(new(hypocenter.OccurrenceTime, "ReplayEventEarthquake", ReplayTimelineEventKind.Earthquake));
		var orderedReports = reports.OrderBy(e => e.ReceiveTime).DistinctBy(e => (e.Id, e.SerialNo)).ToArray();
		var firstWarning = orderedReports.FirstOrDefault(e => e.IsWarning && !e.IsCancelled);
		for (var i = 0; i < orderedReports.Length; i++)
		{
			var report = orderedReports[i];
			var key = i == 0 ? "ReplayEventFirstEew" : ReferenceEquals(report, firstWarning) ? "ReplayEventFirstEewWarning"
				: report.IsFinal ? "ReplayEventFinalEew" : "ReplayEventEew";
			events.Add(new(report.ReceiveTime, key, ReplayTimelineEventKind.Eew, $"#{report.SerialNo}"));
		}
		var firstAlert = true;
		foreach (var update in tsunamiUpdates.OrderBy(u => u.PublishedAt))
		{
			var isAlert = update.MajorWarningAreas is { Length: > 0 } || update.WarningAreas is { Length: > 0 } || update.AdvisoryAreas is { Length: > 0 };
			var key = update.AllAreasCleared ? "ReplayEventAllClear" : firstAlert && isAlert ? "ReplayEventFirstTsunami" : "ReplayEventTsunami";
			events.Add(new(update.PublishedAt, key, update.AllAreasCleared ? ReplayTimelineEventKind.AllClear : ReplayTimelineEventKind.Tsunami, update.Summary));
			if (isAlert) firstAlert = false;
		}
		return events.OrderBy(e => e.Time).ToArray();
	}
}
