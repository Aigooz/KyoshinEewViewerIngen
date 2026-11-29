using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.DCReportParser;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Workflow;
using KyoshinEewViewer.Series.Qzss.Events;
using KyoshinEewViewer.Series.Tsunami;
using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Services.ExternalPublishers.Axis;
using KyoshinEewViewer.Services.Feedback;
using KyoshinEewViewer.Services.TelegramPublishers.Dmdata;
using KyoshinEewViewer.Services.Voicevox;
using KyoshinEewViewer.Services.Workflows;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Views.SettingPages;
using KyoshinMonitorLib;
using R3;
using Scriban.Syntax;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.ViewModels;

public partial class SettingWindowViewModel : ViewModelBase
{
	public static Dictionary<KyoshinEventLevel, LocalizedValue> KyoshinEventLevelNames { get; } = new()
	{
		{ KyoshinEventLevel.Weaker, LocalizedExtension.GetValue("EventLevelWeaker") },
		{ KyoshinEventLevel.Weak, LocalizedExtension.GetValue("EventLevelWeak") },
		{ KyoshinEventLevel.Medium, LocalizedExtension.GetValue("EventLevelMedium") },
		{ KyoshinEventLevel.Strong, LocalizedExtension.GetValue("EventLevelStrong") },
		{ KyoshinEventLevel.Stronger, LocalizedExtension.GetValue("EventLevelStronger") },
		{ KyoshinEventLevel.Disabled, LocalizedExtension.GetValue("EventLevelDisabled") },
	};
	/// <summary>
	/// 地点予測を展開表示する震度のしきい値の選択肢
	/// </summary>
	public static Dictionary<JmaIntensity, LocalizedValue> PointForecastExpandIntensityNames { get; } = new()
	{
		{ JmaIntensity.Int1, LocalizedExtension.GetValue("PointForecastIntensity1") },
		{ JmaIntensity.Int2, LocalizedExtension.GetValue("PointForecastIntensity2") },
		{ JmaIntensity.Int3, LocalizedExtension.GetValue("PointForecastIntensity3") },
		{ JmaIntensity.Int4, LocalizedExtension.GetValue("PointForecastIntensity4") },
		{ JmaIntensity.Int5Lower, LocalizedExtension.GetValue("PointForecastIntensity5Lower") },
		{ JmaIntensity.Int5Upper, LocalizedExtension.GetValue("PointForecastIntensity5Upper") },
		{ JmaIntensity.Int6Lower, LocalizedExtension.GetValue("PointForecastIntensity6Lower") },
		{ JmaIntensity.Int6Upper, LocalizedExtension.GetValue("PointForecastIntensity6Upper") },
		{ JmaIntensity.Int7, LocalizedExtension.GetValue("PointForecastIntensity7") },
	};
	public static Dictionary<KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode, LocalizedValue> KyoshinMonitorModeNames { get; } = new()
	{
		{ KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.None, LocalizedExtension.GetValue("MonitorModeNone") },
		{ KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Kmoni, LocalizedExtension.GetValue("MonitorModeKmoni") },
		{ KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni, LocalizedExtension.GetValue("MonitorModeLmoni") },
	};
	public static Dictionary<ShakeDetectionDisplayMode, LocalizedValue> ShakeDetectionDisplayModeNames { get; } = new()
	{
		{ ShakeDetectionDisplayMode.None, LocalizedExtension.GetValue("ShakeDisplayNone") },
		{ ShakeDetectionDisplayMode.Grid, LocalizedExtension.GetValue("ShakeDisplayGrid") },
		{ ShakeDetectionDisplayMode.ConvexHull, LocalizedExtension.GetValue("ShakeDisplayConvexHull") },
	};
	public static Dictionary<ShakeDetectionAnimationMode, LocalizedValue> ShakeDetectionAnimationModeNames { get; } = new()
	{
		{ ShakeDetectionAnimationMode.None, LocalizedExtension.GetValue("ShakeAnimationNone") },
		{ ShakeDetectionAnimationMode.Blink, LocalizedExtension.GetValue("ShakeAnimationBlink") },
		{ ShakeDetectionAnimationMode.Pulse, LocalizedExtension.GetValue("ShakeAnimationPulse") },
	};

	public KyoshinEewViewerConfiguration Config { get; }
	public string Language
	{
		get => Config.Language;
		set
		{
			if (Config.Language == value)
				return;

			Config.Language = value;
			LocalizationCulture.SetLanguage(value);
			ConfigurationLoader.Save(Config);
		}
	}

