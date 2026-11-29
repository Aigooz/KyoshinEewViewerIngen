using Avalonia.Threading;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Views;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.Services;

public sealed class MobileSubWindowsService : ISubWindowsService
{
	private SeriesBase? _transientSeries;
	private Action? _transientClosed;

	public SettingWindow? SettingWindow => null;
	public SetupWizardWindow? SetupWizardWindow => null;
	public DebugWindow? DebugWindow => null;
	public bool IsShuttingDown { get; set; }

	public event Action<SeriesBase>? SeriesWindowOpened;
	public event Action<SeriesBase>? SeriesWindowClosed;
	public event Action<SeriesBase>? TransientSeriesWindowOpened;
	public event Action<SeriesBase>? TransientSeriesWindowClosed;
	public event Action? SettingsRequested;
	public event Action? DebugRequested;
	public event Action? WindowThemeEditRequested;
	public event Action? IntensityThemeEditRequested;

	public Task ShowDialogSetupWizardWindow(Action<SetupWizardWindow> opened)
		=> Task.CompletedTask;

	public void ShowSettingWindow()
		=> Dispatcher.UIThread.Post(() => SettingsRequested?.Invoke());

	public Task ShowDialogWindowThemeEditWindow(ThemeSelector.WindowTheme? theme)
	{
		Dispatcher.UIThread.Post(() => WindowThemeEditRequested?.Invoke());
		return Task.CompletedTask;
	}

	public Task ShowDialogIntensityThemeEditWindow(ThemeSelector.IntensityTheme? theme)
	{
		Dispatcher.UIThread.Post(() => IntensityThemeEditRequested?.Invoke());
		return Task.CompletedTask;
	}

	public void ShowDebugWindow()
		=> Dispatcher.UIThread.Post(() => DebugRequested?.Invoke());

	public void ShowEarthquakeSimulationWindow()
	{
	}

	public void ShowSeriesWindow(SeriesBase series)
	{
		// The selected series is rendered in the in-app detail sheet on Android.
	}

	public void ShowTransientSeriesWindow(SeriesBase series, Action closed)
	{
		Dispatcher.UIThread.Post(() =>
		{
			if (ReferenceEquals(_transientSeries, series))
				return;

			CloseTransientSeriesWindow();
			_transientSeries = series;
			_transientClosed = closed;
			TransientSeriesWindowOpened?.Invoke(series);
		});
	}

	public void CloseSeriesWindow(SeriesBase series)
	{
		if (ReferenceEquals(_transientSeries, series))
		{
			CloseTransientSeriesWindow();
			return;
		}
		SeriesWindowClosed?.Invoke(series);
	}

	public bool IsSeriesSeparated(SeriesBase series)
		=> false;

	public void CloseAllSeriesWindows()
	{
		CloseTransientSeriesWindow();
	}

	private void CloseTransientSeriesWindow()
	{
		var series = _transientSeries;
		var closed = _transientClosed;
		if (series == null)
			return;

		_transientSeries = null;
		_transientClosed = null;
		try
		{
			closed?.Invoke();
		}
		finally
		{
			TransientSeriesWindowClosed?.Invoke(series);
		}
	}
}
