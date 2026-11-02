using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.Tsunami.MapLayers;
using KyoshinEewViewer.ViewModels;
using R3;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

// A replay owns its host, display settings and map layers; it never attaches to the live series.
public sealed class HistoricalReplaySeries : SeriesBase, IKyoshinMonitorDisplay
{
	private static SeriesMeta MetaData { get; } = new(typeof(HistoricalReplaySeries), "historical-replay", "地震リプレイ",
		new FAFontIconSource { Glyph = "\xf1da", FontFamily = new(Utils.IconFontName) }, false);
	private readonly KyoshinEewViewerConfiguration _config;
	private readonly KyoshinMonitorLayer _monitorLayer;
	private readonly ShakeDetectionAreaLayer _shakeLayer;
	private readonly TsunamiBorderLayer _tsunamiLayer;
	private readonly List<IDisposable> _subscriptions = [];
	private HistoricalReplayView? _control;
	private Rect _viewRect;
	private Rect _widgetRect;
	private bool _disposed;
	private bool _isReplayTransportCollapsed;
	private bool _isReplayReadingsCollapsed;
	private const int TsunamiAreasPerPage = 5;
	private readonly DispatcherTimer _tsunamiAreaPageTimer;
	private int _tsunamiAreaPageIndex;
	private int _tsunamiAreaPageCount;
	private readonly Services.ObservationAlertService? _observationAlerts;