	public static IReadOnlyDictionary<string, string> LanguageNames { get; } = new Dictionary<string, string>
	{
		["ja"] = "日本語",
		["zh-Hans"] = "简体中文",
	};
	public SeriesController SeriesController { get; }
	public SoundPlayerService SoundPlayerService { get; }
	public UpdateCheckService UpdateCheckService { get; }
	public WorkflowService WorkflowService { get; }
	public VoicevoxService VoicevoxService { get; }
	public ISubWindowsService? SubWindowService { get; }

	private ILogger Logger { get; }
	private readonly IStartupRegistrationService? _startupRegistrationService;
	private bool _startWithWindows;
	private string? _startupRegistrationError;

	public bool StartWithWindows
	{
		get => _startWithWindows;
		set
		{
			if (!SetProperty(ref _startWithWindows, value))
				return;

			try
			{
				_startupRegistrationService?.SetEnabled(value);
				StartupRegistrationError = null;
			}
			catch (Exception ex)
			{
				Logger.LogError(ex, "Failed to update Windows startup registration");
				_startWithWindows = _startupRegistrationService?.IsEnabled ?? false;
				OnPropertyChanged(nameof(StartWithWindows));
				StartupRegistrationError = LocalizedExtension.Get("StartupRegistrationFailed");
			}
		}
	}

	public string? StartupRegistrationError
	{
		get => _startupRegistrationError;
		private set => SetProperty(ref _startupRegistrationError, value);
	}

	[RelayCommand]
	private void OpenEarthquakeSimulation()
		=> SubWindowService?.ShowEarthquakeSimulationWindow();

	private ISettingPage _selectedSettingPage;
	public ISettingPage SelectedSettingPage
	{
		get => _selectedSettingPage;
		set {
			var oldValue = _selectedSettingPage;
			SetProperty(ref _selectedSettingPage, value);
			if (value is BasicSettingPage && oldValue is not BasicSettingPage)
			{
				SelectedSettingPage = oldValue;
				return;
			}
		}
	}
	private BasicSettingPage<UpdatePage> UpdatePage { get; }
	public ISettingPage[] SettingPages { get; }

	public SettingWindowViewModel(
		KyoshinEewViewerConfiguration config,
		SeriesController seriesController,
		UpdateCheckService updateCheckService,
		SoundPlayerService soundPlayerService,
		WorkflowService workflowService,
		VoicevoxService voicevoxService,
		ILogger<SettingWindowViewModel> logger,
		DmdataSettingPage dmdataPage,
		AxisSettingPage axisPage,
		FeedbackSettingPage feedbackPage,
		ISubWindowsService? subWindowService = null,
		IStartupRegistrationService? startupRegistrationService = null)
	{
		Config = config;
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		SeriesController = seriesController ?? throw new ArgumentNullException(nameof(seriesController));
		UpdateCheckService = updateCheckService;
		SoundPlayerService = soundPlayerService;
		WorkflowService = workflowService;
		VoicevoxService = voicevoxService;
		SubWindowService = subWindowService;
		_startupRegistrationService = startupRegistrationService;
		_startWithWindows = startupRegistrationService?.IsEnabled ?? false;

		Logger = logger;
		if (_startWithWindows)
		{
			try
			{
				_startupRegistrationService?.SetEnabled(true);
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "Failed to refresh Windows startup registration");
				_startWithWindows = false;
				StartupRegistrationError = LocalizedExtension.Get("StartupRegistrationFailed");
			}
		}

		Series = SeriesController.AllSeries.Select(s => new SeriesViewModel(s, Config)).ToArray();
		RefreshDebugObservationPoints();

		RegisteredSounds = SoundPlayerService.RegisteredSounds.Select(s => new SoundConfigViewModel(s.Key, s.Value)).ToArray();
		OpenSoundFile = new AsyncRelayCommand<KyoshinEewViewerConfiguration.SoundConfig>(async config =>
		{
			if (await SoundFilePicker.PickAsync() is { } localPath)
				config.FilePath = localPath;
		});

		ResetMapPosition = new RelayCommand(() =>
		{
			Config.Map.Location1 = new(45.619358f, 145.77399f);
			Config.Map.Location2 = new(29.997368f, 128.22534f);
		});

		updateCheckService.Updated += a =>
		{
			VersionInfos = a;
			OnPropertyChanged(nameof(HasAvailableUpdate));
		};
		VersionInfos = updateCheckService.AvailableUpdateVersions;

