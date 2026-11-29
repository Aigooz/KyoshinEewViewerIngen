using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Map.Layers;
using KyoshinEewViewer.Core.Models.Metrics;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.Qzss;
using KyoshinEewViewer.Series.Radar;
using KyoshinEewViewer.Series.Tsunami;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Services.Workflows.BuiltinTriggers;
using R3;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using KyoshinEewViewer.Series.ObservationPointEditor;
using KyoshinEewViewer.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace KyoshinEewViewer.ViewModels;

public partial class MainViewModel : ViewModelBase
{
	public string Title => LocalizedExtension.Get("MainWindowTitle");

	[ObservableProperty]
	public partial string Version { get; set; } = "?";

	[ObservableProperty]
	public partial double Scale { get; set; } = 1;

	[ObservableProperty]
	public partial double MaxMapNavigateZoom { get; set; } = 10;

	public SeriesController SeriesController { get; }

	private MapDisplayParameter _mapDisplayParameter;
	public MapDisplayParameter MapDisplayParameter
	{
		get => _mapDisplayParameter;
		set {
			if (_mapDisplayParameter == value)
				return;
			var paddingChanged = _mapDisplayParameter.Padding != value.Padding;
			SetProperty(ref _mapDisplayParameter, value);
			MapPadding = _mapDisplayParameter.Padding;
			LandBorderLayer.EmphasisMode = _mapDisplayParameter.BorderEmphasis;
			LandBorderLayer.LayerSets = LandLayer.LayerSets = _mapDisplayParameter.LayerSets ?? LandLayerSet.DefaultLayerSets;
			LandLayer.CustomColorMap = _mapDisplayParameter.CustomColorMap;
			UpdateMapLayers();

			// Paddingが変更された場合、MapControlのApplySize完了後にナビゲーションを再実行
			// MapControlはPadding変更時にDispatcher.UIThread.Post()でApplySizeを実行するため、
			// その後にナビゲーションを実行するためにネストしてPostする
			if (paddingChanged)
				Dispatcher.UIThread.Post(() =>
					Dispatcher.UIThread.Post(() => OnMapNavigationRequested(SelectedSeries?.MapNavigationRequest)));
		}
	}
	private IDisposable? MapDisplayParameterListener { get; set; }
	private IDisposable? MapNavigationRequestListener { get; set; }

	private static Thickness BasePadding { get; } = new(0, 0, 0, 0);
	[ObservableProperty]
	public partial Thickness MapPadding { get; set; } = BasePadding;

	[ObservableProperty]
	public partial FANavigationViewPaneDisplayMode NavigationViewPaneDisplayMode { get; set; } = FANavigationViewPaneDisplayMode.Left;

	[ObservableProperty]
	public partial double LeftBottomControlOpacity { get; set; } = 1;

	private LandLayer LandLayer { get; } = new();
	private LandBorderLayer LandBorderLayer { get; } = new();
	private GridLayer GridLayer { get; } = new();

	[ObservableProperty]
	public partial MapLayer[]? MapLayers { get; set; }

	private void UpdateMapLayers()
	{
		var layers = new List<MapLayer>();
		if (MapDisplayParameter.BackgroundLayers != null)
			layers.AddRange(MapDisplayParameter.BackgroundLayers);
		layers.Add(LandLayer);
		if (MapDisplayParameter.BaseLayers != null)
			layers.AddRange(MapDisplayParameter.BaseLayers);
		layers.Add(LandBorderLayer);
		if (MapDisplayParameter.OverlayLayers != null)
			layers.AddRange(MapDisplayParameter.OverlayLayers);
		if (Config.Map.ShowGrid)
			layers.Add(GridLayer);
		MapLayers = layers.ToArray();
	}

