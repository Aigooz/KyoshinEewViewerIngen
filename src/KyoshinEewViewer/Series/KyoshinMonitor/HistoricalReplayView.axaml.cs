using Avalonia.Controls;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public partial class HistoricalReplayView : UserControl
{
	public HistoricalReplayView()
	{
		InitializeComponent();
		this.FindControl<Controls.ReplayEventMarkers>("ReplayEventMarkers")!.SeekRequested += marker =>
		{
			if (DataContext is HistoricalReplaySeries replay) replay.ReplayFileInformationHost.SeekToEvent(marker);
		};
	}
	private void ReplayEventSelected(object? sender, SelectionChangedEventArgs e)
	{
		if (sender is not ComboBox combo || combo.SelectedItem is not ReplayTimelineEvent marker || DataContext is not HistoricalReplaySeries replay) return;
		replay.ReplayFileInformationHost.SeekToEvent(marker);
		combo.SelectedIndex = -1;
	}
}
