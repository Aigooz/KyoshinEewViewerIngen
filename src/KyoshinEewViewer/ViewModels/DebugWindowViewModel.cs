using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.Core.Models.Metrics;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Earthquake.Services;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Events;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Map.Layers;
using KyoshinMonitorLib;
using MapLocation = KyoshinMonitorLib.Location;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;

namespace KyoshinEewViewer.ViewModels;

public partial class DebugWindowViewModel : ViewModelBase, IDisposable
{
	public string Title => LocalizedExtension.Get("DebugWindowTitle");
	public string SimulationWindowTitle => LocalizedExtension.Get("DebugInteractiveSimulationTitle");

	public KyoshinEewViewerConfiguration Config { get; }

	private bool _isActive;
	private FrameRenderMetrics? _latestFrameMetrics;
	private readonly InMemoryLoggerProvider? _loggerProvider;
	private readonly DispatcherTimer _httpMetricsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
	private readonly DispatcherTimer _simulationDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
	private readonly DispatcherTimer _simulationPlaybackTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
	private readonly LandLayer _simulationLandLayer = new();
	private readonly InteractiveEarthquakeSimulationLayer _simulationLayer = new();
	private MapData? _mapData;
	private EarthquakeSimulationResult? _simulationResult;
	private DateTime _simulationOriginTime;
	private DateTime _lastSimulationPlaybackTick;
	private double _simulationZoom = 5.5;
	private MapLocation _simulationCenter = new(38.3f, 142.4f);
	private bool _simulationViewportInitialized;
	private int _selectedTabIndex;

	public MapLayer[] SimulationMapLayers => [_simulationLandLayer, _simulationLayer];
	public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
	public double SimulationZoom { get => _simulationZoom; set => SetProperty(ref _simulationZoom, value); }
	public MapLocation SimulationCenter { get => _simulationCenter; set => SetProperty(ref _simulationCenter, value); }

	[ObservableProperty]
	public partial HttpMetricsSnapshot HttpMetrics { get; set; } = new();

	[ObservableProperty]
	public partial HttpTimingRow[] HttpTimings { get; set; } = [];

	public bool HttpConnectionEventsSupported => !AppContext.TryGetSwitch("System.Diagnostics.Tracing.EventSource.IsSupported", out var supported) || supported;

	[ObservableProperty]
	public partial ObservableCollection<LayerMetricsViewModel> LayerMetrics { get; set; } = [];

	[ObservableProperty]
	public partial string TotalFrameTime { get; set; } = "-";

	[ObservableProperty]
	public partial string Zoom { get; set; } = "-";

	[ObservableProperty]
	public partial string IsNavigating { get; set; } = "-";

	[ObservableProperty]
	public partial string Timestamp { get; set; } = "-";

	[ObservableProperty]
	public partial ObservableCollection<LogEntryViewModel> LogEntries { get; set; } = [];

	[ObservableProperty]
	public partial bool AutoScroll { get; set; } = true;

	[ObservableProperty]
	public partial bool ScrollToEnd { get; set; }