	private readonly object _switchSelectLocker = new();
	private readonly bool _deferSeriesDisplayControlCreation = OperatingSystem.IsAndroid();
	private readonly HashSet<SeriesBase> _createdDisplayControls = [];
	private SeriesBase? _selectedSeries;
	public SeriesBase? SelectedSeries
	{
		get => _selectedSeries;
		set {
			var oldSeries = _selectedSeries;
			// RaiseAndSetIfChanged は新値を返していたため「変化なし」の判定だった。SetProperty は変化したかを返す
			if (value == null || !SetProperty(ref _selectedSeries, value))
				return;
			Debug.WriteLine($"Series changed: {oldSeries?.GetType().Name} -> {_selectedSeries?.GetType().Name}");

			lock (_switchSelectLocker)
			{
				// デタッチ
				MapDisplayParameterListener?.Dispose();
				MapDisplayParameterListener = null;

				MapNavigationRequestListener?.Dispose();
				MapNavigationRequestListener = null;

				if (oldSeries != null)
					oldSeries.IsActivated = false;

				// アタッチ
				if (_selectedSeries != null)
				{
					_selectedSeries.IsActivated = true;

					MapDisplayParameterListener = _selectedSeries.ObservePropertyChanged(x => x.MapDisplayParameter).Subscribe(x => MapDisplayParameter = x);
					MapNavigationRequestListener = _selectedSeries.ObservePropertyChanged(x => x.MapNavigationRequest).Subscribe(OnMapNavigationRequested);
				}
				DisplayControl = _selectedSeries != null &&
					(!_deferSeriesDisplayControlCreation || _createdDisplayControls.Contains(_selectedSeries))
					? _selectedSeries.DisplayControl
					: null;
			}
		}
	}

	public void EnsureSelectedSeriesDisplayControl()
	{
		if (_selectedSeries == null || _createdDisplayControls.Contains(_selectedSeries))
			return;

		_selectedSeries.RecreateDisplayControl();
		_createdDisplayControls.Add(_selectedSeries);
		DisplayControl = _selectedSeries.DisplayControl;
	}

	[ObservableProperty]
	public partial Control? DisplayControl { get; set; }

	[ObservableProperty]
	public partial bool IsStandalone { get; set; }

	[ObservableProperty]
	public partial bool UpdateAvailable { get; set; }

	[ObservableProperty]
	public partial bool UpdateAvailableWithDelay { get; set; }

	public bool IsUpdateBadgeVisible => Config.Update.NotifyOnUpdateAvailable && UpdateAvailable;

	private NotificationService NotificationService { get; }
	private TelegramProvideService TelegramProvideService { get; }
	private WorkflowService WorkflowService { get; }
	private VoicevoxService VoicevoxService { get; }
	private ISubWindowsService? SubWindowsService { get; }

	private readonly HashSet<string> _separatedSeriesKeys = [];
	private readonly SemaphoreSlim _initializationLock = new(1, 1);
	private bool _initializationStarted;
	private bool _isInitialized;
	private Exception? _initializationException;
	public bool IsInitialized => _isInitialized;

	private FrameRenderMetrics? _latestMetrics;
	public FrameRenderMetrics? LatestMetrics
	{
		get => _latestMetrics;
		set {
			SetProperty(ref _latestMetrics, value);
			// メトリクスが更新されたことをイベントで通知
			if (value != null)
				StrongReferenceMessenger.Default.Send(new MetricsUpdated { Metrics = value });
		}
	}

	[ObservableProperty]
	public partial bool IsMetricsEnabled { get; set; }

	private Rect _bounds;
	public Rect Bounds
	{
		get => _bounds;
		set {
			_bounds = value;
			if (Config.Map.KeepRegion)
				StrongReferenceMessenger.Default.Send(SelectedSeries?.MapNavigationRequest ?? new MapNavigationRequest(null));
		}
	}

	public KyoshinEewViewerConfiguration Config { get; }

