using Avalonia.Controls;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Android.Controls;
using KyoshinEewViewer.Android.Services;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.Tsunami;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.ViewModels;
using Android.OS;
using KyoshinMonitorLib;
using R3;
using System;
using System.Collections.Specialized;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.ViewModels;

public partial class MobileMainViewModel : ViewModelBase
{
	public sealed partial class MobileSeriesItem : ObservableObject
	{
		public SeriesBase Series { get; }

		[ObservableProperty]
		public partial bool IsSelected { get; set; }

		public string Title => Series.Meta.LocalizedName;
		public string Icon => Series.Meta.Key switch
		{
			"kyoshin-monitor" => "\uf0e7",
			"earthquake" => "\uf1e0",
			"tsunami" => "\ue515",
			"radar" => "\uea23",
			"qzss" => "\uf7bf",
			_ => "\uf0c8",
		};
		public string? Description => Series.Meta.LocalizedDetail;

		public MobileSeriesItem(SeriesBase series)
		{
			Series = series;
			series.Meta.PropertyChanged += OnSeriesMetaPropertyChanged;
		}

		private void OnSeriesMetaPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(SeriesMeta.LocalizedName))
				OnPropertyChanged(nameof(Title));
			else if (e.PropertyName == nameof(SeriesMeta.LocalizedDetail))
				OnPropertyChanged(nameof(Description));
		}
	}

	private bool _isApplyingSelection;
	private bool _isRevealingSeries;
	private bool _seriesDetailRequested;
	private readonly SemaphoreSlim _androidStatusRefreshLock = new(1, 1);
	private bool _notificationPermissionGranted;
	private bool _areNotificationChannelsEnabled = true;
	private bool _normalNotificationChannelEnabled = true;
	private bool _criticalNotificationChannelEnabled = true;
	private bool _ignoringBatteryOptimizations;
	private bool _isDndAccessMissing = true;
	private MobileSettingsViewModel? _settings;
	private MobileSubWindowsService? _mobileSubWindowsService;
	private IDisposable? _eewSubscription;
	private bool _isFollowKyoshinMonitorEew = true;
	private Eew? _currentEew;

	public MainViewModel Main { get; }
	public KyoshinEewViewerConfiguration Config { get; }
	public MobileSettingsViewModel? Settings => _settings;
	public ObservableCollection<MobileSeriesItem> Series { get; } = [];
	public MobileSetupWizardViewModel SetupWizard { get; }
	public bool IsMonitoringRunning
		=> MonitoringForegroundService.BackgroundMonitoringEnabled &&
			MonitoringForegroundService.IsRunning;
	public bool IsMonitoringStarting
		=> MonitoringForegroundService.BackgroundMonitoringEnabled &&
			(MonitoringForegroundService.IsStarting ||
			(MonitoringForegroundService.IsServiceRunning && !MonitoringForegroundService.IsEngineRunning));
	public bool IsMonitoringStopped
		=> !MonitoringForegroundService.BackgroundMonitoringEnabled ||
			(!IsMonitoringRunning && !IsMonitoringStarting);
	public bool IsMonitoringStartFailed => MainActivity.BackgroundMonitoringStartFailed;
	public bool IsNotificationPermissionGranted
		=> _notificationPermissionGranted;
	public bool AreNotificationChannelsEnabled => _areNotificationChannelsEnabled;
	public bool IsNormalNotificationChannelEnabled => _normalNotificationChannelEnabled;
	public bool IsCriticalNotificationChannelEnabled => _criticalNotificationChannelEnabled;
	public bool IsIgnoringBatteryOptimizations => _ignoringBatteryOptimizations;
	public string BatteryOptimizationStatus => LocalizedExtension.Get(
		IsIgnoringBatteryOptimizations ? "MobileBatteryOptimized" : "MobileBatteryRestricted");
	public bool IsDndAccessMissing => _isDndAccessMissing;
	public bool IsRestartOnBootEnabled
	{
		get => MainActivity.RestartOnBootEnabled;
		set {
			if (MainActivity.RestartOnBootEnabled == value)
				return;
			MainActivity.SetRestartOnBoot(value);
			OnPropertyChanged();
		}
	}

	[ObservableProperty]
	public partial MobileSeriesItem? SelectedSeries { get; set; }
	partial void OnSelectedSeriesChanged(MobileSeriesItem? value)
	{
		OnPropertyChanged(nameof(IsEarthquakeSeries));
		OnPropertyChanged(nameof(IsTsunamiSeries));
		OnPropertyChanged(nameof(IsNativeSeriesDetail));
		OnPropertyChanged(nameof(IsEarthquakeDetailVisible));
		OnPropertyChanged(nameof(IsTsunamiDetailVisible));
		OnPropertyChanged(nameof(IsSeriesDetailWithBackVisible));
		OnPropertyChanged(nameof(IsSeriesDetailSheetVisible));
		OnPropertyChanged(nameof(IsMapOverlayVisible));
		OnPropertyChanged(nameof(IsMapWorkspaceVisible));
		OnPropertyChanged(nameof(IsVolumePanelVisible));
		OnPropertyChanged(nameof(IsSeriesDescriptionVisible));
	}

	public bool IsEarthquakeSeries => SelectedSeries?.Series is EarthquakeSeries;
	public bool IsTsunamiSeries => SelectedSeries?.Series is TsunamiSeries;
	/// <summary>Series whose phone UI is drawn by a native mobile control instead of the shared desktop control.</summary>
	public bool IsNativeSeriesDetail => IsEarthquakeSeries || IsTsunamiSeries;
	public bool IsEarthquakeDetailVisible => IsSeriesDetailOpen && IsEarthquakeSeries;
	public bool IsTsunamiDetailVisible => IsSeriesDetailOpen && IsTsunamiSeries;
	public bool IsSeriesDetailWithBackVisible => IsSeriesDetailOpen && IsNativeSeriesDetail;
	public bool IsSeriesDetailSheetVisible => IsSeriesDetailOpen && !IsNativeSeriesDetail;
	public bool IsMapOverlayVisible => !IsSeriesDetailOpen;
	public bool IsMapWorkspaceVisible => !IsEarthquakeDetailVisible && !IsTsunamiDetailVisible;
	public bool IsVolumePanelVisible => IsVolumePanelOpen && IsMapOverlayVisible;
	public bool IsSeriesDescriptionVisible => IsMapOverlayVisible &&
		!string.IsNullOrEmpty(SelectedSeries?.Description);

	[ObservableProperty]
	public partial bool IsSettingsOpen { get; set; }

	[ObservableProperty]
	public partial bool IsMapVisible { get; set; } = true;

	public bool IsFeaturesTabActive => IsDashboardVisible;
	public bool IsMapTabActive =>
		IsMapVisible &&
		!IsDashboardVisible &&
		!IsSettingsOpen &&
		!IsFeedbackOpen &&
		!IsVersionOpen &&
		!IsThemeEditorOpen &&
		!IsSetupWizardOpen &&
		!IsReplayOpen;
	public bool IsSettingsTabActive =>
		IsSettingsOpen ||
		IsFeedbackOpen ||
		IsVersionOpen ||
		IsThemeEditorOpen;

	[ObservableProperty]
	public partial bool IsVolumePanelOpen { get; set; }
	partial void OnIsVolumePanelOpenChanged(bool value)
		=> OnPropertyChanged(nameof(IsVolumePanelVisible));

	[ObservableProperty]
	public partial bool IsDashboardVisible { get; set; }

	[ObservableProperty]
	public partial bool IsSeriesDetailOpen { get; set; }
	partial void OnIsSeriesDetailOpenChanged(bool value)
	{
		OnPropertyChanged(nameof(IsEarthquakeDetailVisible));
		OnPropertyChanged(nameof(IsTsunamiDetailVisible));
		OnPropertyChanged(nameof(IsSeriesDetailWithBackVisible));
		OnPropertyChanged(nameof(IsSeriesDetailSheetVisible));
		OnPropertyChanged(nameof(IsMapOverlayVisible));
		OnPropertyChanged(nameof(IsMapWorkspaceVisible));
		OnPropertyChanged(nameof(IsVolumePanelVisible));
		OnPropertyChanged(nameof(IsSeriesDescriptionVisible));
	}

	[ObservableProperty]
	public partial string MobileTitle { get; set; } = "KEVi";
	partial void OnMobileTitleChanged(string value)
		=> OnPropertyChanged(nameof(AppBarTitle));

	// The features hub is a top-level destination, so the app bar should name the
	// destination instead of the previously selected series.
	public string AppBarTitle =>
		IsDashboardVisible ? LocalizedExtension.Get("MobileFeatures") : MobileTitle;

	[ObservableProperty]
	public partial bool IsSetupWizardOpen { get; set; }

	[ObservableProperty]
	public partial MobileMainViewModel? SettingsHostContent { get; set; }

	[ObservableProperty]
	public partial bool IsFeedbackOpen { get; set; }

	[ObservableProperty]
	public partial bool IsVersionOpen { get; set; }

	[ObservableProperty]
	public partial bool IsWindowThemeEditorOpen { get; set; }

	[ObservableProperty]
	public partial bool IsIntensityThemeEditorOpen { get; set; }
	public bool IsThemeEditorOpen => IsWindowThemeEditorOpen || IsIntensityThemeEditorOpen;

	public MobileFeedbackViewModel Feedback { get; }
	public MobileVersionViewModel Version { get; }
	public MobileThemeEditorViewModel ThemeEditor { get; }

	[ObservableProperty]
	public partial SeriesWindowViewModel? ReplayWindow { get; set; }

	public HistoricalReplaySeries? Replay => ReplayWindow?.Series as HistoricalReplaySeries;
	public bool IsReplayOpen => ReplayWindow != null;
	public bool IsMainMapInteractionDisabled => Config.Map.DisableManualMapControl;
	public bool IsMuteButtonVisible => Config.Audio.ShowMuteButtonInMainWindow;
	public bool HasCurrentEew => _currentEew != null;
	public bool IsEewSummaryVisible => HasCurrentEew;
	public string CurrentEewReportNumberText => _currentEew is not { } eew
		? string.Empty
		: string.Format(
			CultureInfo.CurrentCulture,
			LocalizedExtension.Get(eew.IsFinal
				? "HistoricalReplayEewFinalSerialFormat"
				: "HistoricalReplayEewSerialFormat"),
			eew.SerialNo);
	public string CurrentEewTitle => _currentEew is not { } eew
		? string.Empty
		: string.Format(
			CultureInfo.CurrentCulture,
			LocalizedExtension.Get(eew.IsFinal ? "EewFinalTitleFormat" : "EewTitleFormat"),
			eew.SerialNo);
	public string CurrentEewTypeTitle => _currentEew switch
	{
		{ IsCancelled: true } => LocalizedExtension.Get("EewTriggerCancel"),
		{ IsWarning: true } => LocalizedExtension.Get("HistoricalReplayEewWarningTitle"),
		null => string.Empty,
		_ => LocalizedExtension.Get("HistoricalReplayEewForecastTitle"),
	};
	public string CurrentEewPlaceText => _currentEew?.Hypocenter?.Place is { } place &&
		!string.IsNullOrWhiteSpace(place)
			? place
			: LocalizedExtension.Get("Unknown");
	public string CurrentEewMagnitudeText => _currentEew?.Hypocenter?.Magnitude is { } magnitude
		? string.Format(CultureInfo.CurrentCulture, "M{0:0.0}", magnitude)
		: LocalizedExtension.Get("Unknown");
	public string CurrentEewDepthText => _currentEew?.Hypocenter?.Depth switch
	{
		0 => LocalizedExtension.Get("EarthquakeVeryShallow"),
		> 0 and var depth => $"{depth} km",
		_ => LocalizedExtension.Get("Unknown"),
	};
	public string CurrentEewIntensityText
	{
		get {
			if (_currentEew is not { } eew || eew.MaxIntensity == JmaIntensity.Unknown)
				return LocalizedExtension.Get("EewIntensityUnknown");
			var intensity = JmaIntensityExtensions.ToShortString(eew.MaxIntensity).Replace('*', '-');
			return eew.IsIntensityOver ? $"{intensity} 以上" : intensity;
		}
	}
	public string CurrentEewOccurrenceText => _currentEew?.Hypocenter?.OccurrenceTime is { } occurrence
		? occurrence.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.CurrentCulture)
		: LocalizedExtension.Get("Unknown");
	public string CurrentEewSourceText => _currentEew?.DisplaySource ?? string.Empty;

	[ObservableProperty]
	public partial bool IsReplayDetailsOpen { get; set; }

	public bool IsMuted
	{
		get => Config.Audio.IsMuted;
		set {
			if (Config.Audio.IsMuted == value)
				return;
			Config.Audio.IsMuted = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(MuteIcon));
		}
	}
	public string MuteIcon => IsMuted ? "\uf6a9" : "\uf028";

	public double GlobalVolume
	{
		get => Config.Audio.GlobalVolume;
		set {
			if (Math.Abs(Config.Audio.GlobalVolume - value) < 0.001)
				return;
			Config.Audio.GlobalVolume = value;
			OnPropertyChanged();
		}
	}

	public MobileMainViewModel(
		MainViewModel main,
		KyoshinEewViewerConfiguration config,
		ISubWindowsService? subWindowsService = null)
	{
		Main = main;
		Config = config;
		Feedback = ServiceLocator.Current.RequireService<MobileFeedbackViewModel>();
		Version = ServiceLocator.Current.RequireService<MobileVersionViewModel>();
		ThemeEditor = ServiceLocator.Current.RequireService<MobileThemeEditorViewModel>();
		SetupWizard = new MobileSetupWizardViewModel(
			config,
			showThemeStep: KyoshinEewViewerApp.Selector?.WindowThemes?.Count > 0 ||
				KyoshinEewViewerApp.Selector?.IntensityThemes?.Count > 0);
		SetupWizard.CompletionRequested += CompleteSetupWizard;

		foreach (var series in main.SeriesController.EnabledSeries.Where(IsSupportedMobileSeries))
			Series.Add(new MobileSeriesItem(series));
		main.SeriesController.EnabledSeries.CollectionChanged += OnEnabledSeriesChanged;
		main.ObservePropertyChanged(x => x.SelectedSeries).Subscribe(OnMainSelectedSeriesChanged);

		var initial = Series.FirstOrDefault(s => s.Series == main.SelectedSeries) ?? Series.FirstOrDefault();
		if (initial != null)
			SelectSeries(initial, openDetail: false);

		if (main.SeriesController.EnabledSeries.OfType<KyoshinMonitorSeries>().FirstOrDefault() is { } kyoshinMonitor)
		{
			_currentEew = SelectCurrentEew(kyoshinMonitor.DisplayEews);
			_eewSubscription = kyoshinMonitor.ObservePropertyChanged(x => x.DisplayEews)
				.Subscribe(OnDisplayEewsChanged);
			NotifyCurrentEewChanged();
		}
		Dispatcher.UIThread.Post(Version.StartAutomaticUpdateCheck, DispatcherPriority.Background);

		Config.Audio.ObservePropertyChanged(x => x.IsMuted).Subscribe(isMuted =>
		{
			OnPropertyChanged(nameof(IsMuted));
			OnPropertyChanged(nameof(MuteIcon));
			if (isMuted)
				IsVolumePanelOpen = false;
		});
		Config.Audio.ObservePropertyChanged(x => x.GlobalVolume).Subscribe(_ => OnPropertyChanged(nameof(GlobalVolume)));
		Config.Map.ObservePropertyChanged(x => x.DisableManualMapControl)
			.Subscribe(_ => OnPropertyChanged(nameof(IsMainMapInteractionDisabled)));
		Config.Audio.ObservePropertyChanged(x => x.ShowMuteButtonInMainWindow).Subscribe(_ =>
		{
			OnPropertyChanged(nameof(IsMuteButtonVisible));
			if (Config.Audio.ShowMuteButtonInMainWindow)
				IsVolumePanelOpen = false;
		});

		if (subWindowsService != null)
		{
			subWindowsService.SeriesWindowOpened += OnSeriesWindowOpened;
			if (subWindowsService is Services.MobileSubWindowsService mobileService)
			{
				_mobileSubWindowsService = mobileService;
				mobileService.SettingsRequested += OpenSettings;
				mobileService.DebugRequested += OpenSettings;
				mobileService.WindowThemeEditRequested += OpenWindowThemeEditor;
				mobileService.IntensityThemeEditRequested += OpenIntensityThemeEditor;
				mobileService.TransientSeriesWindowOpened += OnTransientSeriesWindowOpened;
				mobileService.TransientSeriesWindowClosed += OnTransientSeriesWindowClosed;
			}
		}

		MonitoringForegroundService.RunningStateChanged += OnMonitoringStateChanged;
		MainActivity.Current?.EnsureMonitoringStatusPolling();
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		RefreshMonitoringStatus();
		StrongReferenceMessenger.Default.Register<ApplicationClosing>(this, (_, _) => CloseReplay());
		StrongReferenceMessenger.Default.Register<ActiveRequest>(this, (_, request) =>
			RevealSeries(request.Series));
		StrongReferenceMessenger.Default.Register<ShowMainWindowRequested>(this, (_, _) =>
			Dispatcher.UIThread.Post(RevealMainWindow));

		if (config.ShowWizard)
			IsSetupWizardOpen = true;
	}

	public void SelectSeriesByKey(string seriesKey)
	{
		var item = Series.FirstOrDefault(s => string.Equals(s.Series.Meta.Key, seriesKey, StringComparison.Ordinal));
		if (item == null)
		{
			RevealMainWindow();
			return;
		}
		RevealSeries(item.Series);
	}

	public void OpenCurrentEew()
	{
		var item = Series.FirstOrDefault(s =>
			string.Equals(s.Series.Meta.Key, "kyoshin-monitor", StringComparison.Ordinal));
		if (item == null)
			return;

		CloseReplay();
		CloseMobileSpecificPages();
		SelectSeries(item, openDetail: false);
		IsSettingsOpen = false;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
		IsMapVisible = true;
	}

	public void RevealSeries(SeriesBase series)
	{
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(() => RevealSeries(series));
			return;
		}
		if (_isRevealingSeries)
			return;

		var item = Series.FirstOrDefault(s => s.Series == series);
		if (item == null)
			return;

		_isRevealingSeries = true;
		try
		{
			// A notification or workflow must reveal the series itself, not only update
			// the selection behind an open replay/settings overlay.
			CloseReplay();
			SelectSeries(item);
			ShowMainWindowCore();
			IsMapVisible = true;
			MainActivity.Current?.RequestForeground(item.Series.Meta.Key, item.Title);
		}
		finally
		{
			_isRevealingSeries = false;
		}
	}

	public void RevealMainWindow()
	{
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(RevealMainWindow);
			return;
		}
		CloseReplay();
		ShowMainWindowCore();
		IsMapVisible = true;
		MainActivity.Current?.RequestForeground(
			SelectedSeries?.Series.Meta.Key,
			SelectedSeries?.Title ?? MobileTitle);
	}

	private void ShowMainWindowCore()
	{
		IsDashboardVisible = false;
		IsSettingsOpen = false;
		CloseSeriesDetail();
	}

	public void RefreshMonitoringStatus()
	{
		OnPropertyChanged(nameof(IsMonitoringRunning));
		OnPropertyChanged(nameof(IsMonitoringStarting));
		OnPropertyChanged(nameof(IsRestartOnBootEnabled));
		OnPropertyChanged(nameof(IsMonitoringStopped));
		OnPropertyChanged(nameof(IsMonitoringStartFailed));
		ScheduleAndroidStatusRefresh();
	}

	private void ScheduleAndroidStatusRefresh()
		=> _ = RefreshAndroidStatusAsync();

	private async Task RefreshAndroidStatusAsync()
	{
		if (!await _androidStatusRefreshLock.WaitAsync(0))
			return;

		try
		{
			var status = await Task.Run(ReadAndroidStatus);
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				_notificationPermissionGranted = status.NotificationPermissionGranted;
				_areNotificationChannelsEnabled = status.AreNotificationChannelsEnabled;
				_normalNotificationChannelEnabled = status.NormalNotificationChannelEnabled;
				_criticalNotificationChannelEnabled = status.CriticalNotificationChannelEnabled;
				_ignoringBatteryOptimizations = status.IgnoringBatteryOptimizations;
				_isDndAccessMissing = status.IsDndAccessMissing;

				OnPropertyChanged(nameof(IsNotificationPermissionGranted));
				OnPropertyChanged(nameof(AreNotificationChannelsEnabled));
				OnPropertyChanged(nameof(IsNormalNotificationChannelEnabled));
				OnPropertyChanged(nameof(IsCriticalNotificationChannelEnabled));
				OnPropertyChanged(nameof(IsIgnoringBatteryOptimizations));
				OnPropertyChanged(nameof(BatteryOptimizationStatus));
				OnPropertyChanged(nameof(IsDndAccessMissing));
			});
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Warn("KEViNotification", $"Android status refresh failed: {ex.Message}");
		}
		finally
		{
			_androidStatusRefreshLock.Release();
		}
	}

	private static (
		bool NotificationPermissionGranted,
		bool AreNotificationChannelsEnabled,
		bool NormalNotificationChannelEnabled,
		bool CriticalNotificationChannelEnabled,
		bool IgnoringBatteryOptimizations,
		bool IsDndAccessMissing) ReadAndroidStatus()
	{
		var context = global::Android.App.Application.Context;
		AndroidNotificationProvider.EnsureChannels(context);
		var notificationPermissionGranted =
			global::AndroidX.Core.App.NotificationManagerCompat.From(context).AreNotificationsEnabled();
		var normalChannelEnabled = AndroidNotificationProvider.IsChannelEnabled(
			context,
			AndroidNotificationProvider.NormalChannelId);
		var criticalChannelEnabled = AndroidNotificationProvider.IsChannelEnabled(
			context,
			AndroidNotificationProvider.CriticalChannelId);
		var powerManager = (global::Android.OS.PowerManager?)context.GetSystemService(
			global::Android.Content.Context.PowerService);
		var ignoringBatteryOptimizations =
			powerManager?.IsIgnoringBatteryOptimizations(context.PackageName ?? string.Empty) == true;
		var notificationManager = (global::Android.App.NotificationManager?)context.GetSystemService(
			global::Android.Content.Context.NotificationService);
		var isDndAccessMissing = Build.VERSION.SdkInt >= BuildVersionCodes.M &&
			notificationManager?.IsNotificationPolicyAccessGranted != true;

		return (
			notificationPermissionGranted,
			normalChannelEnabled && criticalChannelEnabled,
			normalChannelEnabled,
			criticalChannelEnabled,
			ignoringBatteryOptimizations,
			isDndAccessMissing);
	}

	[RelayCommand]
	public void RestartMonitoring()
	{
		MainActivity.Current?.RestartMonitoringService();
		RefreshMonitoringStatus();
	}

	[RelayCommand]
	public void StartMonitoring()
	{
		MainActivity.Current?.StartMonitoring();
		RefreshMonitoringStatus();
	}

	[RelayCommand]
	public void StopMonitoring()
	{
		MainActivity.Current?.StopMonitoringService();
		RefreshMonitoringStatus();
	}

	[RelayCommand]
	public void RestartApplication()
	{
		if (MainActivity.Current?.RestartApplication() == false)
			return;
	}

	private void OnMonitoringStateChanged(object? sender, EventArgs e)
		=> Dispatcher.UIThread.Post(RefreshMonitoringStatus);

	private void OnMainSelectedSeriesChanged(SeriesBase? series)
	{
		if (_isApplyingSelection || series == null)
			return;

		var item = Series.FirstOrDefault(s => s.Series == series);
		if (item == null)
			return;

		_isApplyingSelection = true;
		try
		{
			foreach (var candidate in Series)
				candidate.IsSelected = candidate == item;
			SelectedSeries = item;
			MobileTitle = item.Title;
			NotifySeriesLayoutChanged();
		}
		finally
		{
			_isApplyingSelection = false;
		}

		if (_seriesDetailRequested)
			Main.EnsureSelectedSeriesDisplayControl();
	}

	private void OnEnabledSeriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
		{
			foreach (var item in e.NewItems.OfType<SeriesBase>())
			{
				if (!IsSupportedMobileSeries(item) || Series.Any(s => s.Series == item))
					continue;
				Series.Add(new MobileSeriesItem(item));
			}
		}
		else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems != null)
		{
			foreach (var item in e.OldItems.OfType<SeriesBase>())
			{
				var existing = Series.FirstOrDefault(s => s.Series == item);
				if (existing != null)
					Series.Remove(existing);
			}
		}

		if (SelectedSeries == null && Series.FirstOrDefault() is { } first)
			SelectSeries(first);
	}

	public void SelectSeries(MobileSeriesItem? item, bool openDetail = true)
	{
		if (item == null || _isApplyingSelection)
			return;

		_isApplyingSelection = true;
		foreach (var series in Series)
			series.IsSelected = series == item;
		SelectedSeries = item;
		Main.SelectedSeries = item.Series;
		MobileTitle = item.Title;
		_isApplyingSelection = false;
		NotifySeriesLayoutChanged();

		IsDashboardVisible = false;
		IsSeriesDetailOpen = openDetail && item.Series.Meta.Key != "kyoshin-monitor";
		_seriesDetailRequested = IsSeriesDetailOpen;
		if (IsSeriesDetailOpen)
			Main.EnsureSelectedSeriesDisplayControl();
	}

	[RelayCommand]
	public void OpenDashboard()
	{
		if (IsSettingsOpen)
			CloseSettings();
		else
			CloseMobileSpecificPages();
		CloseReplay();
		IsDashboardVisible = true;
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
		IsMapVisible = true;
	}

	[RelayCommand]
	public void ShowMap()
	{
		if (IsSettingsOpen)
			CloseSettings();
		else
			CloseMobileSpecificPages();
		CloseReplay();
		IsDashboardVisible = false;
		CloseSeriesDetail();
		IsMapVisible = true;
	}

	public void CloseDashboard()
		=> IsDashboardVisible = false;

	[RelayCommand]
	public void ToggleSeriesDetail()
	{
		IsSeriesDetailOpen = !IsSeriesDetailOpen;
		_seriesDetailRequested = IsSeriesDetailOpen;
		if (IsSeriesDetailOpen)
			Main.EnsureSelectedSeriesDisplayControl();
	}

	public void CloseSeriesDetail()
	{
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
	}

	public void OpenSettings()
	{
		CloseReplay();
		CloseMobileSpecificPages();
		if (!EnsureSettingsLoaded())
			return;
		IsSettingsOpen = true;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
	}

	[RelayCommand]
	public void ToggleSettings()
	{
		if (IsSettingsOpen &&
			!IsFeedbackOpen &&
			!IsVersionOpen &&
			!IsThemeEditorOpen)
		{
			CloseSettings();
			return;
		}

		if (!EnsureSettingsLoaded())
			return;
		CloseMobileSpecificPages();
		CloseReplay();
		IsSettingsOpen = true;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
	}

	public void CloseSettings()
	{
		CloseMobileSpecificPages();
		IsSettingsOpen = false;
		ConfigurationLoader.Save(Config);
	}

	[RelayCommand]
	public void CompleteSetupWizard()
	{
		Config.ShowWizard = false;
		ConfigurationLoader.Save(Config);
		IsSetupWizardOpen = false;
	}

	[RelayCommand]
	public void ToggleMap()
		=> IsMapVisible = !IsMapVisible;

	[RelayCommand]
	public void ToggleVolume()
		=> IsVolumePanelOpen = !IsVolumePanelOpen;

	[RelayCommand]
	public void ToggleMute()
		=> IsMuted = !IsMuted;

	public void CloseVolumePanel()
		=> IsVolumePanelOpen = false;

	public bool HandleBackNavigation()
	{
		if (IsSetupWizardOpen)
			return false;
		if (IsWindowThemeEditorOpen || IsIntensityThemeEditorOpen)
		{
			CloseThemeEditors();
			return true;
		}
		if (IsFeedbackOpen || IsVersionOpen)
		{
			CloseMobileSpecificPages();
			return true;
		}
		if (IsVolumePanelOpen)
		{
			IsVolumePanelOpen = false;
			return true;
		}
		if (IsReplayOpen)
		{
			if (IsReplayDetailsOpen)
				IsReplayDetailsOpen = false;
			else
				CloseReplay();
			return true;
		}
		if (IsSettingsOpen)
		{
			if (Settings?.IsPageOpen == true)
				Settings.BackToList();
			else
				CloseSettings();
			return true;
		}
		if (IsDashboardVisible)
		{
			CloseDashboard();
			return true;
		}
		if (IsEarthquakeDetailVisible &&
			MobileEarthquakeView.Current?.HandleBackNavigation() == true)
			return true;
		if (IsSeriesDetailOpen)
		{
			CloseSeriesDetail();
			return true;
		}
		if (!IsMapVisible)
		{
			IsMapVisible = true;
			return true;
		}
		return false;
	}

	private bool EnsureSettingsLoaded()
	{
		if (_settings != null)
			return true;

		try
		{
			_settings = ServiceLocator.Current.RequireService<MobileSettingsViewModel>();
			OnPropertyChanged(nameof(Settings));
			// The settings template is instantiated only after opening settings. This keeps
			// every desktop setting page out of the Android cold-start path.
			SettingsHostContent = this;
			return true;
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Error("KEViSettings", $"Settings initialization failed: {ex}");
			return false;
		}
	}

	public void OpenFeedback()
	{
		CloseReplay();
		IsSettingsOpen = false;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		IsVersionOpen = false;
		IsFeedbackOpen = true;
	}

	public void OpenVersion()
	{
		CloseReplay();
		IsSettingsOpen = false;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		IsFeedbackOpen = false;
		IsVersionOpen = true;
	}

	public void CloseMobileSpecificPages()
	{
		IsFeedbackOpen = false;
		IsVersionOpen = false;
		IsWindowThemeEditorOpen = false;
		IsIntensityThemeEditorOpen = false;
		ThemeEditor.Close();
	}

	public bool IsObservationPointEditor
		=> SelectedSeries?.Series.Meta.Key == "observation-point-editor";
	public Thickness SeriesDetailMargin
		=> IsObservationPointEditor || IsEarthquakeSeries ? new(0) : new Thickness(8, 8, 8, 56);
	public CornerRadius SeriesDetailCornerRadius
		=> IsObservationPointEditor || IsEarthquakeSeries ? new(0) : new CornerRadius(10);
	public bool IsSeriesDetailFullscreen => IsObservationPointEditor;
	public double SeriesDetailMinWidth
		=> IsObservationPointEditor || IsEarthquakeSeries ? 0 : SelectedSeries?.Series.MinViewSize.Width ?? 0;
	public double SeriesDetailMinHeight
		=> IsObservationPointEditor || IsEarthquakeSeries ? 0 : SelectedSeries?.Series.MinViewSize.Height ?? 0;

	private void NotifySeriesLayoutChanged()
	{
		OnPropertyChanged(nameof(IsObservationPointEditor));
		OnPropertyChanged(nameof(IsTsunamiSeries));
		OnPropertyChanged(nameof(IsNativeSeriesDetail));
		OnPropertyChanged(nameof(IsMapOverlayVisible));
		OnPropertyChanged(nameof(IsMapWorkspaceVisible));
		OnPropertyChanged(nameof(IsEarthquakeDetailVisible));
		OnPropertyChanged(nameof(IsTsunamiDetailVisible));
		OnPropertyChanged(nameof(IsSeriesDetailWithBackVisible));
		OnPropertyChanged(nameof(IsSeriesDetailSheetVisible));
		OnPropertyChanged(nameof(IsVolumePanelVisible));
		OnPropertyChanged(nameof(IsSeriesDescriptionVisible));
		OnPropertyChanged(nameof(SeriesDetailMargin));
		OnPropertyChanged(nameof(SeriesDetailCornerRadius));
		OnPropertyChanged(nameof(IsSeriesDetailFullscreen));
		OnPropertyChanged(nameof(SeriesDetailMinWidth));
		OnPropertyChanged(nameof(SeriesDetailMinHeight));
	}

	partial void OnIsWindowThemeEditorOpenChanged(bool value)
	{
		OnPropertyChanged(nameof(IsThemeEditorOpen));
		NotifyNavigationSelectionChanged();
	}

	partial void OnIsIntensityThemeEditorOpenChanged(bool value)
	{
		OnPropertyChanged(nameof(IsThemeEditorOpen));
		NotifyNavigationSelectionChanged();
	}

	partial void OnIsDashboardVisibleChanged(bool value)
	{
		OnPropertyChanged(nameof(AppBarTitle));
		NotifyNavigationSelectionChanged();
	}

	partial void OnIsMapVisibleChanged(bool value)
		=> NotifyNavigationSelectionChanged();

	partial void OnIsSettingsOpenChanged(bool value)
		=> NotifyNavigationSelectionChanged();

	partial void OnIsFeedbackOpenChanged(bool value)
		=> NotifyNavigationSelectionChanged();

	partial void OnIsVersionOpenChanged(bool value)
		=> NotifyNavigationSelectionChanged();

	partial void OnIsSetupWizardOpenChanged(bool value)
		=> NotifyNavigationSelectionChanged();

	partial void OnReplayWindowChanged(SeriesWindowViewModel? value)
		=> NotifyNavigationSelectionChanged();

	private void NotifyNavigationSelectionChanged()
	{
		OnPropertyChanged(nameof(IsFeaturesTabActive));
		OnPropertyChanged(nameof(IsMapTabActive));
		OnPropertyChanged(nameof(IsSettingsTabActive));
	}

	public void OpenWindowThemeEditor()
	{
		if (KyoshinEewViewerApp.Selector?.SelectedWindowTheme is not { } theme)
			return;
		ThemeEditor.OpenWindowTheme(theme);
		IsFeedbackOpen = false;
		IsVersionOpen = false;
		IsIntensityThemeEditorOpen = false;
		IsWindowThemeEditorOpen = true;
	}

	public void OpenIntensityThemeEditor()
	{
		if (KyoshinEewViewerApp.Selector?.SelectedIntensityTheme is not { } theme)
			return;
		ThemeEditor.OpenIntensityTheme(theme);
		IsFeedbackOpen = false;
		IsVersionOpen = false;
		IsWindowThemeEditorOpen = false;
		IsIntensityThemeEditorOpen = true;
	}

	public void CloseThemeEditors()
		=> ThemeEditor.RequestClose(() =>
		{
			ThemeEditor.Close();
			IsWindowThemeEditorOpen = false;
			IsIntensityThemeEditorOpen = false;
		});

	private void OnTransientSeriesWindowOpened(SeriesBase series)
	{
		if (ReplayWindow?.Series == series)
			return;

		var window = new SeriesWindowViewModel(series, Config);
		window.AttachToSeries();
		ReplayWindow = window;
		OnPropertyChanged(nameof(Replay));
		OnPropertyChanged(nameof(IsReplayOpen));
		IsReplayDetailsOpen = false;
		IsSettingsOpen = false;
		IsDashboardVisible = false;
		IsSeriesDetailOpen = false;
		_seriesDetailRequested = false;
	}

	private void OnTransientSeriesWindowClosed(SeriesBase series)
	{
		if (ReplayWindow?.Series != series)
			return;

		var window = ReplayWindow;
		ReplayWindow = null;
		IsReplayDetailsOpen = false;
		window.DetachFromSeries();
		OnPropertyChanged(nameof(Replay));
		OnPropertyChanged(nameof(IsReplayOpen));
	}

	public void CloseReplay()
	{
		var series = ReplayWindow?.Series;
		if (series == null)
			return;
		if (_mobileSubWindowsService == null)
			OnTransientSeriesWindowClosed(series);
		else
			_mobileSubWindowsService.CloseSeriesWindow(series);
	}

	[RelayCommand]
	public void FocusReplayHypocenter()
		=> Replay?.FocusHypocenterCommand.Execute(null);

	public void ToggleReplayDetails()
		=> IsReplayDetailsOpen = !IsReplayDetailsOpen;

	private void OnSeriesWindowOpened(SeriesBase series)
	{
		var item = Series.FirstOrDefault(s => s.Series == series);
		if (item != null)
			Series.Remove(item);
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		MobileTitle = SelectedSeries?.Title ?? "KEVi";
		NotifyCurrentEewChanged();
	}

	private void OnDisplayEewsChanged(Eew[] eews)
	{
		if (!_isFollowKyoshinMonitorEew)
			return;
		var latest = SelectCurrentEew(eews);
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(() => SetCurrentEew(latest));
			return;
		}
		SetCurrentEew(latest);
	}

	private void SetCurrentEew(Eew? eew)
	{
		_currentEew = eew;
		NotifyCurrentEewChanged();
	}

	public void SetCurrentEew(Eew? eew, bool followKyoshinMonitor)
	{
		_isFollowKyoshinMonitorEew = followKyoshinMonitor;
		SetCurrentEew(eew);
	}

	private void NotifyCurrentEewChanged()
	{
		OnPropertyChanged(nameof(HasCurrentEew));
		OnPropertyChanged(nameof(IsEewSummaryVisible));
		OnPropertyChanged(nameof(CurrentEewReportNumberText));
		OnPropertyChanged(nameof(CurrentEewTitle));
		OnPropertyChanged(nameof(CurrentEewTypeTitle));
		OnPropertyChanged(nameof(CurrentEewPlaceText));
		OnPropertyChanged(nameof(CurrentEewMagnitudeText));
		OnPropertyChanged(nameof(CurrentEewDepthText));
		OnPropertyChanged(nameof(CurrentEewIntensityText));
		OnPropertyChanged(nameof(CurrentEewOccurrenceText));
		OnPropertyChanged(nameof(CurrentEewSourceText));
	}

	private static Eew? SelectCurrentEew(Eew[] eews)
	{
		var latest = SelectPrimaryEew(eews);
		if (latest == null)
			return null;
		return eews
			.Where(eew => !eew.IsCancelled &&
				string.Equals(eew.Id, latest.Id, StringComparison.Ordinal))
			.OrderByDescending(eew => eew.SerialNo)
			.ThenByDescending(eew => eew.ReceiveTime)
			.FirstOrDefault() ?? latest;
	}

	private static Eew? SelectPrimaryEew(Eew[] eews)
		=> eews
			.Where(eew => !eew.IsCancelled)
			.OrderByDescending(eew => eew.IsWarning)
			.ThenByDescending(eew => eew.ReceiveTime)
			.ThenByDescending(eew => eew.SerialNo)
			.FirstOrDefault()
			?? eews
				.OrderByDescending(eew => eew.ReceiveTime)
				.ThenByDescending(eew => eew.SerialNo)
				.FirstOrDefault();

	public static bool IsSupportedMobileSeries(SeriesBase series)
		=> IsSupportedMobileSeries(series.Meta);

	public static bool IsSupportedMobileSeries(SeriesMeta meta)
		=> meta.Key is not ("lightning" or "typhoon" or "shake-detection-verifier");
}
