using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class ReplayTimelineTests
{
	private static readonly DateTime Start = new(2011, 3, 11, 14, 46, 0);

	[Fact]
	public void LongReplayDefaultsToTenMinuteWindowWithoutTruncatingTheArchive()
	{
		var timeline = CreateTimeline();
		Assert.Equal(TimeSpan.FromMinutes(10), timeline.WindowDuration);
		Assert.Equal(Start.AddDays(2), timeline.End);
		Assert.Equal(Start.AddMinutes(5), timeline.GetTime(0.5));
		Assert.Equal(Start.AddSeconds(1), timeline.GetTime(timeline.SmallChange));
		Assert.False(timeline.CanMoveBack);
		Assert.True(timeline.CanMoveForward);
	}

	[Theory]
	[InlineData(0, 600)]
	[InlineData(1, 3600)]
	[InlineData(2, 21600)]
	[InlineData(3, 172800)]
	public void ScalesPreserveTimeAndClampAtTheArchiveEdges(int scale, int seconds)
	{
		var timeline = CreateTimeline();
		timeline.UpdateTime(Start.AddHours(15));
		timeline.SelectedScaleIndex = scale;
		Assert.Equal(Start.AddHours(15), timeline.CurrentTime);
		Assert.Equal(seconds, timeline.WindowDuration.TotalSeconds);
		Assert.InRange(timeline.CurrentTime, timeline.WindowStart, timeline.WindowEnd);
		timeline.UpdateTime(timeline.End);
		Assert.Equal(timeline.End, timeline.WindowEnd);
		Assert.False(timeline.CanMoveForward);
		Assert.Equal(timeline.End, timeline.GetTime(2));
		Assert.Equal(timeline.WindowStart, timeline.GetTime(-2));
		timeline.UpdateTime(Start);
		Assert.Equal(Start, timeline.WindowStart);
		Assert.False(timeline.CanMoveBack);
	}

	[Fact]
	public void PagingStepsAndEventJumpsRemainAvailableAcrossDays()
	{
		var timeline = CreateTimeline();
		timeline.UpdateTime(Start.AddMinutes(3));
		Assert.Equal(Start.AddMinutes(13), timeline.MoveWindow(1));
		Assert.Equal(Start.AddMinutes(10), timeline.WindowStart);
		timeline.UpdateTime(Start.AddMinutes(13));
		Assert.Equal(Start.AddMinutes(13).AddSeconds(-10), timeline.GetStepTarget(-10));
		Assert.Equal(Start.AddDays(2).AddSeconds(-6), ReplayTimelineEventNavigation.GetReplayStart(timeline.GetAdjacentEvent(1)!, timeline.Start));
		Assert.Equal(Start, ReplayTimelineEventNavigation.GetReplayStart(timeline.GetAdjacentEvent(-1)!, timeline.Start));
		timeline.UpdateTime(timeline.End);
		Assert.Null(timeline.GetAdjacentEvent(1));
		Assert.Equal(timeline.End, timeline.GetStepTarget(10));
		timeline.UpdateTime(Start);
		Assert.Equal(Start, timeline.GetStepTarget(-10));
	}

	[Fact]
	public void EventNavigationStartsSixSecondsBeforeEventAndClampsAtReplayStart()
	{
		var eventAfterStart = new ReplayTimelineEvent(Start.AddSeconds(30), "ReplayEventEew", ReplayTimelineEventKind.Eew);
		var eventNearStart = new ReplayTimelineEvent(Start.AddSeconds(4), "ReplayEventEarthquake", ReplayTimelineEventKind.Earthquake);

		Assert.Equal(Start.AddSeconds(24), ReplayTimelineEventNavigation.GetReplayStart(eventAfterStart, Start));
		Assert.Equal(Start, ReplayTimelineEventNavigation.GetReplayStart(eventNearStart, Start));
	}

	[Fact]
	public void ShortAndEmptyReplaysHaveFinitePositionsAndValidWindows()
	{
		var timeline = new ReplayTimeline();
		timeline.Configure(Start, Start.AddSeconds(20), []);
		Assert.Equal(Start.AddSeconds(20), timeline.WindowEnd);
		timeline.UpdateTime(Start.AddSeconds(10));
		Assert.Equal(0.5, timeline.Position);
		timeline.Configure(Start, Start, []);
		Assert.Equal(0, timeline.Position);
		Assert.Equal(Start, timeline.GetTime(1));
		Assert.False(timeline.CanMoveForward);
	}

	[Fact]
	public void EventsIncludeFirstEewFirstWarningFirstTsunamiUpdatesAndAllClear()
	{
		var first = new Eew
		{
			Id = "test", Source = EewSource.JmaArchive, DisplaySource = "test", ReceiveTime = Start.AddSeconds(10),
			SerialNo = 1, IsFinal = false, IsWarning = false, Hypocenter = null,
		};
		var reports = new[] { first with { ReceiveTime = Start.AddSeconds(20), SerialNo = 2, IsWarning = true }, first,
			first with { ReceiveTime = Start.AddSeconds(30), SerialNo = 3, IsFinal = true } };
		var updates = new[]
		{
			new HistoricalTsunamiUpdate(Start.AddMinutes(3), "first", ["岩手県"], [], [], [], null),
			new HistoricalTsunamiUpdate(Start.AddHours(2), "next", null, ["岩手県"], null, null, null),
			new HistoricalTsunamiUpdate(Start.AddDays(2), "clear", null, null, null, null, null, AllAreasCleared: true),
		};
		var events = ReplayTimelineEvents.Build(new(Start, "test", null, 9, 24, KyoshinMonitorLib.JmaIntensity.Int7), reports, updates);
		Assert.Equal(["ReplayEventEarthquake", "ReplayEventFirstEew", "ReplayEventFirstEewWarning", "ReplayEventFinalEew",
			"ReplayEventFirstTsunami", "ReplayEventTsunami", "ReplayEventAllClear"], events.Select(e => e.TitleKey));
		Assert.Equal(Start.AddDays(2), events[^1].Time);
		Assert.Equal(ReplayTimelineEventKind.AllClear, events[^1].Kind);
	}

	private static ReplayTimeline CreateTimeline()
	{
		var timeline = new ReplayTimeline();
		timeline.Configure(Start, Start.AddDays(2), [new(Start, "ReplayEventEarthquake", ReplayTimelineEventKind.Earthquake),
			new(Start.AddDays(2), "ReplayEventAllClear", ReplayTimelineEventKind.AllClear)]);
		return timeline;
	}
}
