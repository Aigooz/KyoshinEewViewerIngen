using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class HistoricalTsunamiTimelineTests
{
	[Fact]
	public void SelectsLatestPublishedUpdateAtReplayTime()
	{
		var first = CreateUpdate(0);
		var second = CreateUpdate(15);
		var updates = new[] { first, second };
		var start = new DateTime(2011, 3, 11, 14, 49, 0);

		Assert.Equal(-1, HistoricalTsunamiTimeline.GetUpdateIndexAtTime(updates, start.AddTicks(-1)));
		Assert.Equal(0, HistoricalTsunamiTimeline.GetUpdateIndexAtTime(updates, start));
		Assert.Equal(0, HistoricalTsunamiTimeline.GetUpdateIndexAtTime(updates, start.AddMinutes(14)));
		Assert.Equal(1, HistoricalTsunamiTimeline.GetUpdateIndexAtTime(updates, start.AddMinutes(15)));
	}

	[Fact]
	public void ReplayEndsAtLastTsunamiUpdateWhenItIsLaterThanEarthquakeFrames()
	{
		var replayEnd = new DateTime(2011, 3, 11, 15, 30, 0);
		var updates = new[] { CreateUpdate(10), CreateUpdate(60) };

		Assert.Equal(updates[^1].PublishedAt, HistoricalTsunamiTimeline.GetReplayEndTime(replayEnd, updates));
		Assert.Equal(updates[^1].PublishedAt,
			HistoricalTsunamiTimeline.GetReplayEndTime(replayEnd.AddMinutes(-10), updates));
		Assert.Equal(replayEnd, HistoricalTsunamiTimeline.GetReplayEndTime(replayEnd, []));
	}

	[Fact]
	public void CarriesForwardUnmentionedLevelsAndMovesAreasWhenTheirWarningLevelChanges()
	{
		var updates = new[]
		{
			CreateUpdate(0) with { MajorWarningAreas = ["岩手県"], WarningAreas = ["青森県太平洋沿岸", "北海道太平洋沿岸中部"], AdvisoryAreas = ["千葉県内房"] },
			CreateUpdate(15) with { WarningAreas = ["岩手県"] },
		};

		var stateBeforeNextUpdate = HistoricalTsunamiTimeline.GetStateAtIndex(updates, 0);
		Assert.Equal(["岩手県"], stateBeforeNextUpdate.MajorWarningAreas);
		Assert.Equal(["北海道太平洋沿岸中部", "青森県太平洋沿岸"], stateBeforeNextUpdate.WarningAreas);
		Assert.Equal(["千葉県内房"], stateBeforeNextUpdate.AdvisoryAreas);

		var downgraded = HistoricalTsunamiTimeline.GetStateAtIndex(updates, 1);
		Assert.Empty(downgraded.MajorWarningAreas);
		Assert.Equal(["北海道太平洋沿岸中部", "岩手県", "青森県太平洋沿岸"], downgraded.WarningAreas);
		Assert.Equal(["千葉県内房"], downgraded.AdvisoryAreas);
	}

	[Fact]
	public void AppliesExplicitLevelClearAndAllAreasClearAndCanRebuildAfterBackwardSeek()
	{
		var updates = new[]
		{
			CreateUpdate(0) with { MajorWarningAreas = ["岩手県"], AdvisoryAreas = ["千葉県内房"] },
			CreateUpdate(15) with { MajorWarningAreasCleared = ["岩手県"] },
			CreateUpdate(30) with { AdvisoryAreasCleared = [] },
			CreateUpdate(45) with { AllAreasCleared = true },
		};

		Assert.Equal(["岩手県"], HistoricalTsunamiTimeline.GetStateAtIndex(updates, 0).MajorWarningAreas);
		Assert.Empty(HistoricalTsunamiTimeline.GetStateAtIndex(updates, 1).MajorWarningAreas);
		Assert.Empty(HistoricalTsunamiTimeline.GetStateAtIndex(updates, 2).AdvisoryAreas);
		var beforeFirstUpdate = HistoricalTsunamiTimeline.GetStateAtIndex(updates, -1);
		Assert.Empty(beforeFirstUpdate.MajorWarningAreas);
		Assert.Empty(beforeFirstUpdate.WarningAreas);
		Assert.Empty(beforeFirstUpdate.AdvisoryAreas);
		Assert.Empty(beforeFirstUpdate.ForecastAreas);
		var afterAllAreasCleared = HistoricalTsunamiTimeline.GetStateAtIndex(updates, 3);
		Assert.Empty(afterAllAreasCleared.MajorWarningAreas);
		Assert.Empty(afterAllAreasCleared.WarningAreas);
		Assert.Empty(afterAllAreasCleared.AdvisoryAreas);
		Assert.Empty(afterAllAreasCleared.ForecastAreas);
	}

	[Fact]
	public void ExpandsCompositeForecastAreasForMapAndKeepsEmptyStateHidden()
	{
		var mapInfo = HistoricalTsunamiTimeline.ToMapInfo(new(["東北地方太平洋沿岸"], [], [], []));

		Assert.NotNull(mapInfo);
		Assert.Equal([201, 210, 220, 250], mapInfo.MajorWarningAreas!.Select(area => area.Code));
		Assert.Null(HistoricalTsunamiTimeline.ToMapInfo(HistoricalTsunamiState.Empty));
	}

	[Fact]
	public void FullSnapshotsRemovePartiallyClearedAreasAndRebuildOnBackwardSeek()
	{
		var updates = new[]
		{
			CreateUpdate(0) with { MajorWarningAreas = ["石川県能登"], AdvisoryAreas = ["隠岐", "福岡県日本海沿岸"], IsFullSnapshot = true },
			CreateUpdate(15) with { AdvisoryAreas = ["石川県能登", "隠岐"], IsFullSnapshot = true },
		};
		var state = HistoricalTsunamiTimeline.GetStateAtIndex(updates, 1);
		Assert.Empty(state.MajorWarningAreas);
		Assert.Equal(["石川県能登", "隠岐"], state.AdvisoryAreas);
		Assert.Equal(["石川県能登"], HistoricalTsunamiTimeline.GetStateAtIndex(updates, 0).MajorWarningAreas);
		Assert.Empty(HistoricalTsunamiTimeline.GetStateAtIndex(updates, -1).AdvisoryAreas);
	}

	[Fact]
	public void ExposesDistinctTsunamiPublicationTimesForTheSharedReplayClock()
	{
		var first = CreateUpdate(10);
		var second = CreateUpdate(15);
		var updates = new[] { first, second, second with { Summary = "duplicate publication time" } };

		Assert.Equal([first.PublishedAt, second.PublishedAt], HistoricalTsunamiTimeline.GetPublicationTimes(updates));
	}

	private static HistoricalTsunamiUpdate CreateUpdate(int minutes)
		=> new(new DateTime(2011, 3, 11, 14, 49, 0).AddMinutes(minutes), $"update-{minutes}", [], [], [], [], null);
}