	public MainViewModel(
		SeriesController? seriesController,
		KyoshinEewViewerConfiguration config,
		UpdateCheckService updateCheckService,
		NotificationService notifyService,
		TelegramProvideService telegramProvideService,
		WorkflowService workflowService,
		VoicevoxService voicevoxService,
		ISubWindowsService? subWindowsService = null,
		bool deferHeavyInitialization = false)
	{
		Config = config;
		LocalizationCulture.LanguageChanged += OnLanguageChanged;

		Version = Utils.Version;
		SeriesController = seriesController ?? throw new ArgumentNullException(nameof(seriesController));

		NotificationService = notifyService;
		TelegramProvideService = telegramProvideService;
		WorkflowService = workflowService;
		VoicevoxService = voicevoxService;
		SubWindowsService = subWindowsService;

		if (Design.IsDesignMode)
		{
			UpdateAvailable = true;
			return;
		}
		Config.ObservePropertyChanged(x => x.WindowScale).Subscribe(x => Scale = x);

		Config.Map.ObservePropertyChanged(x => x.MaxNavigateZoom).Subscribe(x => MaxMapNavigateZoom = x);
		MaxMapNavigateZoom = Config.Map.MaxNavigateZoom;

		Config.Map.ObservePropertyChanged(x => x.ShowGrid).Subscribe(x => UpdateMapLayers());

		updateCheckService.Updated += x =>
		{
			var hasUpdate = !IsStandalone && (x?.Any() ?? false);
			UpdateAvailable = hasUpdate;
			OnPropertyChanged(nameof(IsUpdateBadgeVisible));
			UpdateAvailableWithDelay = hasUpdate && Config.Update.NotifyOnUpdateAvailable;
		};
		Config.Update.ObservePropertyChanged(x => x.NotifyOnUpdateAvailable).Subscribe(enabled =>
		{
			OnPropertyChanged(nameof(IsUpdateBadgeVisible));
			UpdateAvailableWithDelay = enabled && UpdateAvailable;
		});
		updateCheckService.StartUpdateCheckTask();

		StrongReferenceMessenger.Default.Register<ApplicationClosing>(this, (_, _) =>
		{
			foreach (var s in SeriesController.EnabledSeries)
				s.Dispose();
		});

		// メトリクス有効化状態の変更をリッスン
		StrongReferenceMessenger.Default.Register<MetricsEnabledChanged>(this,
			(_, msg) => IsMetricsEnabled = msg.IsEnabled);

		// Seriesウィンドウ分離イベントをリッスン
		if (SubWindowsService != null)
		{
			SubWindowsService.SeriesWindowOpened += series =>
			{
				_separatedSeriesKeys.Add(series.Meta.Key);
				series.IsSeparated = true;

				// 分離されたSeriesが選択中だった場合、別のSeriesを選択
				if (SelectedSeries == series)
				{
					var next = SeriesController.EnabledSeries
						.FirstOrDefault(s => !_separatedSeriesKeys.Contains(s.Meta.Key));
					SelectedSeries = next;
				}
			};

			SubWindowsService.SeriesWindowClosed += series =>
			{
				_separatedSeriesKeys.Remove(series.Meta.Key);
				series.IsSeparated = false;

				// コントロールを再作成
				series.RecreateDisplayControl();

				// メインウィンドウに戻す
				if (SelectedSeries == null)
					SelectedSeries = series;
				else if (SelectedSeries == series)
				{
					// 既に選択されている場合はDisplayControlを更新
					DisplayControl = series.DisplayControl;
				}
			};

			// マルチウィンドウ機能が無効になったときにすべてのサブウィンドウを閉じる
			Config.MultiWindow.ObservePropertyChanged(x => x.Enable)
				.Where(x => !x)
				.Subscribe(_ => SubWindowsService.CloseAllSeriesWindows());
		}

		MapDisplayParameter = new();
		UpdateMapLayers();

		if (!deferHeavyInitialization)
			InitializeCoreAsync(null, CancellationToken.None, allowYields: false)
				.GetAwaiter()
				.GetResult();
	}