	[ObservableProperty]
	public partial string SimulationLatitude { get; set; } = "38.3";
	[ObservableProperty]
	public partial string SimulationLongitude { get; set; } = "142.4";
	[ObservableProperty]
	public partial string SimulationMagnitude { get; set; } = "8.0";
	[ObservableProperty]
	public partial string SimulationDepth { get; set; } = "25";
	[ObservableProperty]
	public partial string SimulationOriginTime { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
	[ObservableProperty]
	public partial bool SimulationOffshoreReverseFault { get; set; } = true;
	[ObservableProperty]
	public partial string SimulationError { get; set; } = string.Empty;
	[ObservableProperty]
	public partial string SimulationMetadata { get; set; } = string.Empty;
	[ObservableProperty]
	public partial string SimulationRupture { get; set; } = string.Empty;
	[ObservableProperty]
	public partial string SimulationTsunamiMessage { get; set; } = string.Empty;
	[ObservableProperty]
	public partial string SimulationTsunamiLevel { get; set; } = "无";
	[ObservableProperty]
	public partial double SimulationSeconds { get; set; }
	[ObservableProperty]
	public partial double SimulationDurationSeconds { get; set; } = 120;
	[ObservableProperty]
	public partial double SimulationSpeed { get; set; } = 10;
	[ObservableProperty]
	public partial string SimulationTimeText { get; set; } = "T+00:00";
	[ObservableProperty]
	public partial bool IsSimulationPlaying { get; set; }
	[ObservableProperty]
	public partial ObservableCollection<SimulationContourRow> SimulationContours { get; set; } = [];
	[ObservableProperty]
	public partial ObservableCollection<SimulationSiteRow> SimulationSites { get; set; } = [];

	public DebugWindowViewModel(KyoshinEewViewerConfiguration config, InMemoryLoggerProvider? loggerProvider = null)
	{
		Config = config;
		_simulationLayer.EpicenterSelected += OnSimulationEpicenterSelected;
		_simulationDebounceTimer.Tick += OnSimulationDebounceTick;
		_simulationPlaybackTimer.Tick += OnSimulationPlaybackTick;
		_loggerProvider = loggerProvider ?? ServiceLocator.Current.GetService<InMemoryLoggerProvider>();
		_httpMetricsTimer.Tick += (_, _) => RefreshHttpMetrics();
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		StrongReferenceMessenger.Default.Register<MapLoaded>(this, (_, message) =>
		{
			_mapData = message.Data;
			_simulationLandLayer.Map = _mapData;
			Dispatcher.UIThread.Post(CalculateSimulation);
		});
		if (MapData.CachedMap is { } cachedMap)
		{
			_mapData = cachedMap;
			_simulationLandLayer.Map = cachedMap;
		}

		// メトリクス更新イベントをサブスクライブ (UI スレッドへマーシャリングする)
		StrongReferenceMessenger.Default.Register<MetricsUpdated>(this,
			(_, msg) => Dispatcher.UIThread.Post(() => UpdateMetrics(msg.Metrics)));

		// ログ追加イベントをサブスクライブ (UI スレッドへマーシャリングする)
		StrongReferenceMessenger.Default.Register<LogEntryAdded>(this,
			(_, msg) => Dispatcher.UIThread.Post(() => AddLogEntry(msg.Entry)));

		// 初回ログ読み込み
		LoadInitialLogs();

		// ウィンドウがアクティブになったらメトリクス収集を有効化
		Activate();
		CalculateSimulation();
	}

	[RelayCommand]
	private void CalculateSimulation()
	{
		_simulationDebounceTimer.Stop();
		if (!double.TryParse(SimulationLatitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
			!double.TryParse(SimulationLongitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ||
			!double.TryParse(SimulationMagnitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var magnitude) ||
			!double.TryParse(SimulationDepth, NumberStyles.Float, CultureInfo.InvariantCulture, out var depth) ||
			!DateTime.TryParseExact(SimulationOriginTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var originTime))
		{
			SimulationError = "请输入有效参数；发震时刻格式为 yyyy-MM-dd HH:mm:ss。";
			return;
		}

		try
		{
			var epicenterOnLand = _mapData?.IsLandLocation(lat, lon);
			var result = InteractiveEarthquakeSimulator.Calculate(lat, lon, magnitude, depth, SimulationOffshoreReverseFault, epicenterOnLand);
			StopSimulationPlayback();
			_simulationResult = result;
			_simulationOriginTime = originTime;
			SimulationSeconds = 0;
			SimulationDurationSeconds = GetSimulationDuration(result);
			_simulationLayer.Update(lat, lon, depth, result, SimulationSeconds);
			if (!_simulationViewportInitialized)
			{
				SimulationCenter = new MapLocation((float)lat, (float)lon);
				var largestRadius = result.Contours.Max(c => c.RadiusKm);
				SimulationZoom = Math.Clamp(10.5 - Math.Log2(Math.Max(50, largestRadius) / 250), 4, 8.5);
				_simulationViewportInitialized = true;
			}
			OnPropertyChanged(nameof(SimulationMapLayers));
			SimulationError = string.Empty;
			SimulationMetadata = $"震中 {lat:F3}, {lon:F3}（{result.EpicenterType}）  |  矩震级 M {magnitude:F1}  |  深度 {depth:F0} km  |  发震 {originTime:yyyy-MM-dd HH:mm:ss}";
			SimulationRupture = $"Wells–Coppersmith 经验破裂尺度：长 {result.RuptureLengthKm:F1} km × 宽 {result.RuptureWidthKm:F1} km；震度圈按破裂中心近似";
			SimulationTsunamiMessage = result.TsunamiMessage;
			SimulationTsunamiLevel = result.TsunamiLevel;
			SimulationContours = new(result.Contours.Select(c => new SimulationContourRow($"MMI {c.Intensity:0.#}", $"{c.RadiusKm:N0} km")));
			UpdateSimulationPlaybackDisplay();
		}
		catch (ArgumentOutOfRangeException)
		{
			SimulationError = "参数范围：纬度 -90 至 90，经度 -180 至 180，震级 0 至 10，深度 0 至 700 km。";
		}
	}

	[RelayCommand]
	private void PlaySimulation()
	{
		if (_simulationResult is null || IsSimulationPlaying)
			return;
		if (SimulationSeconds >= SimulationDurationSeconds)
			SimulationSeconds = 0;
		_lastSimulationPlaybackTick = DateTime.UtcNow;
		IsSimulationPlaying = true;
		_simulationPlaybackTimer.Start();
	}

	[RelayCommand]
	private void PauseSimulation() => StopSimulationPlayback();

	[RelayCommand]
	private void RestartSimulation()
	{
		StopSimulationPlayback();
		SimulationSeconds = 0;
	}

	private void OnSimulationPlaybackTick(object? sender, EventArgs e)
	{
		var now = DateTime.UtcNow;
		var elapsed = (now - _lastSimulationPlaybackTick).TotalSeconds;
		_lastSimulationPlaybackTick = now;
		SimulationSeconds = Math.Min(SimulationDurationSeconds, SimulationSeconds + elapsed * SimulationSpeed);
		if (SimulationSeconds >= SimulationDurationSeconds)
			StopSimulationPlayback();
	}

	private void StopSimulationPlayback()
	{
		_simulationPlaybackTimer.Stop();
		IsSimulationPlaying = false;
	}

	private static double GetSimulationDuration(EarthquakeSimulationResult result)
	{
		var lastArrival = result.Sites
			.SelectMany(site => new[] { site.SArrival.TotalSeconds, site.TsunamiArrival?.TotalSeconds ?? 0 })
			.DefaultIfEmpty(0)
			.Max();
		return Math.Clamp(Math.Ceiling(lastArrival + 30), 120, 36 * 60 * 60);
	}

	private void UpdateSimulationPlaybackDisplay()
	{
		var elapsed = TimeSpan.FromSeconds(SimulationSeconds);
		SimulationTimeText = $"T+{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}  |  {_simulationOriginTime.Add(elapsed):yyyy-MM-dd HH:mm:ss}";
		_simulationLayer.SetElapsedSeconds(SimulationSeconds);
		if (_simulationResult is not { } result)
			return;

		SimulationSites = new(result.Sites.OrderByDescending(s => s.Intensity).Select(site =>
		{
			var tsunamiArrived = site.TsunamiArrival is { } tsunamiTime && SimulationSeconds >= tsunamiTime.TotalSeconds;
			var sArrived = SimulationSeconds >= site.SArrival.TotalSeconds;
			var pArrived = SimulationSeconds >= site.PArrival.TotalSeconds;
			var status = tsunamiArrived ? $"海啸已到达 · {site.WaveHeightMeters:F2} m" : sArrived ? $"S 波已到达 · MMI {site.Intensity:F1}" : pArrived ? "P 波已到达" : "波尚未到达";
			return new SimulationSiteRow(
				site.Name, $"{site.DistanceKm:N0} km", site.Intensity is { } intensity ? $"{intensity:F1}" : "—",
				$"T+{site.PArrival.TotalMinutes:F1}分 / {_simulationOriginTime.Add(site.PArrival):HH:mm:ss}", $"T+{site.SArrival.TotalMinutes:F1}分 / {_simulationOriginTime.Add(site.SArrival):HH:mm:ss}",
				site.TsunamiArrival is { } arrival ? $"T+{arrival.TotalMinutes:F0}分 / {_simulationOriginTime.Add(arrival):HH:mm}" : "—",
				site.WaveHeightMeters is { } height ? $"{height:F2} m" : "—", site.TsunamiLevel, status);
		}));
	}

	/// <summary>
	/// 初回ログ読み込み
	/// </summary>
	private void LoadInitialLogs()
	{
		if (_loggerProvider == null)
			return;

		var logs = _loggerProvider.GetLogs();
		foreach (var log in logs)
		{
			AddLogEntry(log);
		}
	}

	/// <summary>
	/// ログをクリア
	/// </summary>
	public void ClearLogs()
	{
		_loggerProvider?.Clear();
		LogEntries.Clear();
	}

	/// <summary>
	/// 地図画像を保存する
	/// </summary>
	public async Task SaveMapImageAsync()
	{
		if (KyoshinEewViewerApp.TopLevelControl is not Window window)
			return;

		var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = LocalizedExtension.Get("DebugSaveMapImage"),
			DefaultExtension = "skp",
			SuggestedFileName = $"map_{DateTime.Now:yyyyMMdd_HHmmss}.skp",
			FileTypeChoices =
			[
				new FilePickerFileType(LocalizedExtension.Get("DebugMapImageFileTypeSkPicture")) { Patterns = ["*.skp"] },
				new FilePickerFileType(LocalizedExtension.Get("DebugMapImageFileTypePng")) { Patterns = ["*.png"] },
				new FilePickerFileType(LocalizedExtension.Get("DebugMapImageFileTypeJpeg")) { Patterns = ["*.jpg", "*.jpeg"] },
				new FilePickerFileType(LocalizedExtension.Get("DebugMapImageFileTypeWebp")) { Patterns = ["*.webp"] }
			]
		});

		if (file is null)
			return;

		StrongReferenceMessenger.Default.Send(new MapImageSaveRequested { TargetPath = file.Path.LocalPath });
	}

	/// <summary>
	/// メトリクス収集を有効化
	/// </summary>
	public void Activate()
	{
		if (_isActive) return;
		_isActive = true;
		RefreshHttpMetrics();
		_httpMetricsTimer.Start();
		StrongReferenceMessenger.Default.Send(new MetricsEnabledChanged { IsEnabled = true });
	}

	/// <summary>
	/// メトリクス収集を無効化
	/// </summary>
	public void Deactivate()
	{
		if (!_isActive) return;
		_isActive = false;
		_httpMetricsTimer.Stop();
		StrongReferenceMessenger.Default.Send(new MetricsEnabledChanged { IsEnabled = false });
	}

	public void Dispose()
	{
		Deactivate();
		_simulationDebounceTimer.Stop();
		StopSimulationPlayback();
		_simulationDebounceTimer.Tick -= OnSimulationDebounceTick;
		_simulationPlaybackTimer.Tick -= OnSimulationPlaybackTick;
		_simulationLayer.EpicenterSelected -= OnSimulationEpicenterSelected;
		LocalizationCulture.LanguageChanged -= OnLanguageChanged;
		StrongReferenceMessenger.Default.UnregisterAll(this);
		_simulationLandLayer.Map = null;
		GC.SuppressFinalize(this);
	}

	private void OnSimulationEpicenterSelected(double latitude, double longitude)
	{
		SimulationLatitude = latitude.ToString("F3", CultureInfo.InvariantCulture);
		SimulationLongitude = longitude.ToString("F3", CultureInfo.InvariantCulture);
		CalculateSimulation();
	}

	partial void OnSimulationLatitudeChanged(string value) => ScheduleSimulation();
	partial void OnSimulationLongitudeChanged(string value) => ScheduleSimulation();
	partial void OnSimulationMagnitudeChanged(string value) => ScheduleSimulation();
	partial void OnSimulationDepthChanged(string value) => ScheduleSimulation();
	partial void OnSimulationOriginTimeChanged(string value) => ScheduleSimulation();
	partial void OnSimulationOffshoreReverseFaultChanged(bool value) => ScheduleSimulation();

	private void ScheduleSimulation()
	{
		_simulationDebounceTimer.Stop();
		_simulationDebounceTimer.Start();
	}

	private void OnSimulationDebounceTick(object? sender, EventArgs e)
	{
		_simulationDebounceTimer.Stop();
		CalculateSimulation();
	}

	partial void OnSimulationSecondsChanged(double value)
	{
		if (value < 0)
			SimulationSeconds = 0;
		else if (value > SimulationDurationSeconds)
			SimulationSeconds = SimulationDurationSeconds;
		else
			UpdateSimulationPlaybackDisplay();
	}

	partial void OnSimulationSpeedChanged(double value)
	{
		if (value < 1)
			SimulationSpeed = 1;
	}

	/// <summary>
	/// ログエントリを追加
	/// </summary>
	private void AddLogEntry(LogEntry log)
	{
		LogEntries.Add(new LogEntryViewModel
		{
			Timestamp = log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
			LogLevel = log.LogLevel.ToString(),
			Category = GetShortCategoryName(log.CategoryName),
			Message = log.Message,
			Exception = log.Exception?.ToString()
		});

		// 最大1000件に制限
		while (LogEntries.Count > 1000)
			LogEntries.RemoveAt(0);

		// 自動スクロールが有効な場合、スクロールをトリガー
		if (AutoScroll)
			TriggerScrollToEnd();
	}

	/// <summary>
	/// スクロールを最下部にトリガー
	/// </summary>
	private void TriggerScrollToEnd()
	{
		// トグルしてバインディングをトリガー
		ScrollToEnd = false;
		ScrollToEnd = true;
	}

	private static string GetShortCategoryName(string categoryName)
	{
		// 最後のドット以降のみを取得
		var lastDot = categoryName.LastIndexOf('.');
		return lastDot >= 0 ? categoryName[(lastDot + 1)..] : categoryName;
	}

	private void UpdateMetrics(FrameRenderMetrics? latest)
	{
		_latestFrameMetrics = latest;
		RefreshFrameMetrics();
	}

	private void RefreshFrameMetrics()
	{
		var latest = _latestFrameMetrics;
		if (latest == null)
		{
			TotalFrameTime = "-";
			Zoom = "-";
			IsNavigating = "-";
			Timestamp = "-";
			LayerMetrics.Clear();
			return;
		}

		TotalFrameTime = $"{latest.TotalFrameTime.TotalMilliseconds:F2} ms";
		Zoom = $"{latest.Zoom:F2}";
		IsNavigating = LocalizedExtension.Get(latest.IsNavigating ? "DebugYes" : "DebugNo");
		Timestamp = latest.Timestamp.ToString("yyyy/MM/dd HH:mm:ss");

		LayerMetrics.Clear();
		foreach (var layer in latest.LayerMetrics)
		{
			var vm = new LayerMetricsViewModel
			{
				LayerName = layer.LayerName,
				RenderTime = $"{layer.RenderTime.TotalMilliseconds:F2} ms",
				RenderInfo = layer.RenderInfo != null
					? string.Join(", ", layer.RenderInfo.Select(kv => $"{kv.Key}: {kv.Value}"))
					: "-"
			};
			LayerMetrics.Add(vm);
		}
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		RefreshFrameMetrics();
		RefreshHttpMetrics();
	}

	private void RefreshHttpMetrics()
	{
		HttpMetrics = KyoshinMonitorWatchService.GetHttpMetrics();
		HttpTimings =
		[
			new(LocalizedExtension.Get("DebugTimingOverall"), HttpMetrics.RequestTime),
			new(LocalizedExtension.Get("DebugTimingQueue"), HttpMetrics.QueueTime),
			new(LocalizedExtension.Get("DebugTimingResponseWait"), HttpMetrics.ResponseWaitTime),
			new(LocalizedExtension.Get("DebugTimingBody"), HttpMetrics.BodyTime),
			new(LocalizedExtension.Get("DebugTimingTcp"), HttpMetrics.TcpConnectTime),
		];
	}
}

public sealed record HttpTimingRow(string Name, HttpTimingMetrics Timing);
public sealed record SimulationContourRow(string Name, string Radius);
public sealed record SimulationSiteRow(string Name, string Distance, string Intensity, string PArrival, string SArrival, string TsunamiArrival, string WaveHeight, string TsunamiLevel, string Status);

public partial class LayerMetricsViewModel : ObservableObject
{
	[ObservableProperty]
	public partial string LayerName { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string RenderTime { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string RenderInfo { get; set; } = string.Empty;
}

public partial class LogEntryViewModel : ObservableObject
{
	[ObservableProperty]
	public partial string Timestamp { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string LogLevel { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string Category { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string Message { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string? Exception { get; set; }
}
