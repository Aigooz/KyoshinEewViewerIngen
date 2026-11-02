using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Controls;

public sealed class ReplayEventMarkers : Panel
{
	public static readonly StyledProperty<ReplayTimeline?> TimelineProperty =
		AvaloniaProperty.Register<ReplayEventMarkers, ReplayTimeline?>(nameof(Timeline));
	public ReplayTimeline? Timeline { get => GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }
	public event Action<ReplayTimelineEvent>? SeekRequested;
	private readonly List<(Button Button, double Position, int Lane)> _markers = [];
	private double _lastWidth = -1;

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property != TimelineProperty) return;
		if (change.OldValue is ReplayTimeline oldTimeline) oldTimeline.PropertyChanged -= TimelineChanged;
		if (change.NewValue is ReplayTimeline timeline) timeline.PropertyChanged += TimelineChanged;
		Rebuild();
	}
	private void TimelineChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(ReplayTimeline.WindowStart) or nameof(ReplayTimeline.Events)) Rebuild();
	}
	private void Rebuild()
	{
		Children.Clear();
		_markers.Clear();
		if (Timeline is not { } timeline || timeline.WindowEnd <= timeline.WindowStart || Bounds.Width <= 0) return;
		var width = Math.Max(1, Bounds.Width - 20);
		foreach (var lane in new[] { 0, 1 })
		{
			var groups = new List<List<ReplayTimelineEvent>>();
			foreach (var marker in timeline.Events.Where(e => e.Time >= timeline.WindowStart && e.Time <= timeline.WindowEnd &&
				(e.Kind is ReplayTimelineEventKind.Tsunami or ReplayTimelineEventKind.AllClear ? 1 : 0) == lane))
			{
				if (groups.Count == 0 || (marker.Time - groups[^1][0].Time).TotalSeconds / (timeline.WindowEnd - timeline.WindowStart).TotalSeconds * width >= 18)
					groups.Add([]);
				groups[^1].Add(marker);
			}
			foreach (var group in groups)
			{
				var first = group[0];
				var color = Color.Parse(first.Kind switch
				{
					ReplayTimelineEventKind.Earthquake => "#E9B949", ReplayTimelineEventKind.Eew => "#EC6A6A",
					ReplayTimelineEventKind.AllClear => "#7CC68A", _ => "#42B8C4",
				});
				var button = new Button
				{
					Width = 16, Height = 12, Padding = new Thickness(0), Background = Brushes.Transparent,
					HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
					VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
					Content = new Border { Width = group.Count > 1 ? 10 : 4, Height = 7, CornerRadius = new CornerRadius(1), Background = new SolidColorBrush(color) },
				};
				ToolTip.SetTip(button, string.Join("\n", group.Select(e => e.Tooltip)));
				ToolTip.SetShowDelay(button, 0);
				if (group.Count == 1) button.Click += (_, _) => SeekRequested?.Invoke(first);
				else
				{
					var flyout = new MenuFlyout();
					foreach (var marker in group)
					{
						var item = new MenuItem { Header = marker.DisplayText };
						item.Click += (_, _) => SeekRequested?.Invoke(marker);
						flyout.Items.Add(item);
					}
					button.Flyout = flyout;
				}
				Children.Add(button);
				_markers.Add((button, (first.Time - timeline.WindowStart).TotalSeconds / (timeline.WindowEnd - timeline.WindowStart).TotalSeconds, lane));
			}
		}
		InvalidateMeasure();
	}
	protected override Size MeasureOverride(Size availableSize)
	{
		foreach (var child in Children) child.Measure(new Size(16, 12));
		return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 24);
	}
	protected override Size ArrangeOverride(Size finalSize)
	{
		foreach (var (button, position, lane) in _markers)
			button.Arrange(new Rect(2 + Math.Max(1, finalSize.Width - 20) * position, lane * 12, 16, 12));
		return finalSize;
	}
	protected override void OnSizeChanged(SizeChangedEventArgs e)
	{
		base.OnSizeChanged(e);
		if (Math.Abs(Bounds.Width - _lastWidth) < 0.1) return;
		_lastWidth = Bounds.Width;
		Rebuild();
	}
}