	public async Task InitializeAsync(
		IProgress<string>? progress = null,
		CancellationToken cancellationToken = default)
	{
		if (_isInitialized)
			return;
		if (_initializationException is { } failed)
			throw new InvalidOperationException("Application initialization previously failed.", failed);

		await _initializationLock.WaitAsync(cancellationToken);
		try
		{
			if (_isInitialized)
				return;
			await InitializeCoreAsync(progress, cancellationToken, allowYields: true);
		}
		catch (Exception ex)
		{
			_initializationException = ex;
			throw;
		}
		finally
		{
			_initializationLock.Release();
		}
	}

	private async Task InitializeCoreAsync(
		IProgress<string>? progress,
		CancellationToken cancellationToken,
		bool allowYields)
	{
		if (_initializationStarted)
			return;
		_initializationStarted = true;

		ReportInitializationProgress(progress, LocalizedExtension.Get("MobileStartupPreparing"));
		NotificationService.Initialize();
		await YieldStartupTurnAsync(allowYields, cancellationToken);

		SeriesController.RegisterSeries(KyoshinMonitorSeries.MetaData);
		SeriesController.RegisterSeries(EarthquakeSeries.MetaData);
		SeriesController.RegisterSeries(TsunamiSeries.MetaData);
		SeriesController.RegisterSeries(RadarSeries.MetaData);
		SeriesController.RegisterSeries(QzssSeries.MetaData);

#if DEBUG
		SeriesController.RegisterSeries(Series.Typhoon.TyphoonSeries.MetaData);
		SeriesController.RegisterSeries(Series.Lightning.LightningSeries.MetaData);
		SeriesController.RegisterSeries(Series.ShakeDetectionVerifier.ShakeDetectionVerifierSeries.MetaData);
#endif
		SeriesController.RegisterSeries(ObservationPointEditorSeries.MetaData);

		if (StartupOptions.Current?.StandaloneSeriesName is { } ssn && TryGetStandaloneSeries(ssn, out var sSeries))
		{
			LeftBottomControlOpacity = 0;
			SeriesController.EnabledSeries.Add(sSeries);

			IsStandalone = true;
			SelectedSeries = sSeries;
			NavigationViewPaneDisplayMode = FANavigationViewPaneDisplayMode.LeftMinimal;
		}
		else
		{
			var enabledSeries = SeriesController.AllSeries
				.Where(s => Config.SeriesEnable.TryGetValue(s.Key, out var enabled) ? enabled : s.IsDefaultEnabled)
				.ToArray();
			foreach (var meta in enabledSeries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				ReportInitializationProgress(
					progress,
					string.Format(LocalizedExtension.Get("MobileStartupLoadingSeries"), meta.LocalizedName));
				await YieldStartupTurnAsync(allowYields, cancellationToken);

				var series = await ResolveSeriesAsync(meta, allowYields, cancellationToken).ConfigureAwait(true);
				series.Initialize();
				if (!_deferSeriesDisplayControlCreation)
					series.RecreateDisplayControl();
				SeriesController.EnabledSeries.Add(series);
			}

			if (Config.SelectedTabName != null &&
				SeriesController.EnabledSeries.FirstOrDefault(s => s.Meta.Key == Config.SelectedTabName) is { } selectedByConfig)
				SelectedSeries = selectedByConfig;
			else
				SelectedSeries = SeriesController.EnabledSeries.FirstOrDefault();

			StrongReferenceMessenger.Default.Register<ActiveRequest>(this, (_, request) =>
			{
				if (request.Series == SelectedSeries)
					return;

				if (_separatedSeriesKeys.Contains(request.Series.Meta.Key))
				{
					if (Config.MultiWindow.FocusSubWindowOnActiveRequest)
						Dispatcher.UIThread.Post(() => SubWindowsService?.ShowSeriesWindow(request.Series));
					return;
				}

				Dispatcher.UIThread.Post(() => SelectedSeries = request.Series);
			});
		}

		ReportInitializationProgress(progress, LocalizedExtension.Get("MobileStartupPreparingServices"));
		WorkflowService.LoadWorkflows();
		_ = TelegramProvideService.StartAsync();
		if (Config.Voicevox.Enabled)
			_ = VoicevoxService.GetSpeakers();

		_isInitialized = true;
		_ = InitializeMapAndStartupWorkflowAsync();
		await YieldStartupTurnAsync(allowYields, cancellationToken);
	}

