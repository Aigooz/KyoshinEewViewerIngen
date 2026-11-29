using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Series.KyoshinMonitor.Events;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.SettingPages;
using KyoshinEewViewer.Series.KyoshinMonitor.Templates;
using KyoshinEewViewer.Series.KyoshinMonitor.Workflow;
using KyoshinEewViewer.Services;
using R3;
using WorkflowsNamespace = KyoshinEewViewer.Services.Workflows;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using KyoshinMonitorLib;
using KyoshinEewViewer.Services.ExternalPublishers.Axis;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Localization;
using Avalonia.Threading;
using System.Collections.Generic;
using Location = KyoshinMonitorLib.Location;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public partial class KyoshinMonitorSeries : SeriesBase, IKyoshinMonitorDisplay
{
	public static SeriesMeta MetaData { get; } = new(typeof(KyoshinMonitorSeries), "kyoshin-monitor", "強震モニタ", new FAFontIconSource { Glyph = "\xe3b1", FontFamily = new(Utils.IconFontName) }, true, "強震モニタ･緊急地震速報を表示します。");

	public override Size MinViewSize { get; } = new(500, 600);

	public SoundCategory SoundCategory { get; } = new("KyoshinMonitor", "強震モニタ");
	private Sound WeakShakeDetectedSound { get; set; }
	private Sound MediumShakeDetectedSound { get; set; }
	private Sound StrongShakeDetectedSound { get; set; }
	private Sound StrongerShakeDetectedSound { get; set; }
	private readonly Services.ObservationAlertService _observationAlerts;

	private WorkflowService WorkflowService { get; }
	private KyoshinEewViewerConfiguration Config { get; }
	private readonly Lock _socketPoolStateLock = new();

	private ShakeDetectionAreaLayer ShakeDetectionAreaLayer { get; set; }
	private KyoshinMonitorLayer KyoshinMonitorLayer { get; set; }

	private KyoshinMonitorView? _control;
	public override Control DisplayControl => _control ?? throw new InvalidOperationException("初期化前にコントロールが呼ばれています");

	private Eew? _debugEew;
	private readonly System.Collections.Generic.List<RealtimeObservationPoint> _debugObservationPoints = [];
	private readonly object _debugObservationPointsLock = new();
	private int _debugObservationPointSerial;
	public int DebugObservationPointCount
	{
		get { lock (_debugObservationPointsLock) return _debugObservationPoints.Count; }
	}
	public Eew[] DisplayEews => _debugEew is { } debugEew ? [debugEew] : CurrentInformationHost.Eews;
	public bool IsDebugEewActive => _debugEew != null;

	private KyoshinMonitorReplaySettingPage ReplaySettingPage { get; }
	public override ISettingPage[] SettingPages => [
		new BasicSettingPage<KyoshinMonitorPage>("\xf108", Localization.LocalizedExtension.GetValue("SettingPage_KyoshinMonitor"), [
			ReplaySettingPage,
			new BasicSettingPage<KyoshinMonitorMapPage>(null, Localization.LocalizedExtension.GetValue("SettingPage_MapIcons"), []),
			new BasicSettingPage<KyoshinMonitorEewPage>(null, Localization.LocalizedExtension.GetValue("SettingPage_Eew"), []),
			new BasicSettingPage<ObservationPointsDataPage>(null, Localization.LocalizedExtension.GetValue("SettingPage_ObservationPoints"), []),
		]),
	];

	public Services.Eew.EewPointForecastController PointForecastController { get; }

	private RealtimeEarthquakeInformationHost RealtimeInformationHost { get; }
	private TimeshiftEarthquakeInformationHost TimeshiftInformationHost { get; }
	public ReplayFileEarthquakeInformationHost ReplayFileInformationHost { get; }

	private IDisposable? MapNavigationSubscription { get; set; }
	private IDisposable? MapDisplayParameterSubscription { get; set; }
	public HistoricalReplaySeries? HistoricalReplay { get; private set; }
	private readonly ISubWindowsService? _subWindowService;
	private readonly Func<KyoshinEewViewerConfiguration, ReplayFileEarthquakeInformationHost> _createHistoricalReplayHost;
	private readonly Services.RealtimeEewArchiveRecorder _realtimeEewArchiveRecorder;
	private readonly ILogger _logger;
	public string ReplayExitTooltip => LocalizedExtension.Get("ReturnToRealtime");
	public string ReplayExitIcon => "\xf021";

	private EarthquakeInformationHost? _currentInformationHost;
	public EarthquakeInformationHost CurrentInformationHost
	{
		get => _currentInformationHost ?? throw new InvalidOperationException("初期化前に CurrentInformationHost が呼ばれています");
		set {
			if (_currentInformationHost == value)
				return;

			if (_currentInformationHost != null)
			{
				_currentInformationHost.EewUpdated -= EewUpdated;
				_currentInformationHost.RealtimeDataUpdated -= RealtimeDataUpdated;
				_currentInformationHost.KyoshinEventUpdated -= KyoshinEventUpdated;
			}
			SetProperty(ref _currentInformationHost, value);
			_observationAlerts?.Reset();

			value.EewUpdated += EewUpdated;
			value.RealtimeDataUpdated += RealtimeDataUpdated;
			value.KyoshinEventUpdated += KyoshinEventUpdated;
			if (KyoshinMonitorLayer != null)
			{
				EewUpdated(DateTime.MinValue, value.Eews);
				KyoshinMonitorLayer.ObservationPoints = value.ObservationPoints;
				KyoshinMonitorLayer.KyoshinEvents = value.KyoshinEvents;
				ShakeDetectionAreaLayer.KyoshinEvents = value.KyoshinEvents;
			}

			MapNavigationSubscription?.Dispose();
			MapNavigationSubscription = value.ObservePropertyChanged(x => x.MapNavigationRequest).Subscribe(x =>
			{
				MapNavigationRequest = x;
				UpdatePadding();
			});

			MapDisplayParameterSubscription?.Dispose();
			MapDisplayParameterSubscription = value.ObservePropertyChanged(x => x.MapDisplayParameter).Subscribe(x => MapDisplayParameter = x with { OverlayLayers = [ShakeDetectionAreaLayer!, KyoshinMonitorLayer!], Padding = MapDisplayParameter.Padding });

			NowReplaying = value.IsReplay;
			OnPropertyChanged(nameof(IsReplayFileActive));
			if (KyoshinMonitorLayer != null)
				RefreshDisplayMode();
		}
	}

	public bool IsReplayFileActive =>
		_currentInformationHost == ReplayFileInformationHost;

	public bool IsPgaMode => Config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.Pga;
	public bool IsRealtimeIntensityMode => Config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.RealtimeIntensity;
	public bool IsMeasuredAndForecastMode => Config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.MeasuredAndForecast;
	public bool IsForecastMode => Config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.Forecast;
	public bool IsForecastDisplay => KyoshinMonitorDisplay.ShowsForecast(Config.KyoshinMonitor.DisplayMode);
	public string IntensityLegendTitle => LocalizedExtension.Get("MonitorColorSampleTitle");
	public string DisplayModeName => LocalizedExtension.Get(Config.KyoshinMonitor.DisplayMode switch
	{
		KyoshinMonitorDisplayMode.Pga => "MonitorModePga",
		KyoshinMonitorDisplayMode.MeasuredAndForecast => "MonitorModeMeasuredAndForecast",
		KyoshinMonitorDisplayMode.Forecast => "MonitorModeForecast",
		_ => "MonitorModeRealtimeIntensity",
	});
	public string DisplayDataStatus => IsReplayFileActive && ReplayFileInformationHost.IsStationWaveformReplay && !IsPgaMode && !IsForecastMode
		? LocalizedExtension.Get("HistoricalStationWaveformNoIntensity") : IsPgaMode
		? (_currentInformationHost?.ObservationPoints.Any(p => p.LatestPga != null) == true ? "" : LocalizedExtension.Get("MonitorNoPgaData"))
		: KyoshinMonitorDisplay.ShowsForecast(Config.KyoshinMonitor.DisplayMode)
			? LocalizedExtension.Get(_currentInformationHost?.HasForecastData != true ? "MonitorNoForecastData" :
				_currentInformationHost.IsImageForecast ? "MonitorForecastImageSource" : "MonitorForecastTelegramSource") : "";
	public void SelectPgaMode() => Config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.Pga;
	public void SelectRealtimeIntensityMode() => Config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.RealtimeIntensity;
	public void SelectMeasuredAndForecastMode() => Config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.MeasuredAndForecast;
	public void SelectForecastMode() => Config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.Forecast;

	private void RefreshDisplayMode()
	{
		_currentInformationHost?.RefreshForecastDisplay();
		KyoshinMonitorLayer?.RefreshPointForecast();
		foreach (var name in new[] { nameof(IsPgaMode), nameof(IsRealtimeIntensityMode), nameof(IsMeasuredAndForecastMode), nameof(IsForecastMode), nameof(IsForecastDisplay), nameof(DisplayModeName), nameof(DisplayDataStatus), nameof(IntensityLegendTitle) })
			OnPropertyChanged(name);
	}

	[ObservableProperty]
	public partial bool NowReplaying { get; set; }

	public void StartTimeshift()
	{
		try
		{
			if (!Config.KyoshinMonitor.KeepReceiveDuringReplay && !OperatingSystem.IsAndroid())
				RealtimeInformationHost.Stop();
			TimeshiftInformationHost.Start(ReplaySettingPage.TimeshiftSeconds);
			CurrentInformationHost = TimeshiftInformationHost;
		}
		finally { UpdateSocketPoolState(); }
	}

	[RelayCommand]
	public async Task StartReplayFileAsync()
	{
		try
		{
			if (!Config.KyoshinMonitor.KeepReceiveDuringReplay && !OperatingSystem.IsAndroid())
				RealtimeInformationHost.Stop();
			await ReplayFileInformationHost.StartAsync();
			CurrentInformationHost = ReplayFileInformationHost;
		}
		finally { UpdateSocketPoolState(); }
	}

	public async Task StartHistoricalReplayAsync(HistoricalReplayHypocenter hypocenter, HistoricalReplayMode mode = HistoricalReplayMode.Standard)
	{
		if (_subWindowService == null)
		{
			_logger.LogWarning("Independent historical replay requires window support.");
			return;
		}
		var replay = HistoricalReplay;
		if (replay == null)
		{
			var replayConfig = HistoricalReplaySeries.CreateReplayConfiguration(Config);
			replay = new HistoricalReplaySeries(replayConfig, _createHistoricalReplayHost(replayConfig),
				() => { if (HistoricalReplay is { } current) _subWindowService.CloseSeriesWindow(current); }, _observationAlerts.CreateReplayAlerts());
			replay.Initialize();
			HistoricalReplay = replay;
		}
		var session = replay;
		_subWindowService.ShowTransientSeriesWindow(session, () =>
		{
			if (ReferenceEquals(HistoricalReplay, session))
				HistoricalReplay = null;
			_ = CloseHistoricalReplayAsync(session);
		});
		await session.StartAsync(hypocenter, mode);
	}

	private async Task CloseHistoricalReplayAsync(HistoricalReplaySeries session)
	{
		try { await session.ReplayFileInformationHost.DisposeAsync(); }
		catch (Exception ex) { _logger.LogError(ex, "Could not stop historical replay."); }
		finally { session.Dispose(); }
	}

	public void ReturnToRealtime()
		=> _ = ReturnToRealtimeAsync();

	[RelayCommand]
	public async Task ReturnToRealtimeAsync()
	{
		if (CurrentInformationHost == RealtimeInformationHost)
			return;
		try
		{
			TimeshiftInformationHost.Stop();
			await ReplayFileInformationHost.StopAsync();
			RealtimeInformationHost.Start();
			CurrentInformationHost = RealtimeInformationHost;
		}
		finally { UpdateSocketPoolState(); }
	}

	// 稼働判断はホストを所有するここに集約し、切り替え途中の一時的な停止をプールに伝えない。
	private void UpdateSocketPoolState()
	{
		// 設定変更と自動復帰が重なっても、古い判定が後から反映されないようにする。
		lock (_socketPoolStateLock)
			Services.KyoshinMonitorWatchService.SetSocketPoolEnabled(
				Config.KyoshinMonitor.ReceiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Kmoni
				&& (RealtimeInformationHost.IsRunning || TimeshiftInformationHost.IsRunning));
	}

	public DateTime CurrentDisplayTime => _currentInformationHost?.CurrentTime ?? DateTime.Now;

	private Avalonia.Rect _widgetRect;
	public Avalonia.Rect WidgetRect
	{
		get => _widgetRect;
		set {
			SetProperty(ref _widgetRect, value);
			UpdatePadding();
		}
	}

	private Avalonia.Rect _viewRect;
	public Avalonia.Rect ViewRect
	{
		get => _viewRect;
		set {
			SetProperty(ref _viewRect, value);
			UpdatePadding();
		}
	}

	public KyoshinMonitorSeries(
		ILogger<KyoshinMonitorSeries> logger,
		KyoshinEewViewerConfiguration config,
		NotificationService notificationService,
		SoundPlayerService soundPlayer,
		WorkflowService workflowService,
		TimerService timerService,
		TelegramProvideService telegramProvideService,
		AxisInformationProvider axis,
		Services.ObservationPointsUpdateService observationPointsUpdateService,
		ISubWindowsService? subWindowService = null) : base(MetaData)
	{
		Config = config;
		WorkflowService = workflowService;
		_logger = logger;
		_subWindowService = subWindowService;
		_observationAlerts = new(soundPlayer);
		_createHistoricalReplayHost = replayConfig => new(AppLog.Create<ReplayFileEarthquakeInformationHost>(), this,
				replayConfig, notificationService, soundPlayer, workflowService, timerService, observationPointsUpdateService, isolatedReplay: true);

		WeakShakeDetectedSound = soundPlayer.RegisterSound(SoundCategory, "WeakShakeDetected", "揺れ検出(震度1未満)", "鳴動させるためには揺れ検出の設定を有効にしている必要があります。\n{mode}: 再生モード [replay, realtime]", new() { { "mode", "realtime" }, });
		MediumShakeDetectedSound = soundPlayer.RegisterSound(SoundCategory, "MediumShakeDetected", "揺れ検出(震度1以上3未満)", "震度上昇時にも鳴動します。\n鳴動させるためには揺れ検出の設定を有効にしている必要があります。\n{mode}: 再生モード [replay, realtime]", new() { { "mode", "realtime" }, });
		StrongShakeDetectedSound = soundPlayer.RegisterSound(SoundCategory, "StrongShakeDetected", "揺れ検出(震度3以上5弱未満)", "震度上昇時にも鳴動します。\n鳴動させるためには揺れ検出の設定を有効にしている必要があります。\n{mode}: 再生モード [replay, realtime]", new() { { "mode", "replay" }, });
		StrongerShakeDetectedSound = soundPlayer.RegisterSound(SoundCategory, "StrongerShakeDetected", "揺れ検出(震度5弱以上)", "震度上昇時にも鳴動します。\n鳴動させるためには揺れ検出の設定を有効にしている必要があります。\n{mode}: 再生モード [replay, realtime]", new() { { "mode", "replay" }, });

		ReplaySettingPage = new KyoshinMonitorReplaySettingPage(Config, this, timerService, subWindowService);

		var eewController = new Services.Eew.EewController(AppLog.Create<Services.Eew.EewController>(), this, config, soundPlayer, workflowService);
		_realtimeEewArchiveRecorder = new(AppLog.Create<Services.RealtimeEewArchiveRecorder>());
		_realtimeEewArchiveRecorder.Attach(eewController);
		PointForecastController = new(AppLog.Create<Services.Eew.EewPointForecastController>(), config, eewController, timerService);
		CurrentInformationHost = RealtimeInformationHost = new(AppLog.Create<RealtimeEarthquakeInformationHost>(), config, eewController, timerService, telegramProvideService, axis, observationPointsUpdateService);
		RegisterSystemWorkflows();
		RealtimeInformationHost.KyoshinEventUpdated += e =>
		{
			if (Config.KyoshinMonitor.ReturnToRealtimeAtShakeDetected && e.isLevelUp)
				_ = ReturnToRealtimeAsync();
		};
		RealtimeInformationHost.EewUpdated += (t, e) =>
		{
			if (Config.KyoshinMonitor.ReturnToRealtimeAtEewReceived && e.Length > 0)
				_ = ReturnToRealtimeAsync();
		};
		TimeshiftInformationHost = new(AppLog.Create<TimeshiftEarthquakeInformationHost>(), this, config, timerService, notificationService, soundPlayer, workflowService, observationPointsUpdateService);
		ReplayFileInformationHost = new(AppLog.Create<ReplayFileEarthquakeInformationHost>(), this, config, notificationService, soundPlayer, workflowService, timerService, observationPointsUpdateService);
		ReplayFileInformationHost.PropertyChanged += (_, e) =>
		{
			OnPropertyChanged(nameof(IsReplayFileActive));
			if (e.PropertyName is nameof(ReplayFileEarthquakeInformationHost.CurrentDisplayTime)
				or nameof(ReplayFileEarthquakeInformationHost.CurrentHistoricalHypocenter)
				or nameof(ReplayFileEarthquakeInformationHost.IsHistoricalPropagationReplay)
				or nameof(ReplayFileEarthquakeInformationHost.IsRunning))
				KyoshinMonitorLayer?.RefreshHistoricalReplay();
		};

		ShakeDetectionAreaLayer = new(config, this);
		KyoshinMonitorLayer = new(config, this);
		// 地点予測の残り秒数の更新を地図へ反映する
		PointForecastController.DisplayValuesUpdated += () => KyoshinMonitorLayer.RefreshPointForecast();
		TimeshiftInformationHost.PointForecastController.DisplayValuesUpdated += () => KyoshinMonitorLayer.RefreshPointForecast();
		ReplayFileInformationHost.PointForecastController.DisplayValuesUpdated += () => KyoshinMonitorLayer.RefreshPointForecast();
		MapDisplayParameter = new() { OverlayLayers = [ShakeDetectionAreaLayer, KyoshinMonitorLayer] };

		config.Eew.ObservePropertyChanged(x => x.ShowDetails).Subscribe(x => ShowEewAccuracy = x);
		config.KyoshinMonitor.ObservePropertyChanged(x => x.ShowColorSample).Subscribe(x => ShowColorSample = x);
		config.ObservePropertyChanged(x => x.KyoshinMonitor, x => x.ReceiveMode).Subscribe(_ => UpdateSocketPoolState());
		if (config.Eew.FillForecastIntensity && config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.RealtimeIntensity)
			config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.MeasuredAndForecast;
		config.KyoshinMonitor.ObservePropertyChanged(x => x.DisplayMode).Subscribe(mode =>
		{
			config.Eew.FillForecastIntensity = KyoshinMonitorDisplay.ShowsForecast(mode);
			RefreshDisplayMode();
		});
		config.Eew.ObservePropertyChanged(x => x.FillWarningArea).Subscribe(_ => RefreshDisplayMode());
		config.Eew.ObservePropertyChanged(x => x.FillForecastIntensity).Skip(1).Subscribe(enabled =>
		{
			if (enabled == KyoshinMonitorDisplay.ShowsForecast(config.KyoshinMonitor.DisplayMode))
				return;
			config.KyoshinMonitor.DisplayMode = enabled ? KyoshinMonitorDisplayMode.MeasuredAndForecast : KyoshinMonitorDisplayMode.RealtimeIntensity;
		});
		LocalizationCulture.LanguageChanged += (_, _) => { RefreshDisplayMode(); OnPropertyChanged(nameof(ReplayExitTooltip)); };
	}
	public override void Initialize()
	{
		StrongReferenceMessenger.Default.Register<MapLoaded>(this, (_, x) =>
		{
			RealtimeInformationHost.MapData = TimeshiftInformationHost.MapData = ReplayFileInformationHost.MapData = x.Data;
			RefreshDisplayMode();
		});
		try
		{
			RealtimeInformationHost.Start();
		}
		finally { UpdateSocketPoolState(); }
	}

	public override void Dispose()
	{
		try
		{
			_realtimeEewArchiveRecorder.DisposeAsync().AsTask().GetAwaiter().GetResult();
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to flush the realtime EEW archive while disposing.");
		}
		base.Dispose();
	}

	public override void RecreateDisplayControl()
		=> _control = new KyoshinMonitorView { DataContext = this };

	public void EewUpdated(DateTime updatedTime, Eew[] eews)
	{
		KyoshinMonitorLayer.CurrentEews = DisplayEews.OrderByDescending(eew => eew.Hypocenter?.OccurrenceTime).ToArray();
		OnPropertyChanged(nameof(DisplayEews));
		Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(DisplayDataStatus)));
	}

	public void DebugPublishEew(double latitude, double longitude, int depth, double magnitude, JmaIntensity intensity)
	{
		_debugEew = CreateDebugEew(latitude, longitude, depth, magnitude, intensity);
		DebugSetObservationHypocenter(latitude, longitude, depth);
		RefreshDebugEew(EewEventType.New);
	}

	public void DebugSetObservationHypocenter(double latitude, double longitude, int depth)
	{
		KyoshinMonitorLayer.DebugObservationDepth = depth;
		KyoshinMonitorLayer.DebugObservationHypocenter = new Location((float)latitude, (float)longitude);
	}

	public void DebugClearObservationHypocenter()
		=> KyoshinMonitorLayer.DebugObservationHypocenter = null;

	public void DebugUpgradeEewToWarning(double latitude, double longitude, int depth, double magnitude, JmaIntensity intensity)
	{
		if (_debugEew is not { IsCancelled: false })
		{
			_debugEew = CreateDebugEew(latitude, longitude, depth, magnitude, intensity);
			DebugSetObservationHypocenter(latitude, longitude, depth);
			RefreshDebugEew(EewEventType.New);
		}
		var eew = _debugEew;
		_debugEew = eew with
		{
			ReceiveTime = DateTime.Now,
			SerialNo = eew.SerialNo + 1,
			MaxIntensity = MaxIntensity(eew.MaxIntensity, intensity, JmaIntensity.Int5Lower),
			IntensityForecastMap = CreateDebugIntensityMap(MaxIntensity(eew.MaxIntensity, intensity, JmaIntensity.Int5Lower)),
			IsWarning = true,
			IsFinal = false,
		};
		RefreshDebugEew(EewEventType.UpdateNewSerial);
	}

	public void DebugDowngradeEewToForecast()
	{
		if (_debugEew is not { IsCancelled: false } eew)
			return;
		_debugEew = eew with { ReceiveTime = DateTime.Now, SerialNo = eew.SerialNo + 1, IsWarning = false, IsFinal = false };
		RefreshDebugEew(EewEventType.UpdateNewSerial);
	}

	public void DebugChangeEewIntensity(int direction, double latitude, double longitude, int depth, double magnitude, JmaIntensity selectedIntensity)
	{
		var eew = _debugEew;
		if (eew is not { IsCancelled: false })
		{
			DebugPublishEew(latitude, longitude, depth, magnitude, selectedIntensity);
			eew = _debugEew;
		}
		if (eew == null)
			return;

		var levels = DebugIntensityLevels;
		var index = Array.IndexOf(levels, eew.MaxIntensity);
		if (index < 0)
			index = Array.IndexOf(levels, selectedIntensity);
		var nextIndex = Math.Clamp(index + Math.Sign(direction), 0, levels.Length - 1);
		if (nextIndex == index)
			return;
		index = nextIndex;
		var intensity = levels[index];
		_debugEew = eew with
		{
			ReceiveTime = DateTime.Now,
			SerialNo = eew.SerialNo + 1,
			MaxIntensity = intensity,
			IntensityForecastMap = CreateDebugIntensityMap(intensity),
			IsFinal = false,
		};
		RefreshDebugEew(direction >= 0 ? EewEventType.IncreaseMaxIntensity : EewEventType.DecreaseMaxIntensity);
	}

	private static readonly JmaIntensity[] DebugIntensityLevels =
	[
		JmaIntensity.Int0, JmaIntensity.Int1, JmaIntensity.Int2, JmaIntensity.Int3, JmaIntensity.Int4,
		JmaIntensity.Int5Lower, JmaIntensity.Int5Upper, JmaIntensity.Int6Lower, JmaIntensity.Int6Upper, JmaIntensity.Int7,
	];

	public void DebugFinalizeEew()
	{
		if (_debugEew is not { IsCancelled: false } eew)
			return;
		_debugEew = eew with { ReceiveTime = DateTime.Now, SerialNo = eew.SerialNo + 1, IsFinal = true };
		RefreshDebugEew(EewEventType.Final);
	}

	public void DebugCancelEew()
	{
		if (_debugEew is not { IsCancelled: false } eew)
			return;
		_debugEew = eew with { ReceiveTime = DateTime.Now, SerialNo = eew.SerialNo + 1, IsCancelled = true, IsTrueCancelled = true };
		RefreshDebugEew(EewEventType.Cancel);
	}

	public void ClearDebugEew()
	{
		_debugEew = null;
		KyoshinMonitorLayer.CurrentEews = DisplayEews;
		DebugClearObservationHypocenter();
		OnPropertyChanged(nameof(DisplayEews));
		OnPropertyChanged(nameof(IsDebugEewActive));
	}

	public Task<bool> DebugAddObservationPointAsync(double latitude, double longitude, JmaIntensity intensity)
	{
		return Task.FromResult(AddDebugObservationPoint(latitude, longitude, intensity));
	}

	public Task<int> DebugPopulateObservationPointsAsync(double latitude, double longitude)
	{
		var samples = new (double LatitudeOffset, double LongitudeOffset, JmaIntensity Intensity)[]
		{
			(0.35, -0.45, JmaIntensity.Int2),
			(0.12, 0.18, JmaIntensity.Int3),
			(-0.28, 0.42, JmaIntensity.Int4),
			(-0.52, -0.16, JmaIntensity.Int5Lower),
			(0.56, 0.52, JmaIntensity.Int1),
		};
		var added = 0;
		foreach (var sample in samples)
			if (AddDebugObservationPoint(
				Math.Clamp(latitude + sample.LatitudeOffset, -90, 90),
				Math.Clamp(longitude + sample.LongitudeOffset, -180, 180),
				sample.Intensity))
				added++;
		return Task.FromResult(added);
	}

	private bool AddDebugObservationPoint(double latitude, double longitude, JmaIntensity intensity)
	{
		if (!double.IsFinite(latitude) || latitude is < -90 or > 90)
			throw new ArgumentOutOfRangeException(nameof(latitude));
		if (!double.IsFinite(longitude) || longitude is < -180 or > 180)
			throw new ArgumentOutOfRangeException(nameof(longitude));

		bool added;
		DebugObservationPointSnapshot[] snapshot;
		lock (_debugObservationPointsLock)
		{
			if (FindNearestDebugObservationPoint(_debugObservationPoints, latitude, longitude, 0.0001) is { } existing)
			{
				SetDebugObservationPointIntensity(existing, intensity);
				added = false;
			}
			else
			{
				if (_debugObservationPoints.Count >= 500)
					throw new InvalidOperationException(LocalizedExtension.Get("DebugStationLimitReached"));

				var point = new RealtimeObservationPoint(new ObservationPointV2
				{
					Code = $"DEBUG-{++_debugObservationPointSerial:00}",
					Type = ObservationPointType.K_NET,
					Name = $"{LocalizedExtension.Get("DebugObservationPointName")} {_debugObservationPointSerial:00}",
					Region = LocalizedExtension.Get("DebugObservationPointRegion"),
					SubRegion = LocalizedExtension.Get("DebugObservationPointRegion"),
					IsSuspended = false,
					Location = new Location((float)latitude, (float)longitude),
					Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
				});
				SetDebugObservationPointIntensity(point, intensity);
				_debugObservationPoints.Add(point);
				added = true;
			}
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}

		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		if (added)
			OnPropertyChanged(nameof(DebugObservationPointCount));
		return added;
	}

	public bool DebugUpdateObservationPoint(double latitude, double longitude, JmaIntensity intensity)
	{
		DebugObservationPointSnapshot[]? snapshot = null;
		lock (_debugObservationPointsLock)
		{
			if (FindNearestDebugObservationPoint(_debugObservationPoints, latitude, longitude, 0.0025) is not { } point)
				return false;
			SetDebugObservationPointIntensity(point, intensity);
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}
		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		return true;
	}

	public bool DebugUpdateObservationPoint(string code, JmaIntensity intensity)
	{
		DebugObservationPointSnapshot[] snapshot;
		lock (_debugObservationPointsLock)
		{
			if (FindDebugObservationPointByCode(_debugObservationPoints, code) is not { } point)
				return false;
			SetDebugObservationPointIntensity(point, intensity);
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}
		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		return true;
	}

	public bool DebugUpdateObservationPoint(string code, double latitude, double longitude, JmaIntensity intensity)
	{
		if (string.IsNullOrWhiteSpace(code))
			return false;
		if (!double.IsFinite(latitude) || latitude is < -90 or > 90)
			throw new ArgumentOutOfRangeException(nameof(latitude));
		if (!double.IsFinite(longitude) || longitude is < -180 or > 180)
			throw new ArgumentOutOfRangeException(nameof(longitude));

		DebugObservationPointSnapshot[] snapshot;
		lock (_debugObservationPointsLock)
		{
			var index = _debugObservationPoints.FindIndex(point => string.Equals(point.Code, code, StringComparison.Ordinal));
			if (index < 0)
				return false;

			var point = _debugObservationPoints[index];
			var updatedPoint = new RealtimeObservationPoint(new ObservationPointV2
			{
				Code = point.Code,
				Type = point.Type,
				Name = point.Name,
				Region = point.Region,
				SubRegion = point.SubRegion,
				IsSuspended = point.IsSuspended,
				Location = new Location((float)latitude, (float)longitude),
				Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
			})
			{
				ImageLocation = point.ImageLocation,
			};
			SetDebugObservationPointIntensity(updatedPoint, intensity);
			_debugObservationPoints[index] = updatedPoint;
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}

		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		return true;
	}

	public bool DebugRemoveObservationPoint(double latitude, double longitude)
	{
		DebugObservationPointSnapshot[] snapshot;
		lock (_debugObservationPointsLock)
		{
			if (FindNearestDebugObservationPoint(_debugObservationPoints, latitude, longitude, 0.0025) is not { } point)
				return false;
			_debugObservationPoints.Remove(point);
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}
		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		OnPropertyChanged(nameof(DebugObservationPointCount));
		return true;
	}

	public bool DebugRemoveObservationPoint(string code)
	{
		DebugObservationPointSnapshot[] snapshot;
		lock (_debugObservationPointsLock)
		{
			if (FindDebugObservationPointByCode(_debugObservationPoints, code) is not { } point)
				return false;
			_debugObservationPoints.Remove(point);
			snapshot = CreateDebugObservationPointSnapshot(_debugObservationPoints);
		}
		KyoshinMonitorLayer.DebugObservationPoints = snapshot;
		OnPropertyChanged(nameof(DebugObservationPointCount));
		return true;
	}

	public DebugObservationPointSnapshot[] GetDebugObservationPoints()
	{
		lock (_debugObservationPointsLock)
			return CreateDebugObservationPointSnapshot(_debugObservationPoints);
	}

	internal static RealtimeObservationPoint? FindDebugObservationPointByCode(IEnumerable<RealtimeObservationPoint> points, string? code)
		=> string.IsNullOrWhiteSpace(code) ? null : points.FirstOrDefault(point => string.Equals(point.Code, code, StringComparison.Ordinal));

	internal static DebugObservationPointSnapshot[] CreateDebugObservationPointSnapshot(IEnumerable<RealtimeObservationPoint> points)
		=> points.Select(point => new DebugObservationPointSnapshot(
			point.Code,
			point.Name,
			point.Location,
			(point.LatestIntensity ?? 0).ToJmaIntensity(),
			point.LatestColor ?? KyoshinMonitorDisplay.GetIntensityColor(point.LatestIntensity ?? 0))).ToArray();

	internal static RealtimeObservationPoint? FindNearestDebugObservationPoint(
		IEnumerable<RealtimeObservationPoint> points,
		double latitude,
		double longitude,
		double maximumDistanceSquared)
	{
		if (!double.IsFinite(latitude) || latitude is < -90 or > 90 ||
			!double.IsFinite(longitude) || longitude is < -180 or > 180 ||
			!double.IsFinite(maximumDistanceSquared) || maximumDistanceSquared < 0)
			return null;

		var longitudeScale = Math.Cos(latitude * Math.PI / 180);
		var nearestDistanceSquared = double.PositiveInfinity;
		RealtimeObservationPoint? nearest = null;
		foreach (var point in points)
		{
			var latitudeDelta = point.Location.Latitude - latitude;
			var longitudeDelta = (point.Location.Longitude - longitude + 540) % 360 - 180;
			var distanceSquared = latitudeDelta * latitudeDelta + Math.Pow(longitudeDelta * longitudeScale, 2);
			if (distanceSquared <= maximumDistanceSquared && distanceSquared < nearestDistanceSquared)
			{
				nearestDistanceSquared = distanceSquared;
				nearest = point;
			}
		}
		return nearest;
	}

	private static void SetDebugObservationPointIntensity(RealtimeObservationPoint point, JmaIntensity intensity)
	{
		var value = IntensityToValue(intensity);
		point.Update(KyoshinMonitorDisplay.GetIntensityColor(value), value);
		point.LatestPga = Math.Pow(10, (value - 2) / 2);
		point.LatestPgaColor = KyoshinMonitorDisplay.GetPgaColor(point.LatestPga.Value);
	}

	private static double IntensityToValue(JmaIntensity intensity) => intensity switch
	{
		JmaIntensity.Int0 => 0,
		JmaIntensity.Int1 => 1,
		JmaIntensity.Int2 => 2,
		JmaIntensity.Int3 => 3,
		JmaIntensity.Int4 => 4,
		JmaIntensity.Int5Lower => 5,
		JmaIntensity.Int5Upper => 5.5,
		JmaIntensity.Int6Lower => 6,
		JmaIntensity.Int6Upper => 6.5,
		JmaIntensity.Int7 => 7,
		_ => 3,
	};

	public int ClearDebugObservationPoints()
	{
		int removed;
		lock (_debugObservationPointsLock)
		{
			removed = _debugObservationPoints.Count;
			_debugObservationPoints.Clear();
		}
		KyoshinMonitorLayer.DebugObservationPoints = [];
		OnPropertyChanged(nameof(DebugObservationPointCount));
		return removed;
	}

	private static Eew CreateDebugEew(double latitude, double longitude, int depth, double magnitude, JmaIntensity intensity)
	{
		var now = DateTime.Now;
		return new Eew
		{
			Id = "debug-eew",
			Source = EewSource.Dmdata,
			DisplaySource = LocalizedExtension.Get("DebugPreviewSource"),
			ReceiveTime = now,
			SerialNo = 1,
			IsFinal = false,
			MaxIntensity = intensity,
			IntensityForecastMap = CreateDebugIntensityMap(intensity),
			WarningAreas = new EewWarningAreas
			{
				DisplaySource = LocalizedExtension.Get("DebugPreviewSource"),
				SerialNo = 1,
				Codes = [9030, 9040, 9050, 9070],
				Names = [LocalizedExtension.Get("DebugEewWarningRegions")],
			},
			Hypocenter = new EewHypocenter
			{
				OccurrenceTime = now.AddSeconds(-20),
				Place = LocalizedExtension.Get("DebugEewHypocenterName"),
				Location = new Location((float)latitude, (float)longitude),
				Magnitude = (float)magnitude,
				Depth = depth,
				IsTemporary = false,
			},
			IsWarning = false,
		};
	}

	private static System.Collections.Generic.Dictionary<int, JmaIntensity> CreateDebugIntensityMap(JmaIntensity intensity)
		=> new() { [9030] = intensity, [9040] = intensity, [9050] = intensity, [9070] = intensity };

	private static JmaIntensity MaxIntensity(JmaIntensity first, JmaIntensity second, JmaIntensity minimum)
		=> (JmaIntensity)Math.Max((int)minimum, Math.Max((int)first, (int)second));

	private void RefreshDebugEew(EewEventType eventType)
	{
		KyoshinMonitorLayer.CurrentEews = DisplayEews;
		OnPropertyChanged(nameof(DisplayEews));
		OnPropertyChanged(nameof(IsDebugEewActive));
		if (DebugAlertSoundEnabled)
			RealtimeInformationHost.PlayDebugAlert(eventType, _debugEew!);
	}

	[ObservableProperty]
	public partial bool DebugAlertSoundEnabled { get; set; }

	public void RealtimeDataUpdated((DateTime time, RealtimeObservationPoint[] data, KyoshinEvent[] events) e)
	{
		_observationAlerts.Update(e.time, e.data, NowReplaying);
		KyoshinMonitorLayer.ObservationPoints = e.data;
		KyoshinMonitorLayer.KyoshinEvents = e.events;
		ShakeDetectionAreaLayer.KyoshinEvents = e.events;
		Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(DisplayDataStatus)));
	}

	public void KyoshinEventUpdated((DateTime time, KyoshinEvent e, bool isLevelUp, bool isRegionExpanded, bool isSubRegionExpanded) e)
	{
		var regionDetails = ShakeDetectedRegionBuilder.Build([e.e], CurrentInformationHost.RegionSubRegionMap);
		WorkflowService.PublishEvent(new ShakeDetectedEvent(this, e.time, e.e, NowReplaying, e.isRegionExpanded, e.isSubRegionExpanded, regionDetails));

		// 音声再生は地域拡大時には行わない（初回検知・レベル上昇時のみ）
		if (e.isRegionExpanded || e.isSubRegionExpanded)
			return;

		switch (e.e.Level)
		{
			case KyoshinEventLevel.Weak:
				WeakShakeDetectedSound.Play(new() { { "mode", NowReplaying ? "replay" : "realtime" } });
				break;
			case KyoshinEventLevel.Medium:
				MediumShakeDetectedSound.Play(new() { { "mode", NowReplaying ? "replay" : "realtime" } });
				break;
			case KyoshinEventLevel.Strong:
				StrongShakeDetectedSound.Play(new() { { "mode", NowReplaying ? "replay" : "realtime" } });
				break;
			case KyoshinEventLevel.Stronger:
				StrongerShakeDetectedSound.Play(new() { { "mode", NowReplaying ? "replay" : "realtime" } });
				break;
		}
		StrongReferenceMessenger.Default.Send(new KyoshinShakeDetected(e.e, e.isLevelUp, NowReplaying));
	}

	private void UpdatePadding()
	{
		if (MapNavigationRequest == null)
		{
			if (MapDisplayParameter.Padding != default)
				MapDisplayParameter = MapDisplayParameter with { Padding = default };
			return;
		}
		var widthArea = (ViewRect.Width - WidgetRect.Width) * ViewRect.Height;
		var heightArea = (ViewRect.Height - WidgetRect.Height) * ViewRect.Width;

		var padding = widthArea > heightArea ?
			new Avalonia.Thickness(WidgetRect.Width, 0, 0, 0) :
			new Avalonia.Thickness(0, WidgetRect.Height, 0, 0);

		if (MapDisplayParameter.Padding != padding)
		{
			MapDisplayParameter = MapDisplayParameter with { Padding = padding };
			MapNavigationRequest = new(MapNavigationRequest.Bound, null);
		}
	}

	public bool IsDebug { get; }