	public override Size MinViewSize => new(850, 620);
	public override Control DisplayControl => _control ?? throw new InvalidOperationException();
	public override ISettingPage[] SettingPages => [];
	public ReplayFileEarthquakeInformationHost ReplayFileInformationHost { get; }
	public EarthquakeInformationHost CurrentInformationHost => ReplayFileInformationHost;
	public Models.Eew[] DisplayEews => CurrentInformationHost.Eews;
	public DateTime CurrentDisplayTime => ReplayFileInformationHost.CurrentTime;
	public bool IsReplayFileActive => true;
	public bool ShowColorSample => _config.KyoshinMonitor.ShowColorSample;
	public bool ShowEewAccuracy => _config.Eew.ShowDetails;
	public Models.Eew? CurrentEew => CurrentInformationHost.Eews.FirstOrDefault();
	public bool HasCurrentEew => CurrentEew != null;
	public string CurrentEewTitle => CurrentEew is not { } eew ? "" : string.Format(CultureInfo.CurrentCulture,
		LocalizedExtension.Get(eew.IsFinal ? "EewFinalTitleFormat" : "EewTitleFormat"), eew.SerialNo);
	public string CurrentEewTypeTitle => LocalizedExtension.Get(CurrentEew?.IsWarning == true
		? "HistoricalReplayEewWarningTitle" : "HistoricalReplayEewForecastTitle");
	public string CurrentEewSerialTitle => CurrentEew is not { } eew ? "" : string.Format(CultureInfo.CurrentCulture,
		LocalizedExtension.Get(eew.IsFinal ? "HistoricalReplayEewFinalSerialFormat" : "HistoricalReplayEewSerialFormat"), eew.SerialNo);
	public string CurrentEewPlaceText => CurrentEew?.Hypocenter?.Place is { } place && !string.IsNullOrWhiteSpace(place)
		? place : LocalizedExtension.Get("Unknown");
	public string CurrentEewOccurrenceText => CurrentEew?.Hypocenter?.OccurrenceTime is { } time
		? time.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.CurrentCulture) : LocalizedExtension.Get("Unknown");
	public string CurrentEewMagnitudeText => CurrentEew?.Hypocenter?.Magnitude is { } magnitude
		? $"M{magnitude:0.0}" : LocalizedExtension.Get("Unknown");
	public string CurrentEewDepthText => CurrentEew?.Hypocenter?.Depth switch
	{
		0 => LocalizedExtension.Get("EarthquakeVeryShallow"),
		> 0 and var depth => $"{depth} km",
		_ => LocalizedExtension.Get("Unknown"),
	};
	public bool IsPgaMode => _config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.Pga;
	public bool IsRealtimeIntensityMode => _config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.RealtimeIntensity;
	public bool IsMeasuredAndForecastMode => _config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.MeasuredAndForecast;
	public bool IsForecastMode => _config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.Forecast;
	public bool IsForecastDisplay => KyoshinMonitorDisplay.ShowsForecast(_config.KyoshinMonitor.DisplayMode);
	public string IntensityLegendTitle => LocalizedExtension.Get(ReplayFileInformationHost.IsStationWaveformReplay
		? "HistoricalReferenceIntensityShort" : "MonitorColorSampleTitle");
	public string ReplayIntensityModeName => LocalizedExtension.Get(ReplayFileInformationHost.IsStationWaveformReplay
		? "HistoricalReferenceIntensityMode" : "MonitorModeRealtimeIntensity");
	public string DisplayModeName => LocalizedExtension.Get(_config.KyoshinMonitor.DisplayMode switch
	{
		KyoshinMonitorDisplayMode.Pga => "MonitorModePga",
		KyoshinMonitorDisplayMode.MeasuredAndForecast => "MonitorModeMeasuredAndForecast",
		KyoshinMonitorDisplayMode.Forecast => "MonitorModeForecast",
		_ => ReplayFileInformationHost.IsStationWaveformReplay ? "HistoricalReferenceIntensityMode" : "MonitorModeRealtimeIntensity",
	});
	public string DisplayDataStatus => ReplayFileInformationHost.IsStationWaveformReplay && !IsPgaMode && !IsForecastMode
		? LocalizedExtension.Get("HistoricalStationWaveformReferenceNote") : IsPgaMode
		? (Array.Exists(CurrentInformationHost.ObservationPoints, p => p.LatestPga != null) ? "" : LocalizedExtension.Get("MonitorNoPgaData"))
		: IsForecastDisplay ? LocalizedExtension.Get(!CurrentInformationHost.HasForecastData ? "MonitorNoForecastData" :
			CurrentInformationHost.IsImageForecast ? "MonitorForecastImageSource" : "MonitorForecastTelegramSource") :
			Array.Exists(CurrentInformationHost.ObservationPoints, p => p.LatestIntensity != null) ? "" : LocalizedExtension.Get("HistoricalReplayNoIntensityNow");
	public string ReplayExitTooltip => LocalizedExtension.Get("CloseHistoricalReplay");
	public string ReplayTransportToggleTooltip => LocalizedExtension.Get(_isReplayTransportCollapsed
		? "HistoricalReplayExpandTransport" : "HistoricalReplayCollapseTransport");
	public string ReplayReadingsToggleTooltip => LocalizedExtension.Get(_isReplayReadingsCollapsed
		? "HistoricalReplayExpandReadings" : "HistoricalReplayCollapseReadings");
	public string ReplayTransportToggleIcon => _isReplayTransportCollapsed ? "\xf077" : "\xf078";
	public string ReplayReadingsToggleIcon => _isReplayReadingsCollapsed ? "\xf054" : "\xf053";
	public double ReplayReadingsPanelWidth => _isReplayReadingsCollapsed ? 40 : 336;
	public bool HasHistoricalTsunamiAreas => ReplayFileInformationHost.HistoricalTsunamiAreas.Length > 0;
	public HistoricalTsunamiAreaDisplay[] VisibleHistoricalTsunamiAreas => ReplayFileInformationHost.HistoricalTsunamiAreas
		.Skip(_tsunamiAreaPageIndex * TsunamiAreasPerPage).Take(TsunamiAreasPerPage).ToArray();
	public string HistoricalTsunamiPageIndicator => _tsunamiAreaPageCount > 1
		? $"{_tsunamiAreaPageIndex + 1}/{_tsunamiAreaPageCount}" : "";
	public string ReplayExitIcon => "\xf00d";
	public IAsyncRelayCommand ReturnToRealtimeCommand { get; }
	public IRelayCommand ToggleReplayTransportCommand { get; }
	public IRelayCommand ToggleReplayReadingsCommand { get; }
	public IRelayCommand FocusHypocenterCommand { get; }
	public bool IsReplayTransportCollapsed
	{
		get => _isReplayTransportCollapsed;
		set
		{
			if (SetProperty(ref _isReplayTransportCollapsed, value))
			{
				OnPropertyChanged(nameof(ReplayTransportToggleTooltip));
				OnPropertyChanged(nameof(ReplayTransportToggleIcon));
				UpdatePadding();
			}
		}
	}
	public bool IsReplayReadingsCollapsed
	{
		get => _isReplayReadingsCollapsed;
		set
		{
			if (SetProperty(ref _isReplayReadingsCollapsed, value))
			{
				OnPropertyChanged(nameof(ReplayReadingsToggleTooltip));
				OnPropertyChanged(nameof(ReplayReadingsToggleIcon));
				OnPropertyChanged(nameof(ReplayReadingsPanelWidth));
				UpdatePadding();
			}
		}
	}
	public Rect ViewRect { get => _viewRect; set { SetProperty(ref _viewRect, value); UpdatePadding(); } }
	public Rect WidgetRect { get => _widgetRect; set { SetProperty(ref _widgetRect, value); UpdatePadding(); } }

	internal static KyoshinEewViewerConfiguration CreateReplayConfiguration(KyoshinEewViewerConfiguration config)
	{
		var replayConfig = JsonSerializer.SerializeToElement(config).Deserialize<KyoshinEewViewerConfiguration>() ?? throw new InvalidOperationException();
		replayConfig.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.MeasuredAndForecast;
		replayConfig.Eew.FillForecastIntensity = true;
		return replayConfig;
	}

	public HistoricalReplaySeries(KyoshinEewViewerConfiguration config, ReplayFileEarthquakeInformationHost host, Action close)
		: this(config, host, close, null) { }

	internal HistoricalReplaySeries(KyoshinEewViewerConfiguration config, ReplayFileEarthquakeInformationHost host, Action close,
		Services.ObservationAlertService? observationAlerts) : base(MetaData)
	{
		_config = config;
		_observationAlerts = observationAlerts;
		ReplayFileInformationHost = host;
		_monitorLayer = new(config, this);
		_shakeLayer = new(config, this);
		_tsunamiLayer = new();
		_tsunamiAreaPageTimer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, TsunamiAreaPageTimerTick);
		MapDisplayParameter = new() { OverlayLayers = [_tsunamiLayer, _shakeLayer, _monitorLayer] };
		ReturnToRealtimeCommand = new AsyncRelayCommand(() => { close(); return Task.CompletedTask; });
		ToggleReplayTransportCommand = new RelayCommand(() => IsReplayTransportCollapsed = !IsReplayTransportCollapsed);
		ToggleReplayReadingsCommand = new RelayCommand(() => IsReplayReadingsCollapsed = !IsReplayReadingsCollapsed);
		FocusHypocenterCommand = new RelayCommand(() =>
		{
			if (host.CurrentHistoricalHypocenter?.Location is not { } location)
				return;
			MapNavigationRequest = new(new Rect(location.Latitude - 2, location.Longitude - 2, 4, 4));
			UpdatePadding();
			StrongReferenceMessenger.Default.Send(new SeriesWindowMapNavigationRequest(this, MapNavigationRequest));
		});
		host.EewUpdated += EewUpdated;
		host.RealtimeDataUpdated += RealtimeDataUpdated;
		host.PropertyChanged += HostPropertyChanged;
		_tsunamiLayer.Current = host.CurrentHistoricalTsunamiMapInfo;
		host.PointForecastController.DisplayValuesUpdated += _monitorLayer.RefreshPointForecast;
		// Replay navigation is explicit; live focus updates must not override manual panning or zooming.
		_subscriptions.Add(host.ObservePropertyChanged(h => h.MapDisplayParameter).Subscribe(parameter =>
			MapDisplayParameter = parameter with { OverlayLayers = [_tsunamiLayer, _shakeLayer, _monitorLayer], Padding = MapDisplayParameter.Padding }));
		_subscriptions.Add(config.KyoshinMonitor.ObservePropertyChanged(c => c.DisplayMode).Subscribe(_ => RefreshDisplayMode()));
		LocalizationCulture.LanguageChanged += LanguageChanged;
	}

	public override void Initialize()
	{
		ReplayFileInformationHost.MapData = MapData.CachedMap;
		_tsunamiLayer.Map = MapData.CachedMap;
		StrongReferenceMessenger.Default.Register<MapLoaded>(this, (_, message) =>
		{
			ReplayFileInformationHost.MapData = message.Data;
			_tsunamiLayer.Map = message.Data;
			RefreshDisplayMode();
		});
	}

	public override void RecreateDisplayControl() => _control = new() { DataContext = this };
	public void SelectPgaMode() => _config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.Pga;
	public void SelectRealtimeIntensityMode() => _config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.RealtimeIntensity;
	public void SelectMeasuredAndForecastMode() => _config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.MeasuredAndForecast;
	public void SelectForecastMode() => _config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.Forecast;

	public Task StartAsync(Models.HistoricalReplayHypocenter hypocenter, Models.HistoricalReplayMode mode)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		_observationAlerts?.Reset();
		if (hypocenter.Location is { } location)
		{
			MapNavigationRequest = new(new Rect(location.Latitude - 2, location.Longitude - 2, 4, 4));
			UpdatePadding();
			// Starting a replay is an explicit navigation, independent of live auto-follow settings.
			StrongReferenceMessenger.Default.Send(new SeriesWindowMapNavigationRequest(this, MapNavigationRequest));
		}
		return ReplayFileInformationHost.StartHistoricalReplayAsync(hypocenter, mode);
	}

	private void HostPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.CurrentDisplayTime)
			or nameof(ReplayFileEarthquakeInformationHost.CurrentHistoricalHypocenter)
			or nameof(ReplayFileEarthquakeInformationHost.IsHistoricalPropagationReplay)
			or nameof(ReplayFileEarthquakeInformationHost.IsRunning))
			_monitorLayer.RefreshHistoricalReplay();
		if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.CurrentHistoricalTsunamiMapInfo))
			_tsunamiLayer.Current = ReplayFileInformationHost.CurrentHistoricalTsunamiMapInfo;
		if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.CurrentHistoricalTsunamiUpdate))
			RefreshHistoricalTsunamiAreaPages(resetPage: true);
		else if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.HistoricalTsunamiAreas))
			RefreshHistoricalTsunamiAreaPages();
		if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.IsStationWaveformReplay))
			RefreshDisplayMode();
		if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.Eews))
			NotifyCurrentEewChanged();
	}

	private void EewUpdated(DateTime time, Models.Eew[] eews)
	{
		_monitorLayer.CurrentEews = eews;
		OnPropertyChanged(nameof(DisplayDataStatus));
		NotifyCurrentEewChanged();
	}

	private void RealtimeDataUpdated((DateTime time, RealtimeObservationPoint[] data, KyoshinEvent[] events) data)
	{
		_observationAlerts?.Update(data.time, data.data, isReplay: true);
		_monitorLayer.ObservationPoints = data.data;
		_monitorLayer.KyoshinEvents = _shakeLayer.KyoshinEvents = data.events;
		OnPropertyChanged(nameof(DisplayDataStatus));
	}

	private void LanguageChanged(object? sender, EventArgs e)
	{
		ReplayFileInformationHost.RefreshHistoricalTsunamiAreaLabels();
		OnPropertyChanged(nameof(VisibleHistoricalTsunamiAreas));
		RefreshDisplayMode();
		OnPropertyChanged(nameof(ReplayExitTooltip));
		NotifyCurrentEewChanged();
	}

	private void TsunamiAreaPageTimerTick(object? sender, EventArgs e)
	{
		if (_tsunamiAreaPageCount <= 1)
			return;
		_tsunamiAreaPageIndex = (_tsunamiAreaPageIndex + 1) % _tsunamiAreaPageCount;
		OnPropertyChanged(nameof(VisibleHistoricalTsunamiAreas));
		OnPropertyChanged(nameof(HistoricalTsunamiPageIndicator));
	}

	private void RefreshHistoricalTsunamiAreaPages(bool resetPage = false)
	{
		var pageCount = (ReplayFileInformationHost.HistoricalTsunamiAreas.Length + TsunamiAreasPerPage - 1) / TsunamiAreasPerPage;
		if (resetPage || pageCount != _tsunamiAreaPageCount)
		{
			_tsunamiAreaPageCount = pageCount;
			_tsunamiAreaPageIndex = 0;
		}
		if (_tsunamiAreaPageCount > 1)
			_tsunamiAreaPageTimer.Start();
		else
			_tsunamiAreaPageTimer.Stop();
		OnPropertyChanged(nameof(HasHistoricalTsunamiAreas));
		OnPropertyChanged(nameof(VisibleHistoricalTsunamiAreas));
		OnPropertyChanged(nameof(HistoricalTsunamiPageIndicator));
	}

	private void NotifyCurrentEewChanged()
	{
		OnPropertyChanged(nameof(CurrentEew));
		OnPropertyChanged(nameof(HasCurrentEew));
		OnPropertyChanged(nameof(CurrentEewTitle));
		OnPropertyChanged(nameof(CurrentEewTypeTitle));
		OnPropertyChanged(nameof(CurrentEewSerialTitle));
		OnPropertyChanged(nameof(CurrentEewPlaceText));
		OnPropertyChanged(nameof(CurrentEewOccurrenceText));
		OnPropertyChanged(nameof(CurrentEewMagnitudeText));
		OnPropertyChanged(nameof(CurrentEewDepthText));
	}

	private void RefreshDisplayMode()
	{
		_config.Eew.FillForecastIntensity = IsForecastDisplay;
		CurrentInformationHost.RefreshForecastDisplay();
		ReplayFileInformationHost.RefreshReplayReadings();
		_monitorLayer.RefreshPointForecast();
		foreach (var name in new[] { nameof(IsPgaMode), nameof(IsRealtimeIntensityMode), nameof(IsMeasuredAndForecastMode), nameof(IsForecastMode), nameof(IsForecastDisplay), nameof(DisplayModeName), nameof(DisplayDataStatus), nameof(IntensityLegendTitle), nameof(ReplayIntensityModeName) })
			OnPropertyChanged(name);
	}

	private void UpdatePadding()
	{
		const double readingsWidth = 336;
		const double headerHeight = 76;
		const double playbackHeight = 144;
		const double collapsedPlaybackHeight = 48;
		var padding = new Thickness(WidgetRect.Width > 0 ? WidgetRect.Right + 10 : 0, headerHeight,
			_isReplayReadingsCollapsed ? 40 : readingsWidth,
			_isReplayTransportCollapsed ? collapsedPlaybackHeight : playbackHeight);
		if (MapDisplayParameter.Padding == padding)
			return;
		MapDisplayParameter = MapDisplayParameter with { Padding = padding };
	}

	public override void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_tsunamiAreaPageTimer.Stop();
		LocalizationCulture.LanguageChanged -= LanguageChanged;
		StrongReferenceMessenger.Default.UnregisterAll(this);
		foreach (var subscription in _subscriptions)
			subscription.Dispose();
		ReplayFileInformationHost.EewUpdated -= EewUpdated;
		ReplayFileInformationHost.RealtimeDataUpdated -= RealtimeDataUpdated;
		ReplayFileInformationHost.PropertyChanged -= HostPropertyChanged;
		ReplayFileInformationHost.PointForecastController.DisplayValuesUpdated -= _monitorLayer.RefreshPointForecast;
		_shakeLayer.Dispose();
		_tsunamiLayer.Dispose();
		_control = null;
		base.Dispose();
	}
}