	private static void ReportInitializationProgress(IProgress<string>? progress, string message)
		=> progress?.Report(message);

	private static Task YieldStartupTurnAsync(bool allowYields, CancellationToken cancellationToken)
		=> allowYields
			? Task.Delay(20, cancellationToken)
			: Task.CompletedTask;

	private static Task<SeriesBase> ResolveSeriesAsync(
		SeriesMeta meta,
		bool allowYields,
		CancellationToken cancellationToken)
	{
		if (!allowYields)
			return Task.FromResult(
				ServiceLocator.Current.GetService(meta.Type) as SeriesBase
				?? throw new InvalidOperationException($"{meta.Key} の初期化に失敗しました"));

		// Series constructors are deliberately kept off the Android UI thread. Control
		// creation remains deferred to EnsureSelectedSeriesDisplayControl on the dispatcher.
		return Task.Run(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			return ServiceLocator.Current.GetService(meta.Type) as SeriesBase
				?? throw new InvalidOperationException($"{meta.Key} の初期化に失敗しました");
		}, cancellationToken);
	}

	private async Task InitializeMapAndStartupWorkflowAsync()
	{
		try
		{
			var mapData = await Task.Run(MapData.LoadDefaultMap);
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				LandBorderLayer.Map = LandLayer.Map = mapData;
				StrongReferenceMessenger.Default.Send(new MapLoaded(mapData));
				UpdateMapLayers();
			});
			await Task.Delay(500);
			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				OnMapNavigationRequested(SelectedSeries?.MapNavigationRequest ?? new MapNavigationRequest(null));
				RestoreSeparatedSeriesWindows();
			});
			WorkflowService.PublishEvent(new ApplicationStartupEvent());
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Map and startup workflow initialization failed: {ex}");
		}
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
		=> OnPropertyChanged(nameof(Title));

	private void OnMapNavigationRequested(MapNavigationRequest? e)
		=> StrongReferenceMessenger.Default.Send(e ?? new MapNavigationRequest(null));

	private bool TryGetStandaloneSeries(string name, out SeriesBase series)
	{
		var meta = SeriesController.AllSeries.FirstOrDefault(s => s.Key == name);
		if (meta == null)
		{
			series = null!;
			return false;
		}
		if (ServiceLocator.Current.GetService(meta.Type) is not SeriesBase s)
		{
			series = null!;
			return false;
		}
		s.Initialize();
		s.RecreateDisplayControl();
		series = s;
		return true;
	}

	public void ToggleMute()
		=> Config.Audio.IsMuted = !Config.Audio.IsMuted;

	public void ShowSettingWindow()
		=> StrongReferenceMessenger.Default.Send(new ShowSettingWindowRequested());

	public void DismissUpdateNotification()
		=> UpdateAvailableWithDelay = false;

	public void ShowDebugWindow()
		=> StrongReferenceMessenger.Default.Send(new DebugWindowOpenRequested());

	public void SeparateSeries(object? parameter)
	{
		if (parameter is not SeriesBase series)
			return;
		SubWindowsService?.ShowSeriesWindow(series);
	}

	private void RestoreSeparatedSeriesWindows()
	{
		// マルチウィンドウ機能が無効の場合は復元しない
		if (!Config.MultiWindow.Enable || SubWindowsService == null)
			return;

		Dispatcher.UIThread.Post(() =>
		{
			foreach (var pair in Config.MultiWindow.SeriesWindows.ToArray())
			{
				if (!pair.Value.IsOpen)
					continue;

				var series = SeriesController.EnabledSeries.FirstOrDefault(s => s.Meta.Key == pair.Key);
				if (series != null)
				{
					SubWindowsService.ShowSeriesWindow(series);
				}
			}
		});
	}
}