#if DEBUG
		= true;
#endif

	[ObservableProperty]
	public partial bool ShowColorSample { get; set; }

	[ObservableProperty]
	public partial bool ShowEewAccuracy { get; set; } = false;


	private void RegisterSystemWorkflows()
	{
		// EEW受信通知のSystemWorkflow
		var eewReceivedWorkflow = new WorkflowsNamespace.Workflow
		{
			Name = "System: EEW受信通知",
			Trigger = new EewTrigger
			{
				New = true,
				Continue = true,
				UpdateWithMoreAccurate = false,
				Final = true,
				Cancel = true,
				NewWarning = false,
				ContinueWarning = false,
				CancelWarning = false,
				WarningLevelReached = false,
				IncreaseInIntensity = false,
				DecreaseInIntensity = false,
				Intensity = JmaIntensity.Unknown
			},
			Actions = new MultipleAction
			{
				ChildActions =
				{
					new ChildAction
					{
						Action = new SendNotificationAction
						{
							Title = KyoshinMonitorNotificationTemplates.EewNotificationTitle,
							TemplateText = KyoshinMonitorNotificationTemplates.EewNotificationMessage,
							// 震度5弱以上は重要 (おやすみ中も表示)
							Urgency = "{{ if IsAtLeastInt5Lower }}critical{{ else }}normal{{ end }}",
						}
					}
				}
			}
		};

		// 設定変更監視でEnabled状態を制御
		Config.ObservePropertyChanged(x => x.Notification, x => x.EewReceived)
			.Subscribe(enabled => eewReceivedWorkflow.Enabled = enabled);

		WorkflowService.SystemWorkflows.Add(eewReceivedWorkflow);

		// EEW受信時のタブ切り替えSystemWorkflow
		var eewSwitchWorkflow = new WorkflowsNamespace.Workflow
		{
			Name = "System: EEW受信時タブ切り替え",
			Trigger = new EewTrigger
			{
				New = true,
				Continue = true,
				UpdateWithMoreAccurate = false,
				Final = false,
				Cancel = false,
				NewWarning = false,
				ContinueWarning = false,
				CancelWarning = false,
				WarningLevelReached = false,
				IncreaseInIntensity = false,
				DecreaseInIntensity = false,
				Intensity = JmaIntensity.Unknown
			},
			Actions = new MultipleAction
			{
				ChildActions =
				{
					new ChildAction { Action = new SwitchTabAction() }
				}
			}
		};

		Config.ObservePropertyChanged(x => x.Eew, x => x.SwitchAtAnnounce)
			.Subscribe(enabled => eewSwitchWorkflow.Enabled = enabled);

		WorkflowService.SystemWorkflows.Add(eewSwitchWorkflow);

		// 揺れ検出時のタブ切り替えSystemWorkflow
		var shakeSwitchWorkflow = new WorkflowsNamespace.Workflow
		{
			Name = "System: 揺れ検出時タブ切り替え",
			Trigger = new ShakeDetectTrigger
			{
				Level = Config.KyoshinMonitor.EventNotificationLevel
			},
			Actions = new MultipleAction
			{
				ChildActions =
				{
					new ChildAction { Action = new SwitchTabAction() }
				}
			}
		};

		Config.ObservePropertyChanged(x => x.KyoshinMonitor, x => x.SwitchAtShakeDetect)
			.Subscribe(enabled => shakeSwitchWorkflow.Enabled = enabled);

		WorkflowService.SystemWorkflows.Add(shakeSwitchWorkflow);
	}
}
