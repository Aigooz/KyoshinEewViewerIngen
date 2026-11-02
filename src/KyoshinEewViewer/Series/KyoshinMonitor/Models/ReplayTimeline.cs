using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Localization;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Models;

public enum ReplayTimelineEventKind { Earthquake, Eew, Tsunami, AllClear }

public static class ReplayTimelineEventNavigation
{
	public static readonly TimeSpan LeadTime = TimeSpan.FromSeconds(6);

	public static DateTime GetReplayStart(ReplayTimelineEvent marker, DateTime replayStart)
		=> marker.Time - LeadTime < replayStart ? replayStart : marker.Time - LeadTime;
}

public sealed record ReplayTimelineEvent(DateTime Time, string TitleKey, ReplayTimelineEventKind Kind, string? Detail = null)
{
	public string Title => LocalizedExtension.Get(TitleKey);
	public string DisplayText => $"{Time:MM/dd HH:mm:ss}  {Title}";
	public string Tooltip => DisplayText + (string.IsNullOrWhiteSpace(Detail) ? "" : $"\n{Detail}");
}

public sealed class ReplayTimeline : ObservableObject
{
	private static readonly TimeSpan[] WindowDurations = [TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6)];
	private int _selectedScaleIndex;
	public int SelectedScaleIndex
	{
		get => _selectedScaleIndex;
		set
		{
			if (value < 0 || value > WindowDurations.Length || !SetProperty(ref _selectedScaleIndex, value))
				return;
			SetWindow(CurrentTime - TimeSpan.FromTicks(WindowDuration.Ticks / 2));
		}
	}
	public string[] Scales => ["10 min", "1 h", "6 h", LocalizedExtension.Get("ReplayTimelineFull")];
	public DateTime Start { get; private set; }
	public DateTime End { get; private set; }
	public DateTime CurrentTime { get; private set; }
	public DateTime WindowStart { get; private set; }
	public DateTime WindowEnd { get; private set; }
	public ReplayTimelineEvent[] Events { get; private set; } = [];
	public TimeSpan WindowDuration => End <= Start ? TimeSpan.Zero : _selectedScaleIndex == WindowDurations.Length
		? End - Start : TimeSpan.FromTicks(Math.Min((End - Start).Ticks, WindowDurations[_selectedScaleIndex].Ticks));
	public double Position => WindowEnd <= WindowStart ? 0 : Math.Clamp((CurrentTime - WindowStart).TotalSeconds / (WindowEnd - WindowStart).TotalSeconds, 0, 1);
	public double SmallChange => 1 / Math.Max(1, WindowDuration.TotalSeconds);
	public double LargeChange => 10 * SmallChange;
	public string StartText => End <= Start ? "--:--:--" : WindowStart.ToString("MM/dd HH:mm:ss");
	public string EndText => End <= Start ? "--:--:--" : WindowEnd.ToString("MM/dd HH:mm:ss");
	public bool CanMoveBack => WindowStart > Start;
	public bool CanMoveForward => WindowEnd < End;

	public void Configure(DateTime start, DateTime end, IEnumerable<ReplayTimelineEvent> events)
	{
		Start = start;
		End = end < start ? start : end;
		CurrentTime = Start;
		_selectedScaleIndex = 0;
		Events = events.Where(e => e.Time >= Start && e.Time <= End).OrderBy(e => e.Time).ToArray();
		OnPropertyChanged(nameof(Events));
		OnPropertyChanged(nameof(SelectedScaleIndex));
		SetWindow(Start);
	}

	public void UpdateTime(DateTime time)
	{
		CurrentTime = Clamp(time);
		if (CurrentTime < WindowStart || CurrentTime > WindowEnd)
			SetWindow(CurrentTime - TimeSpan.FromTicks(WindowDuration.Ticks / 4));
		OnPropertyChanged(nameof(Position));
	}

	public DateTime GetTime(double position) => WindowStart.AddTicks((long)((WindowEnd - WindowStart).Ticks * Math.Clamp(position, 0, 1)));
	public DateTime GetStepTarget(double seconds) => Clamp(CurrentTime.AddSeconds(seconds));
	public DateTime MoveWindow(int direction)
	{
		var offset = CurrentTime - WindowStart;
		SetWindow(WindowStart + TimeSpan.FromTicks(WindowDuration.Ticks * Math.Sign(direction)));
		return Clamp(WindowStart + offset);
	}
	public ReplayTimelineEvent? GetAdjacentEvent(int direction) => direction < 0
		? Events.LastOrDefault(e => e.Time < CurrentTime.AddMilliseconds(-100))
		: Events.FirstOrDefault(e => e.Time > CurrentTime.AddMilliseconds(100));
	public void RefreshLanguage()
	{
		Events = Events.Select(e => e with { }).ToArray();
		OnPropertyChanged(nameof(Events));
		OnPropertyChanged(nameof(Scales));
	}
	private DateTime Clamp(DateTime time) => time < Start ? Start : time > End ? End : time;
	private void SetWindow(DateTime start)
	{
		WindowStart = start < Start ? Start : start > End - WindowDuration ? End - WindowDuration : start;
		WindowEnd = WindowStart + WindowDuration;
		foreach (var name in new[] { nameof(WindowStart), nameof(WindowEnd), nameof(Position), nameof(StartText), nameof(EndText),
			nameof(SmallChange), nameof(LargeChange), nameof(CanMoveBack), nameof(CanMoveForward) })
			OnPropertyChanged(name);
	}
}
