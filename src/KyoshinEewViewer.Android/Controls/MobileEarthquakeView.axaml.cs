using Avalonia.Controls;
using Avalonia.Interactivity;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.Earthquake.Models;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileEarthquakeView : UserControl
{
	public static MobileEarthquakeView? Current { get; private set; }

	private Button? _historySectionButton;
	private Button? _intensitySectionButton;
	private Border? _historyFilterHost;
	private Grid? _historyPanel;
	private Grid? _intensityPanel;

	public MobileEarthquakeView()
	{
		InitializeComponent();
		AttachedToVisualTree += (_, _) => Current = this;
		DetachedFromVisualTree += (_, _) =>
		{
			if (ReferenceEquals(Current, this))
				Current = null;
		};
		_historySectionButton = this.FindControl<Button>("HistorySectionButton");
		_intensitySectionButton = this.FindControl<Button>("IntensitySectionButton");
		_historyFilterHost = this.FindControl<Border>("HistoryFilterHost");
		_historyPanel = this.FindControl<Grid>("HistoryPanel");
		_intensityPanel = this.FindControl<Grid>("IntensityPanel");
	}

	private void ShowHistorySection_Click(object? sender, RoutedEventArgs e)
		=> ShowSection(showHistory: true);

	private void ShowIntensitySection_Click(object? sender, RoutedEventArgs e)
		=> ShowSection(showHistory: false);

	private void ShowSection(bool showHistory)
	{
		if (_historyPanel is not null)
			_historyPanel.IsVisible = showHistory;
		if (_intensityPanel is not null)
			_intensityPanel.IsVisible = !showHistory;
		if (_historyFilterHost is not null)
			_historyFilterHost.IsVisible = false;
		_historySectionButton?.Classes.Set("active", showHistory);
		_intensitySectionButton?.Classes.Set("active", !showHistory);
	}

	public bool HandleBackNavigation()
	{
		if (_historyFilterHost?.IsVisible == true)
		{
			CloseHistoryFilters_Click(null, new RoutedEventArgs());
			return true;
		}
		if (_intensityPanel?.IsVisible == true)
		{
			ShowSection(showHistory: true);
			return true;
		}
		return false;
	}

	private void CloseHistoryFilters_Click(object? sender, RoutedEventArgs e)
	{
		if (_historyFilterHost is not null)
			_historyFilterHost.IsVisible = false;
	}

	private void OpenHistoryFilters_Click(object? sender, RoutedEventArgs e)
	{
		if (_historyFilterHost is not null)
			_historyFilterHost.IsVisible = true;
	}

	private void OpenHistoricalSearch_Click(object? sender, RoutedEventArgs e)
	{
		if (_historyFilterHost is not null)
			_historyFilterHost.IsVisible = true;
		if (DataContext is EarthquakeSeries series)
			series.IsHistoricalDatabase = true;
	}

	private void HistorySearch_Click(object? sender, RoutedEventArgs e)
	{
		if (_historyFilterHost is not null)
			_historyFilterHost.IsVisible = false;
	}

	private void OpenEarthquakeDetails_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Button { DataContext: EarthquakeEvent earthquake } &&
			DataContext is EarthquakeSeries series)
		{
			series.CurrentEvent = earthquake;
			ShowSection(showHistory: false);
		}
	}

	private async void Restart_Click(object? sender, RoutedEventArgs e)
	{
		if (DataContext is EarthquakeSeries series)
			await series.Restart();
	}
}