		updateCheckService.ObservePropertyChanged(x => x.IsUpdateIndeterminate).Subscribe(x => IsUpdateIndeterminate = x);
		updateCheckService.ObservePropertyChanged(x => x.UpdateProgress).Subscribe(x => UpdateProgress = x);
		updateCheckService.ObservePropertyChanged(x => x.UpdateProgressMax).Subscribe(x => UpdateProgressMax = x);
		updateCheckService.ObservePropertyChanged(x => x.UpdateState).Subscribe(x => UpdateState = x);

		SelectedWorkflow = WorkflowService.Workflows.FirstOrDefault();

		VoicevoxService.ObservePropertyChanged(x => x.Speakers)
			.Subscribe(_ => RefreshVoicevoxSpeakerName());


		UpdatePage = new BasicSettingPage<UpdatePage>("\xf071", LocalizedExtension.GetValue("SettingsUpdate"), []);
		SettingPages = [
			UpdatePage,
			new BasicSettingPage<GeneralPage>("\xf53f", LocalizedExtension.GetValue("SettingsGeneral"), []),
			new BasicSettingPage<FeaturePage>("\xf085", LocalizedExtension.GetValue("SettingsFeatures"), []),
			new BasicSettingPage<NotifyPage>("\xf075", LocalizedExtension.GetValue("SettingsNotifications"), []),
			new BasicSettingPage<MultiWindowPage>("\xf2d2", LocalizedExtension.GetValue("SettingsMultiWindow"), []),
			new BasicSettingPage<SoundPage>("\xf028", LocalizedExtension.GetValue("SettingsSound"), []),
			new BasicSettingPage<WorkflowPage>("\xe289", LocalizedExtension.GetValue("SettingsWorkflows"), []),
			new BasicSettingPage<VoicevoxPage>("\xf075", "VOICEVOX", []),
			..SeriesController.EnabledSeries.SelectMany(s => s.SettingPages),
			new BasicSettingPage("\xf48b", LocalizedExtension.GetValue("SettingsStreamingServices"), [
				dmdataPage,
				axisPage,
			]),
			new BasicSettingPage<MapPage>("\xf5a0", LocalizedExtension.GetValue("SettingsMap"), []),
			feedbackPage,
			new BasicSettingPage<AboutPage>("\xf129", LocalizedExtension.GetValue("SettingsAbout"), []),
			new BasicSettingPage<LicencePage>("\xf2c2", LocalizedExtension.GetValue("SettingsLicenses"), []),
			new BasicSettingPage<DebugMenuPage>("\xf188", LocalizedExtension.GetValue("DebugMenuTitle"), []),
		];
		_selectedSettingPage = SettingPages[1];
		if (Design.IsDesignMode)
		{
			IsDebug = true;
			VersionInfos =
			[
				new VersionInfo
				{
					Time = DateTime.Now,
					Message = "test",
					VersionString = "1.1.31.0"
				},
			];
			IsUpdating = true;
			IsUpdateIndeterminate = false;
			UpdateProgressMax = 100;
			UpdateProgress = 50;
			return;
		}
#if DEBUG
		IsDebug = true;
#endif
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(Title));
		RefreshVoicevoxSpeakerName();
	}

	private void RefreshVoicevoxSpeakerName()
	{
		if (VoicevoxService.Speakers.Length == 0)
		{
			VoicevoxSpeakerName = LocalizedExtension.Get("VoicevoxSpeakersNotLoaded");
			return;
		}

		VoicevoxSpeakerName = VoicevoxService.Speakers.SelectMany(s => s switch
		{
			MultiStyleSpeaker multiStyle => multiStyle.Styles,
			SingleStyleSpeaker singleStyle => [singleStyle],
			_ => [],
		}).FirstOrDefault(s => s.SpeakerId == Config.Voicevox.SpeakerId)?.Name ?? LocalizedExtension.Get("UnknownSpeaker");
	}

	public string Title => LocalizedExtension.Get("SettingsTitle");

	[ObservableProperty]
	public partial bool IsDebug { get; set; }

	public List<JmaIntensity> Ints { get; } = [
		JmaIntensity.Unknown,
		JmaIntensity.Int0,
		JmaIntensity.Int1,
		JmaIntensity.Int2,
		JmaIntensity.Int3,
		JmaIntensity.Int4,
		JmaIntensity.Int5Lower,
		JmaIntensity.Int5Upper,
		JmaIntensity.Int6Lower,
		JmaIntensity.Int6Upper,
		JmaIntensity.Int7,
		JmaIntensity.Error,
	];

	public List<LpgmIntensity> LpgmInts { get; } = [
		LpgmIntensity.Unknown,
		LpgmIntensity.LpgmInt0,
		LpgmIntensity.LpgmInt1,
		LpgmIntensity.LpgmInt2,
		LpgmIntensity.LpgmInt3,
		LpgmIntensity.LpgmInt4,
		LpgmIntensity.Error,
	];

	public SeriesViewModel[] Series { get; }

	public bool IsSoundActivated => SoundPlayerService.IsAvailable;
	public SoundConfigViewModel[] RegisteredSounds { get; }

	[ObservableProperty]
	public partial Workflow? SelectedWorkflow { get; set; }

	public void LoadWorkflows()
	{
		WorkflowService.LoadWorkflows();
		SelectedWorkflow = WorkflowService.Workflows.FirstOrDefault(w => w.Id == SelectedWorkflow?.Id)
			?? WorkflowService.Workflows.FirstOrDefault();
	}
	public void AddWorkflow()
	{
		var wf = new Workflow() { Name = LocalizedExtension.Get("WorkflowNewName"), Trigger = new DummyTrigger() };
		WorkflowService.Workflows.Add(wf);
		SelectedWorkflow = wf;
	}
	public async void RemoveWorkflow(object? parameter)
	{
		if (parameter is not Workflow workflow)
			return;
		var result = await DialogHelper.ShowSettingWindowConfirmationDialogAsync(
			LocalizedExtension.Get("WorkflowDeleteTitle"),
			string.Format(LocalizedExtension.Get("WorkflowDeleteConfirm"), workflow.Name));
		
		if (result)
		{
			WorkflowService.Workflows.Remove(workflow);
			SelectedWorkflow = WorkflowService.Workflows.FirstOrDefault();
		}
	}
	public async Task TestRunWorkflow(object? parameter)
	{
		if (parameter is not Workflow workflow)
			return;
		workflow.IsTestRunning = true;
		try
		{
			await workflow.TestRunAsync();
		}
		catch (ScriptRuntimeException ex)
		{
			// ユーザーが記述したテンプレートの問題のため、Sentry に送信しない
			Logger.LogWarning(ex, "ワークフローのテスト実行中にテンプレートのエラーが発生しました");
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "ワークフローのテスト実行中に例外が発生しました");
		}
		finally
		{
			workflow.IsTestRunning = false;
		}
	}
	public async Task OpenSoundFileForWorkflow(object? parameter)
	{
		if (parameter is not PlaySoundAction action)
			return;
		await action.SelectFileAsync();
	}
	public void OpenWorkflowPage()
		=> UrlOpener.OpenUrl("https://github.com/ingen084/KyoshinEewViewerIngen/blob/develop/workflow-guide.md");


	[ObservableProperty]
	public partial string VoicevoxSpeakerName { get; set; } = LocalizedExtension.Get("VoicevoxSpeakersNotLoaded");
	[ObservableProperty]
	public partial bool IsVoicevoxTestPlaying { get; set; }

	public async Task PlayVoicevoxTestSound()
	{
		try
		{
			IsVoicevoxTestPlaying = true;
			await VoicevoxService.PlayTest();
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "VOICEVOX のテスト再生中に例外が発生しました");
		}
		finally
		{
			IsVoicevoxTestPlaying = false;
		}
	}
	public Task UpdateVoicevoxSpeakers()
		=> VoicevoxService.GetSpeakers();
	public void UpdateVoicevoxSpeaker(object? parameter)
	{
		if (parameter is not SingleStyleSpeaker ss)
			return;
		Config.Voicevox.SpeakerId = ss.SpeakerId;
		VoicevoxSpeakerName = ss.Name;
	}
	public void ClearVoicevoxCache()
	{
		try
		{
			VoicevoxService.ClearCache();
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "VoiceVoxキャッシュのクリア中に例外が発生しました");
		}
	}

	#region Update

	[ObservableProperty]
	public partial VersionInfo[]? VersionInfos { get; set; }

	public bool HasAvailableUpdate => VersionInfos is { Length: > 0 };

	[ObservableProperty]
	public partial bool UpdaterEnable { get; set; } = true;

	[ObservableProperty]
	public partial bool IsUpdating { get; set; }

	[ObservableProperty]
	public partial bool IsUpdateIndeterminate { get; set; }

	[ObservableProperty]
	public partial double UpdateProgress { get; set; }

	[ObservableProperty]
	public partial double UpdateProgressMax { get; set; }

	[ObservableProperty]
	public partial string UpdateState { get; set; } = "-";

	public void StartUpdater()
	{
		UpdaterEnable = false;
		IsUpdating = true;
		UpdateCheckService.StartUpdater()
			.ContinueWith(_ => UpdaterEnable = true).ConfigureAwait(false);
	}

	public void ForceStartUpdater()
	{
		UpdaterEnable = false;
		IsUpdating = true;
		UpdateCheckService.StartUpdater(forceUpdate: true)
			.ContinueWith(_ => UpdaterEnable = true).ConfigureAwait(false);
	}
	#endregion

	public async Task ResetMultiWindowPositions()
	{
		var result = await DialogHelper.ShowSettingWindowConfirmationDialogAsync(
			LocalizedExtension.Get("ResetMultiWindowTitle"),
			LocalizedExtension.Get("ResetMultiWindowConfirm"));

		if (!result)
			return;

		if (Config.MultiWindow.Enable)
			SubWindowService?.CloseAllSeriesWindows();

		Config.MultiWindow.SeriesWindows.Clear();
	}

	public async Task EditWindowTheme()
	{
		if (SubWindowService == null || KyoshinEewViewerApp.Selector == null)
			return;
		await SubWindowService.ShowDialogWindowThemeEditWindow(KyoshinEewViewerApp.Selector.SelectedWindowTheme);
	}
	public async Task EditIntensityTheme()
	{
		if (SubWindowService == null || KyoshinEewViewerApp.Selector == null)
			return;
		await SubWindowService.ShowDialogIntensityThemeEditWindow(KyoshinEewViewerApp.Selector.SelectedIntensityTheme);
	}

	[RelayCommand]
	private void RestartApplication()
		=> KyoshinEewViewerApp.RestartApplicationIfSupported();

	public bool IsLinux { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
	public bool IsWindows { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
	public bool IsMacOs { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
	public bool IsAndroid { get; } = OperatingSystem.IsAndroid();
	// トレイアイコンはデスクトップ (Windows/macOS/Linux) で利用できる
	public bool IsDesktop { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
	public bool IsLogDirectoryCustomizable { get; } = PlatformDirectories.IsLogDirectoryCustomizable;
	public bool IsUseCurrentDirectoryOptionAvailable { get; } = !RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !OperatingSystem.IsAndroid();

	public void OpenLogDirectory()
	{
		string logPath;
		if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
		{
			logPath = PlatformDirectories.Logs;
		}
		else if (Config.Logging.UseCurrentDirectory)
		{
			logPath = Path.IsPathFullyQualified(Config.Logging.Directory)
				? Config.Logging.Directory
				: Path.Combine(Environment.CurrentDirectory, Config.Logging.Directory);
		}
		else
		{
			logPath = Path.IsPathFullyQualified(Config.Logging.Directory)
				? Config.Logging.Directory
				: Path.Combine(PlatformDirectories.ApplicationData, Config.Logging.Directory);
		}

		try
		{
			UrlOpener.OpenUrl(logPath);
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "ログディレクトリを開けませんでした");
		}
	}

	public IRelayCommand RegistMapPosition { get; } = new RelayCommand(() => StrongReferenceMessenger.Default.Send(new RegistMapPositionRequested()));
	public IRelayCommand ResetMapPosition { get; }
	public IRelayCommand<string> OpenUrl { get; } = new RelayCommand<string>(url => { if (url != null) UrlOpener.OpenUrl(url); });

	public IAsyncRelayCommand<KyoshinEewViewerConfiguration.SoundConfig> OpenSoundFile { get; }

	#region debug
	public string CurrentDirectory => Environment.CurrentDirectory;
	private KyoshinMonitorSeries? DebugKyoshinMonitor => SeriesController.EnabledSeries.OfType<KyoshinMonitorSeries>().FirstOrDefault();
	private TsunamiSeries? DebugTsunamiSeries => SeriesController.EnabledSeries.OfType<TsunamiSeries>().FirstOrDefault();
	public bool IsKyoshinMonitorDebugAvailable => DebugKyoshinMonitor != null;
	public bool IsTsunamiDebugAvailable => DebugTsunamiSeries != null;
	public bool DebugEewSoundEnabled
	{
		get => DebugKyoshinMonitor?.DebugAlertSoundEnabled ?? false;
		set { if (DebugKyoshinMonitor is { } series) series.DebugAlertSoundEnabled = value; }
	}
	public bool DebugTsunamiSoundEnabled
	{
		get => DebugTsunamiSeries?.DebugAlertSoundEnabled ?? false;
		set { if (DebugTsunamiSeries is { } series) series.DebugAlertSoundEnabled = value; }
	}

	[ObservableProperty]
	public partial string DebugStationStatus { get; set; } = LocalizedExtension.Get("DebugStationReady");
	public string DebugStationCountText => string.Format(
		LocalizedExtension.Get("DebugStationCount"),
		DebugKyoshinMonitor?.DebugObservationPointCount ?? 0);
	public ObservableCollection<DebugObservationPointRow> DebugObservationPoints { get; } = [];
	public bool HasDebugObservationPoints => DebugObservationPoints.Count > 0;
	public bool HasSelectedDebugObservationPoint => SelectedDebugObservationPoint != null;
	[ObservableProperty]
	public partial DebugObservationPointRow? SelectedDebugObservationPoint { get; set; }

	public static Dictionary<int, string> DebugTsunamiAreaNames { get; } = CsvDictionary.AreaTsunami
		.Where(pair => pair.Key % 100 < 81)
		.OrderBy(pair => pair.Key)
		.ToDictionary(pair => pair.Key, pair => pair.Value);
	public static Dictionary<JmaIntensity, LocalizedValue> DebugIntensityNames { get; } = EewTrigger.ShindoNames
		.Where(pair => pair.Key is not (JmaIntensity.Unknown or JmaIntensity.Error))
		.ToDictionary(pair => pair.Key, pair => pair.Value);

	[ObservableProperty]
	public partial double DebugEewLatitude { get; set; } = 38.1033;
	[ObservableProperty]
	public partial double DebugEewLongitude { get; set; } = 142.86;
	[ObservableProperty]
	public partial int DebugEewDepth { get; set; } = 24;
	[ObservableProperty]
	public partial double DebugEewMagnitude { get; set; } = 7.3;
	[ObservableProperty]
	public partial JmaIntensity DebugEewIntensity { get; set; } = JmaIntensity.Int5Lower;

	[ObservableProperty]
	public partial double DebugStationLatitude { get; set; } = 38.1033;
	[ObservableProperty]
	public partial double DebugStationLongitude { get; set; } = 142.86;
	[ObservableProperty]
	public partial JmaIntensity DebugStationIntensity { get; set; } = JmaIntensity.Int3;

	[ObservableProperty]
	public partial int DebugTsunamiAreaCode { get; set; } = 220;

	[RelayCommand]
	private void DebugPublishEew() => DebugKyoshinMonitor?.DebugPublishEew(DebugEewLatitude, DebugEewLongitude, DebugEewDepth, DebugEewMagnitude, DebugEewIntensity);
	[RelayCommand]
	private void DebugUpgradeEewToWarning() => DebugKyoshinMonitor?.DebugUpgradeEewToWarning(DebugEewLatitude, DebugEewLongitude, DebugEewDepth, DebugEewMagnitude, DebugEewIntensity);
	[RelayCommand]
	private void DebugDowngradeEewToForecast() => DebugKyoshinMonitor?.DebugDowngradeEewToForecast();
	[RelayCommand]
	private void DebugIncreaseEewIntensity() => DebugKyoshinMonitor?.DebugChangeEewIntensity(1, DebugEewLatitude, DebugEewLongitude, DebugEewDepth, DebugEewMagnitude, DebugEewIntensity);
	[RelayCommand]
	private void DebugDecreaseEewIntensity() => DebugKyoshinMonitor?.DebugChangeEewIntensity(-1, DebugEewLatitude, DebugEewLongitude, DebugEewDepth, DebugEewMagnitude, DebugEewIntensity);
	[RelayCommand]
	private void DebugFinalizeEew() => DebugKyoshinMonitor?.DebugFinalizeEew();
	[RelayCommand]
	private void DebugCancelEew() => DebugKyoshinMonitor?.DebugCancelEew();
	[RelayCommand]
	private void DebugClearEew() => DebugKyoshinMonitor?.ClearDebugEew();
	[RelayCommand]
	private async Task DebugAddObservationPointAsync()
	{
		if (DebugKyoshinMonitor is not { } series)
			return;
		try
		{
			var added = await series.DebugAddObservationPointAsync(DebugStationLatitude, DebugStationLongitude, DebugStationIntensity);
			DebugStationStatus = LocalizedExtension.Get(added ? "DebugStationAdded" : "DebugStationUpdatedExisting");
			RefreshDebugObservationPoints();
			SelectedDebugObservationPoint = DebugObservationPoints
				.OrderBy(point => Math.Pow(point.Location.Latitude - DebugStationLatitude, 2) + Math.Pow(point.Location.Longitude - DebugStationLongitude, 2))
				.FirstOrDefault();
			OnPropertyChanged(nameof(DebugStationCountText));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "Could not add a debug observation point.");
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationOperationFailed"), ex.Message);
		}
	}
	[RelayCommand]
	private async Task DebugPopulateObservationPointsAsync()
	{
		if (DebugKyoshinMonitor is not { } series)
			return;
		try
		{
			var count = await series.DebugPopulateObservationPointsAsync(DebugEewLatitude, DebugEewLongitude);
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationPopulated"), count);
			RefreshDebugObservationPoints();
			OnPropertyChanged(nameof(DebugStationCountText));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "Could not populate debug observation points.");
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationOperationFailed"), ex.Message);
		}
	}
	[RelayCommand]
	private void DebugClearObservationPoints()
	{
		if (DebugKyoshinMonitor is not { } series)
			return;
		try
		{
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationCleared"), series.ClearDebugObservationPoints());
			RefreshDebugObservationPoints();
			OnPropertyChanged(nameof(DebugStationCountText));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "Could not clear debug observation points.");
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationOperationFailed"), ex.Message);
		}
	}
	[RelayCommand]
	private void DebugSetObservationHypocenter() => DebugKyoshinMonitor?.DebugSetObservationHypocenter(DebugEewLatitude, DebugEewLongitude, DebugEewDepth);
	[RelayCommand]
	private void DebugClearObservationHypocenter() => DebugKyoshinMonitor?.DebugClearObservationHypocenter();
	[RelayCommand]
	private void DebugUseEpicenterForObservationPoint()
	{
		DebugStationLatitude = DebugEewLatitude;
		DebugStationLongitude = DebugEewLongitude;
		DebugStationStatus = LocalizedExtension.Get("DebugStationCoordinatesCopied");
	}
	[RelayCommand]
	private void DebugUpdateObservationPoint()
	{
		if (DebugKyoshinMonitor is not { } series || SelectedDebugObservationPoint is not { } selected)
			return;
		try
		{
			var changed = series.DebugUpdateObservationPoint(
				selected.Code,
				DebugStationLatitude,
				DebugStationLongitude,
				DebugStationIntensity);
			DebugStationStatus = LocalizedExtension.Get(changed ? "DebugStationUpdated" : "DebugStationNotFound");
			RefreshDebugObservationPoints(selected.Code);
			OnPropertyChanged(nameof(DebugStationCountText));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "Could not change a debug observation point.");
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationOperationFailed"), ex.Message);
		}
	}
	[RelayCommand]
	private void DebugRemoveObservationPoint()
	{
		if (DebugKyoshinMonitor is not { } series || SelectedDebugObservationPoint is not { } selected)
			return;
		try
		{
			var removed = series.DebugRemoveObservationPoint(selected.Code);
			DebugStationStatus = LocalizedExtension.Get(removed ? "DebugStationRemoved" : "DebugStationNotFound");
			RefreshDebugObservationPoints();
			OnPropertyChanged(nameof(DebugStationCountText));
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "Could not remove a debug observation point.");
			DebugStationStatus = string.Format(LocalizedExtension.Get("DebugStationOperationFailed"), ex.Message);
		}
	}

	private void RefreshDebugObservationPoints(string? selectedCode = null)
	{
		var points = DebugKyoshinMonitor?.GetDebugObservationPoints() ?? [];
		DebugObservationPoints.Clear();
		foreach (var point in points)
			DebugObservationPoints.Add(new DebugObservationPointRow(point.Code, point.Name,
				$"{point.Location.Latitude:0.0000}, {point.Location.Longitude:0.0000} · {point.Intensity.ToShortString().Replace('*', '-')}",
				point.Location, point.Intensity));
		SelectedDebugObservationPoint = DebugObservationPoints.FirstOrDefault(point => point.Code == selectedCode)
			?? DebugObservationPoints.FirstOrDefault();
		OnPropertyChanged(nameof(HasDebugObservationPoints));
		OnPropertyChanged(nameof(DebugStationCountText));
	}

	partial void OnSelectedDebugObservationPointChanged(DebugObservationPointRow? value)
	{
		if (value == null)
		{
			OnPropertyChanged(nameof(HasSelectedDebugObservationPoint));
			return;
		}
		DebugStationLatitude = value.Location.Latitude;
		DebugStationLongitude = value.Location.Longitude;
		DebugStationIntensity = value.Intensity;
		OnPropertyChanged(nameof(HasSelectedDebugObservationPoint));
	}
	[RelayCommand]
	private void DebugPublishTsunamiForecast() => DebugTsunamiSeries?.DebugSetTsunamiArea(DebugTsunamiAreaCode, TsunamiLevel.Forecast);
	[RelayCommand]
	private void DebugPublishTsunamiAdvisory() => DebugTsunamiSeries?.DebugSetTsunamiArea(DebugTsunamiAreaCode, TsunamiLevel.Advisory);
	[RelayCommand]
	private void DebugPublishTsunamiWarning() => DebugTsunamiSeries?.DebugSetTsunamiArea(DebugTsunamiAreaCode, TsunamiLevel.Warning);
	[RelayCommand]
	private void DebugPublishTsunamiMajorWarning() => DebugTsunamiSeries?.DebugSetTsunamiArea(DebugTsunamiAreaCode, TsunamiLevel.MajorWarning);
	[RelayCommand]
	private void DebugClearTsunamiArea() => DebugTsunamiSeries?.DebugClearTsunamiArea(DebugTsunamiAreaCode);
	[RelayCommand]
	private void DebugCancelTsunami() => DebugTsunamiSeries?.DebugCancelTsunami();
	[RelayCommand]
	private void DebugClearTsunami() => DebugTsunamiSeries?.ClearDebugTsunami();

	[ObservableProperty]
	public partial string ReplayBasePath { get; set; } = "";

	[ObservableProperty]
	public partial DateTimeOffset ReplaySelectedDate { get; set; } = DateTimeOffset.Now;

	[ObservableProperty]
	public partial TimeSpan ReplaySelectedTime { get; set; }

	[ObservableProperty]
	public partial string JmaEqdbId { get; set; } = "20180618075834";
	public void ProcessJmaEqdbRequest()
		=> ProcessJmaEqdbRequested.Request(JmaEqdbId);

	[ObservableProperty]
	public partial string QzqsmHexString { get; set; } = "9AAF8DED25000325BA00DA4A0F5AAC5A8000000008000000200000136DCCFB40";

	public void ProcessDCReportRequest()
	{
		var lines = QzqsmHexString.Split('\n');
		foreach (var line in lines)
		{
			var trimmedLine = line.Trim();
			if (string.IsNullOrWhiteSpace(trimmedLine))
				continue;
			try
			{
				DCReport report;
				if (trimmedLine.StartsWith("$QZQSM"))
				{
					// NMEAセンテンスとしてパース
					report = DCReport.ParseFromNmea(trimmedLine);
				}
				else
				{
					// HEX文字列としてパース
					report = DCReport.Parse(Convert.FromHexString(trimmedLine.Length % 2 != 0 ? trimmedLine + "0" : trimmedLine));
				}
				ProcessManualDCReportRequested.Request(report);
			}
			catch (Exception ex)
			{
				Logger.LogError(ex, "デバッグ用DCレポートの解析中にエラーが発生しました");
				System.Diagnostics.Debug.WriteLine($"デバッグ用DCレポートの解析中にエラーが発生しました: {ex.Message}");
			}
		}
	}

	public void CrashApp()
		=> throw new ApplicationException("クラッシュボタンが押下されました。");
	#endregion
}

public record class SeriesViewModel(SeriesMeta Meta, KyoshinEewViewerConfiguration Config)
{
	public bool IsEnabled
	{
		get => Config.SeriesEnable.TryGetValue(Meta.Key, out var e) ? e : Meta.IsDefaultEnabled;
		set => Config.SeriesEnable[Meta.Key] = value;
	}
}

public sealed record DebugObservationPointRow(string Code, string Name, string DisplayText, KyoshinMonitorLib.Location Location, JmaIntensity Intensity);

public record class SoundConfigViewModel(SoundCategory Category, List<Sound> Sounds);
