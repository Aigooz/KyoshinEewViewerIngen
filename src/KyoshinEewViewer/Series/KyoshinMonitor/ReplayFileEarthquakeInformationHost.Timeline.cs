using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public partial class ReplayFileEarthquakeInformationHost
{
	public ReplayTimeline Timeline { get; } = new();
	public double TimelinePosition { get => Timeline.Position; set => SeekTime(Timeline.GetTime(value)); }
	private void ConfigureTimeline()
	{
		if (Runner is not { } runner) return;
		Timeline.Configure(runner.StartTime, runner.EndTime,
			Services.ReplayTimelineEvents.Build(CurrentHistoricalHypocenter, _historicalReplayReports, HistoricalTsunamiUpdates));
	}
	public void SeekTime(DateTime time)
	{
		Runner?.Seek(time);
		if (Runner is { } runner) Timeline.UpdateTime(runner.CurrentTime);
		NotifyPlaybackChanged();
	}
	public void SeekToEvent(ReplayTimelineEvent marker)
		=> SeekTime(ReplayTimelineEventNavigation.GetReplayStart(marker, Timeline.Start));
	[RelayCommand] private void StepBackward() => SeekTime(Timeline.GetStepTarget(-10));
	[RelayCommand] private void StepForward() => SeekTime(Timeline.GetStepTarget(10));
	[RelayCommand] private void PreviousTimelineWindow() => SeekTime(Timeline.MoveWindow(-1));
	[RelayCommand] private void NextTimelineWindow() => SeekTime(Timeline.MoveWindow(1));
	[RelayCommand] private void PreviousReplayEvent()
	{
		if (Timeline.GetAdjacentEvent(-1) is { } marker) SeekToEvent(marker);
	}
	[RelayCommand] private void NextReplayEvent()
	{
		if (Timeline.GetAdjacentEvent(1) is { } marker) SeekToEvent(marker);
	}
}
