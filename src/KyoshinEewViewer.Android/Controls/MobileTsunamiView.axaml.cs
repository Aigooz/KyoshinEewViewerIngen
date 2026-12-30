using Avalonia.Controls;
using Avalonia.Interactivity;
using KyoshinEewViewer.Series.Tsunami;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileTsunamiView : UserControl
{
	public MobileTsunamiView()
	{
		InitializeComponent();
	}

	private async void Restart_Click(object? sender, RoutedEventArgs e)
	{
		if (DataContext is TsunamiSeries series)
			await series.Restart();
	}
}
