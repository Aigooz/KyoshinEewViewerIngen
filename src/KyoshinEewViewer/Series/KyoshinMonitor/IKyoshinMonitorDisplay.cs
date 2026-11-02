using Avalonia;
using CommunityToolkit.Mvvm.Input;
using System;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public interface IKyoshinMonitorDisplay
{
	EarthquakeInformationHost CurrentInformationHost { get; }
	ReplayFileEarthquakeInformationHost ReplayFileInformationHost { get; }
	DateTime CurrentDisplayTime { get; }
	bool IsReplayFileActive { get; }
	bool ShowColorSample { get; }
	bool ShowEewAccuracy { get; }
	bool IsPgaMode { get; }
	bool IsRealtimeIntensityMode { get; }
	bool IsMeasuredAndForecastMode { get; }
	bool IsForecastMode { get; }
	bool IsForecastDisplay { get; }
	string DisplayModeName { get; }
	string IntensityLegendTitle { get; }
	string DisplayDataStatus { get; }
	Eew[] DisplayEews { get; }
	Rect ViewRect { get; set; }
	Rect WidgetRect { get; set; }
	void SelectPgaMode();
	void SelectRealtimeIntensityMode();
	void SelectMeasuredAndForecastMode();
	void SelectForecastMode();
	IAsyncRelayCommand ReturnToRealtimeCommand { get; }
	string ReplayExitTooltip { get; }
	string ReplayExitIcon { get; }
}
