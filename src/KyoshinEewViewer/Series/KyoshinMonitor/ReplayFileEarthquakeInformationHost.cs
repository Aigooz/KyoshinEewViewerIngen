using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.Tsunami;
using KyoshinEewViewer.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.CustomControl;
using SkiaSharp;
using KyoshinEewViewer.JmaXmlParser;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinMonitorLib;
using KyoshinMonitorLib.UrlGenerator;
using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http;
using System.Threading;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public partial class ReplayFileEarthquakeInformationHost : EarthquakeInformationHost, IAsyncDisposable
{
	private EewController EewController { get; set; }
	public EewPointForecastController PointForecastController { get; }
	private KyoshinMonitorWatchService KyoshinMonitorWatcher { get; }
	private readonly TsunamiAlertService _tsunamiAlerts;

	public bool IsRunning => Runner?.IsPlaying ?? false;
	public bool IsLoadingHistoricalReplay => IsHistoricalReplayLoading;
	public bool CanControlPlayback => Runner is not null && CurrentData is { Length: > 0 };
	public double PlaybackPosition
	{
		get => Runner is { } runner && runner.EndTime > runner.StartTime
			? Math.Clamp((runner.CurrentTime - runner.StartTime).TotalSeconds / (runner.EndTime - runner.StartTime).TotalSeconds, 0, 1)
			: 0;
		set => SeekPlayback(value);
	}
	public string PlaybackRangeText => Runner is { } runner ? $"{runner.CurrentTime:HH:mm:ss} / {runner.EndTime:HH:mm:ss}" : "";
	public string PlaybackStartText => Runner is { } runner ? $"{runner.StartTime:HH:mm:ss}" : "--:--:--";
	public string PlaybackEndText => Runner is { } runner ? $"{runner.EndTime:HH:mm:ss}" : "--:--:--";
	public string PlaybackButtonIcon => IsRunning ? "\xf04c" : "\xf04b";
	public string PlaybackButtonTooltip => LocalizedExtension.Get(IsRunning ? "PausePlayback" : "ResumePlayback");
	public ObservableCollection<float> PlaybackSpeeds { get; } = [0.5f, 1f, 2f, 4f, 8f];
	public float SelectedPlaybackSpeed
	{
		get => SpeedMultiplier;
		set => SpeedMultiplier = value;
	}

	[ObservableProperty]
	public partial int HistoricalReplayAvailableFrames { get; set; }
	public bool HasHistoricalReplayFrames => HistoricalReplayAvailableFrames > 0;
	partial void OnHistoricalReplayAvailableFramesChanged(int value)
	{
		OnPropertyChanged(nameof(HasHistoricalReplayFrames));
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		OnPropertyChanged(nameof(ReplayDataSourceLabel));
	}

	[ObservableProperty]
	public partial int HistoricalReplayReportCount { get; private set; }
	partial void OnHistoricalReplayReportCountChanged(int value)
	{
		OnPropertyChanged(nameof(HistoricalReplayModeLabel));
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		OnPropertyChanged(nameof(ReplayDataSourceLabel));
	}

	[ObservableProperty]
	public partial string? HistoricalReplayArchiveError { get; private set; }
	partial void OnHistoricalReplayArchiveErrorChanged(string? value)
		=> OnPropertyChanged(nameof(HistoricalReplayDataSummary));

	public string HistoricalReplayDataSummary => IsStationWaveformReplay ? StationWaveformDataSummary : StandardReplayDataSummary + (HasHistoricalReplayFrames
		? " " + string.Format(LocalizedExtension.Get("HistoricalReplayImageCoverage"),
			CurrentData?.OfType<KyoshinMonitorImageReplayData>().Count(f => f.Images.ContainsKey(KyoshinMonitorImageReplayData.ImageType.Pga)) ?? 0,
			CurrentData?.OfType<KyoshinMonitorImageReplayData>().Count(f => f.Images.ContainsKey(KyoshinMonitorImageReplayData.ImageType.Shindo)) ?? 0) : "");
	private string StandardReplayDataSummary => HistoricalReplayReportCount > 0
		? string.Format(LocalizedExtension.Get(HasHistoricalReplayFrames ? "HistoricalArchiveWithFrames" : "HistoricalArchiveWithoutFrames"),
			HistoricalReplayReportCount, HistoricalReplayAvailableFrames,
			LocalizedExtension.Get(_historicalArchive != null ? "HistoricalEewArchiveSource" : "HistoricalEewMonitorSource"))
		: HistoricalReplayArchiveError ?? (HasHistoricalReplayFrames ? "" : LocalizedExtension.Get("HistoricalArchiveUnavailable"));

	[ObservableProperty]
	public partial bool IsHistoricalReplayLoading { get; set; }
	partial void OnIsHistoricalReplayLoadingChanged(bool value)
	{
		OnPropertyChanged(nameof(IsLoadingHistoricalReplay));
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		OnPropertyChanged(nameof(HistoricalReplayLoadingText));
		OnPropertyChanged(nameof(ReplayStationEmptyText));
	}

	[ObservableProperty]
	public partial HistoricalReplayHypocenter? CurrentHistoricalHypocenter { get; set; }
	partial void OnCurrentHistoricalHypocenterChanged(HistoricalReplayHypocenter? value)
	{
		OnPropertyChanged(nameof(IsHistoricalReplay));
		OnPropertyChanged(nameof(HistoricalReplaySummary));
	}

	[ObservableProperty]
	public partial bool IsHistoricalPropagationReplay { get; set; }
	partial void OnIsHistoricalPropagationReplayChanged(bool value)
		=> OnPropertyChanged(nameof(HistoricalReplayModeLabel));

	public bool IsHistoricalReplay => CurrentHistoricalHypocenter != null;
	public string HistoricalReplayModeLabel => LocalizedExtension.Get(
		IsStationWaveformReplay ? "HistoricalStationWaveformMode" : HistoricalReplayReportCount > 0 ? "HistoricalArchiveReplayLabel" :
		IsHistoricalPropagationReplay ? "HistoricalPropagationReplayLabel" : "HistoricalObservedReplayLabel");
	public string HistoricalReplaySummary
	{
		get {
			if (CurrentHistoricalHypocenter is not { } hypocenter)
				return "";
			var place = string.IsNullOrWhiteSpace(hypocenter.Place) ? LocalizedExtension.Get("Unknown") : hypocenter.Place;
			var magnitude = hypocenter.Magnitude is { } m ? $"M{m:0.0}" : LocalizedExtension.Get("Unknown");
			var depth = hypocenter.Depth >= 0 ? $"{hypocenter.Depth} km" : LocalizedExtension.Get("Unknown");
			var intensity = hypocenter.Intensity == JmaIntensity.Unknown
				? LocalizedExtension.Get("Unknown")
				: hypocenter.Intensity.ToLongString().Replace("震度", "");
			return string.Format(LocalizedExtension.Get("HistoricalReplayHypocenterSummary"), place, magnitude, depth, intensity);
		}
	}

	[ObservableProperty]
	public partial ReplayFileHeader? CurrentHeader { get; set; }

	[ObservableProperty]
	public partial ReplayData[]? CurrentData { get; set; }

	[ObservableProperty]
	public partial ReplayFileHeader? LoadedHeader { get; set; }

	[ObservableProperty]
	public partial ReplayData[]? LoadedData { get; set; }

	private float _speedMultiplier = 1;
	public float SpeedMultiplier
	{
		get => _speedMultiplier;
		set {
			SetProperty(ref _speedMultiplier, value);
			if (Runner != null)
				Runner.SpeedMultiplier = value;
			UpdateReplayDescription();
			OnPropertyChanged(nameof(SelectedPlaybackSpeed));
		}
	}

	[RelayCommand]
	public void ResetSpeedMultiplier()
	{
		SpeedMultiplier = 1;
	}

	private ReplayFileRunner? Runner { get; set; }
	private bool _replayFinished;
	private CancellationTokenSource? _historicalReplayCancellation;
	private readonly SemaphoreSlim _historicalReplayOperationLock = new(1, 1);
	private readonly JmaEewArchiveService _archiveService = new(HistoricalReplayClient);
	private readonly JmaTsunamiArchiveService _tsunamiArchiveService = new(HistoricalReplayClient);
	private readonly HistoricalMonitorFrameService _monitorFrameService = new(HistoricalReplayClient);
	private JmaEewArchive? _historicalArchive;
	private JmaTsunamiArchive? _historicalTsunamiArchive;
	private CancellationTokenSource? _tsunamiArchiveCancellation;
	private CancellationTokenSource? _tsunamiMapCancellation;
	private CancellationTokenSource? _tsunamiObservationImageCancellation;
	private int _selectedHistoricalTsunamiUpdateIndex;
	private int _selectedHistoricalTsunamiObservationImageIndex;
	private Uri? _requestedHistoricalTsunamiMapUri;
	private Bitmap? _historicalTsunamiMap;
	private Bitmap? _historicalTsunamiObservationBitmap;
	private bool _isHistoricalTsunamiMapLoading;
	private bool _isHistoricalTsunamiObservationImageLoading;
	private string? _historicalTsunamiError;
	private Eew[] _historicalReplayReports = [];
	private ILogger Logger { get; }
	public ObservableCollection<HistoricalTsunamiUpdate> HistoricalTsunamiUpdates { get; } = [];
	public ObservableCollection<HistoricalTsunamiObservation> HistoricalTsunamiObservations { get; } = [];
	public ObservableCollection<HistoricalTsunamiArchiveImage> HistoricalTsunamiObservationImages { get; } = [];
	public HistoricalTsunamiUpdate? CurrentHistoricalTsunamiUpdate =>
		_selectedHistoricalTsunamiUpdateIndex >= 0 && _selectedHistoricalTsunamiUpdateIndex < HistoricalTsunamiUpdates.Count
			? HistoricalTsunamiUpdates[_selectedHistoricalTsunamiUpdateIndex] : null;
	public HistoricalTsunamiState CurrentHistoricalTsunamiState =>
		Services.HistoricalTsunamiTimeline.GetStateAtIndex(HistoricalTsunamiUpdates, _selectedHistoricalTsunamiUpdateIndex);
	public HistoricalTsunamiAreaDisplay[] HistoricalTsunamiAreas => BuildHistoricalTsunamiAreas(CurrentHistoricalTsunamiState, HistoricalTsunamiObservations);
	public KyoshinEewViewer.Series.Tsunami.Models.TsunamiInfo? CurrentHistoricalTsunamiMapInfo =>
		Services.HistoricalTsunamiTimeline.ToMapInfo(CurrentHistoricalTsunamiState);
	public Bitmap? HistoricalTsunamiMap
	{
		get => _historicalTsunamiMap;
		private set { if (SetProperty(ref _historicalTsunamiMap, value)) OnPropertyChanged(nameof(IsHistoricalTsunamiMapUnavailable)); }
	}
	public Bitmap? HistoricalTsunamiObservationBitmap
	{
		get => _historicalTsunamiObservationBitmap;
		private set { if (SetProperty(ref _historicalTsunamiObservationBitmap, value)) OnPropertyChanged(nameof(IsHistoricalTsunamiObservationImageUnavailable)); }
	}
	public bool IsHistoricalTsunamiMapLoading
	{
		get => _isHistoricalTsunamiMapLoading;
		private set { if (SetProperty(ref _isHistoricalTsunamiMapLoading, value)) OnPropertyChanged(nameof(IsHistoricalTsunamiMapUnavailable)); }
	}
	public bool IsHistoricalTsunamiObservationImageLoading
	{
		get => _isHistoricalTsunamiObservationImageLoading;
		private set { if (SetProperty(ref _isHistoricalTsunamiObservationImageLoading, value)) OnPropertyChanged(nameof(IsHistoricalTsunamiObservationImageUnavailable)); }
	}
	public bool IsHistoricalTsunamiMapUnavailable => HasHistoricalTsunamiMap && !IsHistoricalTsunamiMapLoading && HistoricalTsunamiMap == null;
	public bool IsHistoricalTsunamiObservationImageUnavailable => HasHistoricalTsunamiObservationImages && !IsHistoricalTsunamiObservationImageLoading && HistoricalTsunamiObservationBitmap == null;
	public bool IsHistoricalTsunamiLoading { get; private set; }
	public bool HasHistoricalTsunamiArchive => _historicalTsunamiArchive != null;
	public string HistoricalTsunamiStatus => IsHistoricalTsunamiLoading
		? LocalizedExtension.Get("HistoricalTsunamiLoading")
		: _historicalTsunamiError ?? (_historicalTsunamiArchive is { } archive
			? string.Format(LocalizedExtension.Get("HistoricalTsunamiArchiveCount"), archive.Updates.Length)
			: LocalizedExtension.Get("HistoricalTsunamiUnavailable"));
	public string HistoricalTsunamiNoUpdateText => LocalizedExtension.Get(IsHistoricalTsunamiLoading
		? "HistoricalTsunamiLoading"
		: _historicalTsunamiArchive is { Updates.Length: > 0 } && CurrentHistoricalTsunamiUpdate == null
			? "HistoricalTsunamiBeforeFirstUpdate" : "HistoricalTsunamiNoUpdate");
	public int SelectedHistoricalTsunamiObservationImageIndex
	{
		get => _selectedHistoricalTsunamiObservationImageIndex;
		set {
			if (SetProperty(ref _selectedHistoricalTsunamiObservationImageIndex, value))
				_ = LoadHistoricalTsunamiObservationImageAsync();
		}
	}
	public RelayCommand OpenHistoricalTsunamiSourceCommand { get; }
	private static readonly HttpClient HistoricalReplayClient = new(new SocketsHttpHandler
	{
		AutomaticDecompression = DecompressionMethods.All,
		MaxConnectionsPerServer = 16,
		PooledConnectionLifetime = TimeSpan.FromMinutes(10),
	}) { Timeout = Timeout.InfiniteTimeSpan };

	private KyoshinEventStateTracker EventStateTracker { get; } = new();

	public override DateTime CurrentTime {
		get {
			var time = Runner?.CurrentTime ?? DateTime.Now;
			if (Config.Eew.SyncKyoshinMonitorPsWave)
				return time.AddSeconds(-1);
			return time;
		}
	}

	public ReplayFileEarthquakeInformationHost(
		ILogger<ReplayFileEarthquakeInformationHost> logger,
		KyoshinMonitorSeries series,
		KyoshinEewViewerConfiguration config,
		NotificationService notificationService,
		SoundPlayerService soundPlayer,
		WorkflowService workflowService,
		TimerService timerService,
		ObservationPointsUpdateService observationPointsUpdateService,
		bool isolatedReplay = false
	) : base(true, config)
	{
		Logger = logger;
		_tsunamiAlerts = new TsunamiAlertService(soundPlayer);
		Timeline.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(ReplayTimeline.Position)) OnPropertyChanged(nameof(TimelinePosition));
		};
		OpenHistoricalTsunamiSourceCommand = new RelayCommand(() =>
		{
			if (_historicalTsunamiArchive is { } archive)
				UrlOpener.OpenUrl(archive.Source.ToString());
		});
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		EewController = new(AppLog.Create<EewController>(), series, config, soundPlayer, workflowService, isReplay: true, publishWorkflowEvents: !isolatedReplay);
		PointForecastController = new(AppLog.Create<EewPointForecastController>(), config, EewController, timerService, () => CurrentTime);
		KyoshinMonitorWatcher = new(AppLog.Create<KyoshinMonitorWatchService>(), Config, EewController, observationPointsUpdateService);
		KyoshinMonitorWatcher.WarningMessageUpdated += m => WarningMessage = m;
		KyoshinMonitorWatcher.RealtimeDataParseProcessStarted += t => IsWorking = true;

		// EEW受信
		EewController.EewUpdated += (time, eews) =>
		{
			Eews = eews.OrderByDescending(eew => eew.Hypocenter?.OccurrenceTime).ToArray();

			RefreshForecastDisplay();

			UpateFocusPoint(time, CurrentHistoricalHypocenter?.Location);
			OnEewUpdated(time, eews);
		};

		KyoshinMonitorWatcher.RealtimeDataUpdated += e =>
		{
			if (e.data != null)
			{
				_replayFinished = false;
				WarningMessage = null;
			}
			IsWorking = false;
			// CurrentDisplayTime = e.time;
			KyoshinEvents = e.events;
			if (e.events.Length != 0)
			{
				foreach (var evt in e.events)
				{
					var result = EventStateTracker.CheckAndUpdate(evt);
					if (result.ShouldNotify)
						OnKyoshinEventUpdated((e.time, evt, result.IsLevelUp, result.IsRegionExpanded, result.IsSubRegionExpanded));
				}
				EventStateTracker.RemoveStaleEntries(e.events);

				// 揺れ検知地域を更新
				ShakeDetectedRegions = ShakeDetectedRegionBuilder.Build(e.events, RegionSubRegionMap);
				ShakeDetectedLevel = e.events.Max(ev => ev.Level);
			}
			else
			{
				ShakeDetectedRegions = [];
			}

			// 揺れ検知パネル表示判定: 通知レベル以上の場合のみ表示
			ShowShakeDetectedPanel = ShakeDetectedRegions.Length > 0 &&
				ShakeDetectedLevel >= Config.KyoshinMonitor.EventNotificationLevel;

			UpateFocusPoint(e.time, CurrentHistoricalHypocenter?.Location);
			OnRealtimeDataUpdated(e);
			RefreshReplayReadings(e.time, e.data ?? []);
		};
	}

	public async Task LoadAsync(string path)
	{
		await using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		await LoadAsync(stream);
	}

	public async Task LoadAsync(Stream stream)
	{
		var reader = new KyoshinReplayFileReader(stream);
		LoadedHeader = await reader.ReadHeader();
		LoadedData = await reader.ReadData(LoadedHeader.CompressionMode);
	}

	public async Task StartAsync()
	{
		if (LoadedData == null)
			return;

		Interlocked.Exchange(ref _historicalReplayCancellation, null)?.Cancel();
		await _historicalReplayOperationLock.WaitAsync();
		try
		{
			IsHistoricalReplayLoading = false;
			OnPropertyChanged(nameof(IsLoadingHistoricalReplay));
			HistoricalReplayAvailableFrames = 0;
			HistoricalReplayReportCount = 0;
			HistoricalReplayArchiveError = null;
			_historicalArchive = null;
			_historicalReplayReports = [];
			ResetHistoricalTsunamiArchive();
			await StopCurrentRunnerAsync();
			ClearStationWaveforms();

			CurrentHeader = LoadedHeader;
			CurrentData = LoadedData;
			CurrentHistoricalHypocenter = null;
			IsHistoricalPropagationReplay = false;

			Runner = new ReplayFileRunner(CurrentData)
			{
				SpeedMultiplier = SpeedMultiplier,
			};
			AttachRunnerEvents(Runner);
			await InitializeReplayAsync();
			Runner.Start();
			NotifyPlaybackChanged();
		}
		finally
		{
			_historicalReplayOperationLock.Release();
		}
	}

	public async Task StartHistoricalReplayAsync(HistoricalReplayHypocenter hypocenter, HistoricalReplayMode mode = HistoricalReplayMode.Standard)
	{
		var eventTime = hypocenter.OccurrenceTime;
		var cancellation = new CancellationTokenSource();
		Interlocked.Exchange(ref _historicalReplayCancellation, cancellation)?.Cancel();
		using var semaphore = new SemaphoreSlim(6);
		using var fetchTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
		var fetchedFrames = new ConcurrentDictionary<DateTime, ReplayData>();
		var fetchedReports = new ConcurrentDictionary<DateTime, Eew>();
		IsHistoricalReplayLoading = true;
		OnPropertyChanged(nameof(IsLoadingHistoricalReplay));
		HistoricalReplayAvailableFrames = 0;
		WarningMessage = null;

		var operationLockAcquired = false;
		try
		{
			await _historicalReplayOperationLock.WaitAsync(cancellation.Token);
			operationLockAcquired = true;
			await StopCurrentRunnerAsync();
			cancellation.Token.ThrowIfCancellationRequested();
			ClearStationWaveforms();
			CurrentData = null;
			CurrentHeader = null;
			ResetHistoricalTsunamiArchive();
			CurrentHistoricalHypocenter = hypocenter;
			var tsunamiArchiveTask = LoadHistoricalTsunamiArchiveAsync(hypocenter, cancellation.Token);
			CurrentDisplayTime = eventTime;
			IsHistoricalPropagationReplay = false;
			HistoricalReplayReportCount = 0;
			HistoricalReplayArchiveError = null;
			_historicalArchive = null;
			_historicalReplayReports = [];
			EewController.Clear();
			Eews = [];
			KyoshinEvents = [];
			ShakeDetectedRegions = [];
			ShowShakeDetectedPanel = false;
			OnEewUpdated(eventTime, []);
			OnRealtimeDataUpdated((eventTime, [], []));
			if (hypocenter.Location is { } initialLocation)
				MapNavigationRequest = new(new Rect(initialLocation.Latitude - 2, initialLocation.Longitude - 2, 4, 4));
			NotifyPlaybackChanged();
			if (mode == HistoricalReplayMode.Standard &&
				await HistoricalReplayDataStore.Default.ReadEventAsync<StationWaveformArchive>(hypocenter, "waveforms-v1.json.gz", cancellation.Token) is { Stations.Length: > 0 })
				mode = HistoricalReplayMode.StationWaveform;
			if (mode == HistoricalReplayMode.StationWaveform)
			{
				try
				{
					if (await StartStationWaveformReplayAsync(hypocenter, FetchArchiveAsync, tsunamiArchiveTask, cancellation.Token))
						return;
				}
				catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException || ex is OperationCanceledException && !cancellation.IsCancellationRequested)
				{
					Logger.LogWarning(ex, "Historical waveform replay unavailable; falling back to standard replay");
				}
				ClearStationWaveforms();
			}

			var start = new DateTime(eventTime.AddSeconds(-10).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, eventTime.Kind);
			var observationEnd = eventTime + TravelTimeTableService.GetPropagationDuration(hypocenter.Depth);
			var archiveTask = FetchArchiveAsync();
			var probeTimes = new[] { -2, -1, 0, 1, 2 }
				.Select(offset => start.AddSeconds(10 + offset))
				.Where(time => time >= start && time <= observationEnd)
				.Distinct()
				.ToArray();
			await Task.WhenAll(probeTimes.Select(time => (Task)FetchFrameAsync(time)).Append(archiveTask).Append(tsunamiArchiveTask));
			_historicalArchive = await archiveTask;
			cancellation.Token.ThrowIfCancellationRequested();
			if (fetchedFrames.Count == 0)
			{
				try
				{
					if (await StartStationWaveformReplayAsync(hypocenter, () => Task.FromResult(_historicalArchive),
						Task.FromResult(_historicalTsunamiArchive), cancellation.Token))
						return;
				}
				catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException || ex is OperationCanceledException && !cancellation.IsCancellationRequested)
				{
					Logger.LogWarning(ex, "Historical waveform fallback unavailable");
				}
				ClearStationWaveforms();
			}
			if (_historicalArchive is { Reports.Length: > 0 } archive)
			{
				HistoricalReplayReportCount = archive.Reports.Length;
				start = new[] { start, archive.Reports[0].ReceiveTime.AddSeconds(-5) }.Min();
				start = new DateTime(start.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, start.Kind);
				observationEnd = new[] { observationEnd, archive.Reports[^1].ReceiveTime.AddSeconds(60) }.Max();
			}

			// 古い観測画像への大量の404を避けるため、発震時刻付近の存在を先に確認する。
			if (fetchedFrames.Count > 0 && !fetchTimeout.IsCancellationRequested)
			{
			var remainingTimes = Enumerable.Range(0, (int)(observationEnd - start).TotalSeconds + 1)
					.Select(offset => start.AddSeconds(offset))
					.Where(time => !fetchedFrames.ContainsKey(time));
				await Task.WhenAll(remainingTimes.Select(FetchFrameAsync));
			}

			var frames = fetchedFrames.Values.OrderBy(frame => frame.Time).ToArray();
			cancellation.Token.ThrowIfCancellationRequested();
			HistoricalReplayAvailableFrames = frames.Length;
			_historicalReplayReports = _historicalArchive?.Reports ?? fetchedReports.Values
				.OrderBy(report => report.ReceiveTime).ThenBy(report => report.SerialNo)
				.DistinctBy(report => (report.Id, report.SerialNo, report.IsWarningTelegram, report.IsCancelled, report.IsTrueCancelled))
				.ToArray();
			HistoricalReplayReportCount = _historicalReplayReports.Length;
			LoadedHeader = null;
			LoadedData = null;
			IsHistoricalPropagationReplay = frames.Length == 0 && _historicalReplayReports.Length == 0;
			var replayEnd = Services.HistoricalTsunamiTimeline.GetReplayEndTime(observationEnd, _historicalTsunamiArchive?.Updates ?? []);
			var timeline = frames.ToList();
			// 観測画像の欠落時にも時計とEEWの期限切れ処理を進める。
			timeline.AddRange(Enumerable.Range(0, Math.Max(2, (int)Math.Ceiling((observationEnd - start).TotalSeconds) + 1))
				.Select(offset => (ReplayData)new SNPLogEntryReplayData { Time = start.AddSeconds(offset), Message = "Historical replay clock" }));
			if (replayEnd > observationEnd)
				timeline.Add(new SNPLogEntryReplayData { Time = replayEnd, Message = "Historical tsunami replay end" });
			timeline.AddRange(Services.HistoricalTsunamiTimeline.GetPublicationTimes(_historicalTsunamiArchive?.Updates ?? [])
				.Select(time => (ReplayData)new SNPLogEntryReplayData { Time = time, Message = "Historical tsunami update" }));
			if (_historicalReplayReports.Length > 0)
				timeline.AddRange(_historicalReplayReports.Select(report => new KEViJsonReplayData
				{
					Time = report.ReceiveTime,
					Type = report.IsWarningTelegram
						? report.IsCancelled ? KEViJsonReplayData.JsonType.EewWarningCancelled : KEViJsonReplayData.JsonType.EewWarning
						: report.IsCancelled ? KEViJsonReplayData.JsonType.EewCancelled : KEViJsonReplayData.JsonType.Eew,
					Json = JsonSerializer.Serialize(report),
				}));
			frames = timeline.OrderBy(frame => frame.Time).ToArray();
			CurrentHeader = new ReplayFileHeader
			{
				SoftwareName = "KyoshinEewViewer Historical Replay",
				StartTime = frames.Min(frame => frame.Time),
				EndTime = frames.Max(frame => frame.Time),
			};
			CurrentData = frames.OrderBy(frame => frame.Time).ToArray();
			OnPropertyChanged(nameof(HistoricalReplayDataSummary));
			CurrentDisplayTime = CurrentData[0].Time;
			UpdateHistoricalTsunamiForTime(CurrentDisplayTime);
			Runner = new ReplayFileRunner(CurrentData) { SpeedMultiplier = SpeedMultiplier };
			AttachRunnerEvents(Runner);
			await InitializeReplayAsync();
			if (hypocenter.Location is { } finalLocation)
				MapNavigationRequest = new(new Rect(finalLocation.Latitude - 2, finalLocation.Longitude - 2, 4, 4));
			cancellation.Token.ThrowIfCancellationRequested();
			WarningMessage = null;
			UpdateReplayDescription();
			Runner.Start();
			NotifyPlaybackChanged();
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "過去の地震再生を開始できませんでした: {OccurrenceTime}", eventTime);
			WarningMessage = string.Format(LocalizedExtension.Get("HistoricalReplayFailed"), ex.Message);
		}
		finally
		{
			if (operationLockAcquired)
				_historicalReplayOperationLock.Release();
			if (ReferenceEquals(Interlocked.CompareExchange(ref _historicalReplayCancellation, null, cancellation), cancellation))
			{
				IsHistoricalReplayLoading = false;
				OnPropertyChanged(nameof(IsLoadingHistoricalReplay));
				NotifyPlaybackChanged();
			}
			cancellation.Dispose();
		}

		async Task<JmaEewArchive?> FetchArchiveAsync()
		{
			try { return await _archiveService.FindAsync(hypocenter, cancellation.Token); }
			catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "過去の緊急地震速報を取得できませんでした: {OccurrenceTime}", eventTime);
				HistoricalReplayArchiveError = LocalizedExtension.Get("HistoricalArchiveFetchFailed");
				return null;
			}
		}

		async Task<ReplayData?> FetchFrameAsync(DateTime time)
		{
			if (fetchedFrames.TryGetValue(time, out var cachedFrame))
				return cachedFrame;
			await semaphore.WaitAsync(cancellation.Token);
			try
			{
				if (fetchedFrames.TryGetValue(time, out cachedFrame))
					return cachedFrame;
				if (fetchTimeout.IsCancellationRequested)
					return null;
				using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, fetchTimeout.Token);
				requestCancellation.CancelAfter(TimeSpan.FromSeconds(6));
				var frameTask = _monitorFrameService.FetchAsync(time, requestCancellation.Token);
				await Task.WhenAll(frameTask, FetchKyoshinReportAsync(time, requestCancellation.Token));
				if (await frameTask is not { } frame)
					return null;
				if (fetchedReports.ContainsKey(time) &&
					await _monitorFrameService.FetchImageAsync(time, WebApiUrlType.EstShindo, RealtimeDataType.Pga, requestCancellation.Token) is { } forecast)
					frame.Images[KyoshinMonitorImageReplayData.ImageType.EstShindo] = forecast;
				fetchedFrames.TryAdd(time, frame);
				return frame;
			}
			catch (HttpRequestException)
			{
				return null;
			}
			catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
			{
				return null;
			}
			finally
			{
				semaphore.Release();
			}
		}

		async Task FetchKyoshinReportAsync(DateTime time, CancellationToken token)
		{
			try
			{
				var url = WebApiUrlGenerator.Generate(WebApiUrlType.EewJson, time);
				using var response = await HistoricalReplayClient.GetAsync(url, token);
				if (!response.IsSuccessStatusCode)
					return;
				var json = await response.Content.ReadAsStringAsync(token);
				if (ParseHistoricalKyoshinReport(json, time) is { } report)
					fetchedReports.TryAdd(time, report);
			}
			catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancellation.IsCancellationRequested)
			{
				Logger.LogDebug(ex, "過去の強震モニタEEWを取得できませんでした: {Time}", time);
			}
		}
	}

	internal static Eew? ParseHistoricalKyoshinReport(string json, DateTime time)
	{
		using var document = JsonDocument.Parse(json);
		if (document.RootElement.TryGetProperty("is_training", out var training) &&
			(training.ValueKind == JsonValueKind.True || training.ValueKind == JsonValueKind.String &&
				bool.TryParse(training.GetString(), out var isTraining) && isTraining))
			return null;
		var data = document.RootElement.Deserialize<KyoshinMonitorLib.ApiResult.WebApi.Eew>();
		if (string.IsNullOrWhiteSpace(data?.ReportId) || data.ReportNum is not > 0 || data.IsTraining == true ||
			data.OriginTime is not { } origin || origin > time || time - origin > TimeSpan.FromMinutes(10) ||
			data.ReportTime is { } reportTime && (reportTime > time || time - reportTime > TimeSpan.FromMinutes(3)))
			return null;
		return new Eew
		{
			Id = data.ReportId, Source = EewSource.KyoshinMonitor, DisplaySource = "NIED / 強震モニタ",
			ReceiveTime = time, SerialNo = data.ReportNum.Value, IsFinal = data.IsFinal ?? false,
			IsWarning = data.IsAlert, MaxIntensity = data.Calcintensity ?? JmaIntensity.Unknown,
			IsCancelled = data.IsCancel == true, IsTrueCancelled = data.IsCancel == true,
			Hypocenter = new EewHypocenter
			{
				OccurrenceTime = origin, Place = data.RegionName, Location = data.Location,
				Magnitude = data.Magunitude, Depth = data.Depth ?? -1,
				IsTemporary = data.Depth == 10 && data.Magunitude is { } magnitude && Math.Abs(magnitude - 1) < 0.01,
			},
		};
	}

	private void AttachRunnerEvents(ReplayFileRunner runner)
	{
		ConfigureTimeline();
		runner.DataArrived += (time, data) => Dispatcher.UIThread.Post(() =>
		{
			if (ReferenceEquals(Runner, runner))
				ApplyReplayData(time, data);
		});
		runner.Finished += time => Dispatcher.UIThread.Post(() =>
		{
			if (!ReferenceEquals(Runner, runner))
				return;
			OnRealtimeDataUpdated((time, Array.Empty<RealtimeObservationPoint>(), Array.Empty<KyoshinEvent>()));
			RefreshReplayReadings(time.AddSeconds(1), []);
			_replayFinished = true;
			WarningMessage = LocalizedExtension.Get("ReplayFinished");
			NotifyPlaybackChanged();
		});
		runner.TimeUpdated += time => Dispatcher.UIThread.Post(() =>
		{
			if (!ReferenceEquals(Runner, runner))
				return;
			CurrentDisplayTime = time;
			UpdateHistoricalTsunamiForTime(time, playSound: true);
			if (IsStationWaveformReplay)
				ApplyStationWaveforms(time);
			NotifyPlaybackChanged();
		});
		runner.Seeked += time => Dispatcher.UIThread.Post(() =>
		{
			if (!ReferenceEquals(Runner, runner))
				return;
			CurrentDisplayTime = time;
			UpdateHistoricalTsunamiForTime(time);
			_replayFinished = false;
			WarningMessage = null;
			KyoshinMonitorWatcher.ResetHistories();
			EventStateTracker.Clear();
			KyoshinEvents = [];
			ShakeDetectedRegions = [];
			if (IsHistoricalReplay)
				EewController.RestoreReplaySnapshot(JmaEewArchiveService.GetSnapshot(_historicalReplayReports, time), time);
			EewController.TimerElapsed(time);
			if (IsStationWaveformReplay)
			{
				_stationReadingsTime = DateTime.MinValue;
				ApplyStationWaveforms(time);
			}
			else if (CurrentData is { } currentData && currentData.OfType<KyoshinMonitorImageReplayData>().LastOrDefault(d => d.Time <= time) is { } image &&
				(!IsHistoricalReplay || time - image.Time < TimeSpan.FromSeconds(1)))
				KyoshinMonitorWatcher.LoadImageForReplay(time, image.Images, null);
			else
				KyoshinMonitorWatcher.LoadImageForReplay(time, new Dictionary<KyoshinMonitorImageReplayData.ImageType, byte[]>(), null);
			NotifyPlaybackChanged();
		});
	}

	private void ApplyReplayData(DateTime time, ReplayData[] data)
	{
		// 毎秒ぴったりの場合はタイマーイベントを発生させる
		if (time.Millisecond == 0)
			EewController.TimerElapsed(time);

		// 強震モニタ
		string? eewJson = null;
		Dictionary<KyoshinMonitorImageReplayData.ImageType, byte[]>? images = null;

		foreach (var d in data)
		{
			switch (d)
			{
				case KyoshinMonitorImageReplayData img:
					if (IsHistoricalReplay && time - img.Time >= TimeSpan.FromSeconds(1))
						break;
					images ??= [];
					foreach (var image in img.Images)
						images[image.Key] = image.Value;
					break;
				case KyoshinMonitorEewJsonReplayData eew:
					eewJson = eew.Json;
					break;
				case JmaXmlTelegramReplayData jma:
					ProcessJmaXmlEew(jma.Telegram, time);
					break;
				case KEViJsonReplayData kevi:
					switch (kevi.Type)
					{
						case KEViJsonReplayData.JsonType.Eew:
							var eew = JsonSerializer.Deserialize<Eew>(kevi.Json);
							if (eew != null)
								EewController.Update(eew, time);
							break;
						case KEViJsonReplayData.JsonType.EewWarning:
							var eewWarning = JsonSerializer.Deserialize<Eew>(kevi.Json);
							if (eewWarning != null)
								EewController.UpdateWarning(eewWarning, time);
							break;
						case KEViJsonReplayData.JsonType.EewCancelled:
							var eewCancelled = JsonSerializer.Deserialize<Eew>(kevi.Json);
							if (eewCancelled != null)
								EewController.Cancelled(eewCancelled.Id, time);
							break;
						case KEViJsonReplayData.JsonType.EewWarningCancelled:
							var eewWarningCancelled = JsonSerializer.Deserialize<Eew>(kevi.Json);
							if (eewWarningCancelled != null)
								EewController.WarningCancelled(eewWarningCancelled.Id, time);
							break;
					}
					break;
			}
		}

		if (IsHistoricalReplay && !IsStationWaveformReplay && images == null && time.Millisecond == 0)
			images = [];
		if (images != null || eewJson != null)
			KyoshinMonitorWatcher.LoadImageForReplay(time, images, eewJson);
		CurrentDisplayTime = time;
	}

	private async Task InitializeReplayAsync()
	{
		UpdateReplayDescription();

		Eews = [];
		KyoshinEvents = [];
		ShakeDetectedRegions = [];
		UpateFocusPoint(CurrentDisplayTime, CurrentHistoricalHypocenter?.Location);
		EewController.Clear();
		OnEewUpdated(DateTime.Now, []);
		OnRealtimeDataUpdated((CurrentDisplayTime, [], []));
		KyoshinMonitorWatcher.ResetHistories();
		EventStateTracker.Clear();
		RegionSubRegionMap.Clear();
		KyoshinMonitorWatcher.RealtimeDataUpdated -= BuildRegionMap;
		KyoshinMonitorWatcher.TimeJumpDetected -= OnTimeJumpDetected;
		if (IsStationWaveformReplay)
			return;
		await KyoshinMonitorWatcher.Initalize();

		// 観測点から地域マッピングを構築
		KyoshinMonitorWatcher.RealtimeDataUpdated += BuildRegionMap;

		// 時刻ジャンプ時のリセット
		KyoshinMonitorWatcher.TimeJumpDetected += OnTimeJumpDetected;
	}

	private async Task StopCurrentRunnerAsync()
	{
		if (Runner == null)
			return;
		var oldRunner = Runner;
		Runner = null;
		await oldRunner.StopAsync();
		NotifyPlaybackChanged();
	}

	private void NotifyPlaybackChanged()
	{
		if (Runner is { } runner)
			Timeline.UpdateTime(runner.CurrentTime);
		OnPropertyChanged(nameof(TimelinePosition));
		OnPropertyChanged(nameof(IsRunning));
		OnPropertyChanged(nameof(CanControlPlayback));
		OnPropertyChanged(nameof(IsLoadingHistoricalReplay));
		OnPropertyChanged(nameof(PlaybackPosition));
		OnPropertyChanged(nameof(PlaybackRangeText));
		OnPropertyChanged(nameof(PlaybackStartText));
		OnPropertyChanged(nameof(PlaybackEndText));
		OnPropertyChanged(nameof(PlaybackButtonIcon));
		OnPropertyChanged(nameof(PlaybackButtonTooltip));
		OnPropertyChanged(nameof(SelectedPlaybackSpeed));
	}

	[RelayCommand]
	public void TogglePlayback()
	{
		if (Runner == null)
			return;
		if (Runner.IsPlaying)
			Runner.Pause();
		else
			Runner.Resume();
		NotifyPlaybackChanged();
	}

	public void SeekPlayback(double position)
	{
		if (Runner == null)
			return;
		Runner.Seek(Runner.StartTime.AddSeconds((Runner.EndTime - Runner.StartTime).TotalSeconds * Math.Clamp(position, 0, 1)));
		NotifyPlaybackChanged();
	}

	private void OnTimeJumpDetected(TimeSpan jump)
	{
		EventStateTracker.Clear();
		KyoshinEvents = [];
		ShakeDetectedRegions = [];
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		Timeline.RefreshLanguage();
		UpdateReplayDescription();
		OnPropertyChanged(nameof(HistoricalReplayModeLabel));
		OnPropertyChanged(nameof(HistoricalReplaySummary));
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		OnPropertyChanged(nameof(HistoricalReplayLoadingText));
		OnPropertyChanged(nameof(ReplayIntensityHeading));
		OnPropertyChanged(nameof(ReplayMaximumIntensityLabel));
		OnPropertyChanged(nameof(ReplayDataSourceLabel));
		OnPropertyChanged(nameof(ReplayStationEmptyText));
		OnPropertyChanged(nameof(ReplayStationCoverage));
		OnPropertyChanged(nameof(ReplayStationIntensityLabel));
		OnPropertyChanged(nameof(HistoricalTsunamiStatus));
		OnPropertyChanged(nameof(HistoricalTsunamiNoUpdateText));
		if (_replayFinished)
			WarningMessage = LocalizedExtension.Get("ReplayFinished");
	}

	private void UpdateReplayDescription()
		=> ReplayDescription = IsStationWaveformReplay || HistoricalReplayReportCount > 0
			? HistoricalReplayModeLabel
			: IsHistoricalPropagationReplay
			? LocalizedExtension.Get("HistoricalPropagationReplayLabel")
			: IsHistoricalReplay
				? string.Format(LocalizedExtension.Get("HistoricalReplayDescription"), HistoricalReplayAvailableFrames)
				: string.Format(LocalizedExtension.Get("ReplaySpeedFormat"), SpeedMultiplier);

	private void BuildRegionMap((DateTime time, RealtimeObservationPoint[] data, KyoshinEvent[] events) e)
	{
		if (e.data == null || e.data.Length == 0)
			return;

		// 1回だけ実行
		KyoshinMonitorWatcher.RealtimeDataUpdated -= BuildRegionMap;

		// 全観測点から Region → SubRegion のマッピングを構築
		foreach (var point in e.data)
		{
			if (!RegionSubRegionMap.TryGetValue(point.Region, out var subRegions))
			{
				subRegions = [];
				RegionSubRegionMap[point.Region] = subRegions;
			}
			subRegions.Add(point.SubRegion);
		}
	}

	public async Task StopAsync()
	{
		Volatile.Read(ref _historicalReplayCancellation)?.Cancel();
		ResetHistoricalTsunamiArchive();
		await _historicalReplayOperationLock.WaitAsync();
		try
		{
			await StopCurrentRunnerAsync();
			ClearStationWaveforms();
			CurrentHistoricalHypocenter = null;
			IsHistoricalPropagationReplay = false;
			HistoricalReplayAvailableFrames = 0;
			HistoricalReplayReportCount = 0;
			HistoricalReplayArchiveError = null;
			_historicalArchive = null;
			_historicalReplayReports = [];
		}
		finally
		{
			_historicalReplayOperationLock.Release();
		}
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync();
		_historicalTsunamiMap?.Dispose();
		_historicalTsunamiObservationBitmap?.Dispose();
		LocalizationCulture.LanguageChanged -= OnLanguageChanged;
		PointForecastController.Dispose();
		EewController.Clear();
		CurrentData = LoadedData = null;
		Eews = [];
		KyoshinEvents = [];
		OnRealtimeDataUpdated((CurrentDisplayTime, [], []));
		MapData = null;
		GC.SuppressFinalize(this);
	}

	private void UpdateHistoricalTsunamiForTime(DateTime time, bool playSound = false)
	{
		var index = Services.HistoricalTsunamiTimeline.GetUpdateIndexAtTime(HistoricalTsunamiUpdates, time);
		if (_selectedHistoricalTsunamiUpdateIndex == index)
			return;
		var previousIndex = _selectedHistoricalTsunamiUpdateIndex;
		_selectedHistoricalTsunamiUpdateIndex = index;
		// Seeking and archive loading restore silently; only forward playback announces publications.
		if (playSound && index > previousIndex)
			_tsunamiAlerts.Play(
				Services.HistoricalTsunamiTimeline.GetLevel(Services.HistoricalTsunamiTimeline.GetStateAtIndex(HistoricalTsunamiUpdates, previousIndex)),
				Services.HistoricalTsunamiTimeline.GetLevel(CurrentHistoricalTsunamiState), isReplay: true);
		OnPropertyChanged(nameof(CurrentHistoricalTsunamiUpdate));
		OnPropertyChanged(nameof(CurrentHistoricalTsunamiState));
		OnPropertyChanged(nameof(CurrentHistoricalTsunamiMapInfo));
		OnPropertyChanged(nameof(HistoricalTsunamiNoUpdateText));
		OnPropertyChanged(nameof(HasHistoricalTsunamiMajorWarningAreas));
		OnPropertyChanged(nameof(HasHistoricalTsunamiWarningAreas));
		OnPropertyChanged(nameof(HasHistoricalTsunamiAdvisoryAreas));
		OnPropertyChanged(nameof(HasHistoricalTsunamiForecastAreas));
		OnPropertyChanged(nameof(HasHistoricalTsunamiAllAreasCleared));
		OnPropertyChanged(nameof(HistoricalTsunamiMajorWarningAreasText));
		OnPropertyChanged(nameof(HistoricalTsunamiWarningAreasText));
		OnPropertyChanged(nameof(HistoricalTsunamiAdvisoryAreasText));
		OnPropertyChanged(nameof(HistoricalTsunamiForecastAreasText));
		OnPropertyChanged(nameof(HistoricalTsunamiAreas));
		OnPropertyChanged(nameof(HasHistoricalTsunamiMap));
		OnPropertyChanged(nameof(HasHistoricalTsunamiCurrentUpdate));
		OnPropertyChanged(nameof(IsHistoricalTsunamiMapUnavailable));
		_ = LoadHistoricalTsunamiMapAsync();
	}

	public bool HasHistoricalTsunamiMajorWarningAreas => CurrentHistoricalTsunamiState.MajorWarningAreas.Length > 0;
	public bool HasHistoricalTsunamiWarningAreas => CurrentHistoricalTsunamiState.WarningAreas.Length > 0;
	public bool HasHistoricalTsunamiAdvisoryAreas => CurrentHistoricalTsunamiState.AdvisoryAreas.Length > 0;
	public bool HasHistoricalTsunamiForecastAreas => CurrentHistoricalTsunamiState.ForecastAreas.Length > 0;
	public bool HasHistoricalTsunamiAllAreasCleared => CurrentHistoricalTsunamiUpdate?.AllAreasCleared == true;
	public string HistoricalTsunamiMajorWarningAreasText => FormatHistoricalTsunamiAreas(CurrentHistoricalTsunamiState.MajorWarningAreas, HistoricalTsunamiObservations);
	public string HistoricalTsunamiWarningAreasText => FormatHistoricalTsunamiAreas(CurrentHistoricalTsunamiState.WarningAreas, HistoricalTsunamiObservations);
	public string HistoricalTsunamiAdvisoryAreasText => FormatHistoricalTsunamiAreas(CurrentHistoricalTsunamiState.AdvisoryAreas, HistoricalTsunamiObservations);
	public string HistoricalTsunamiForecastAreasText => FormatHistoricalTsunamiAreas(CurrentHistoricalTsunamiState.ForecastAreas, HistoricalTsunamiObservations);
	internal static string FormatHistoricalTsunamiAreas(string[] areas, IEnumerable<HistoricalTsunamiObservation> observations)
	{
		var forecasts = observations
			.Where(observation => !string.IsNullOrWhiteSpace(observation.Forecast))
			.GroupBy(observation => observation.Area, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => ExtractHistoricalTsunamiForecastHeight(group.First().Forecast), StringComparer.Ordinal);
		return string.Join("、", areas.Select(area => forecasts.TryGetValue(area, out var forecast)
			? $"{area}（{forecast}）" : area));
	}
	internal static HistoricalTsunamiAreaDisplay[] BuildHistoricalTsunamiAreas(HistoricalTsunamiState state,
		IEnumerable<HistoricalTsunamiObservation> observations)
	{
		var forecasts = observations
			.Where(observation => !string.IsNullOrWhiteSpace(observation.Forecast))
			.GroupBy(observation => observation.Area, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => ExtractHistoricalTsunamiForecastHeight(group.First().Forecast), StringComparer.Ordinal);
		return AddAreas(state.MajorWarningAreas, TsunamiLevel.MajorWarning)
			.Concat(AddAreas(state.WarningAreas, TsunamiLevel.Warning))
			.Concat(AddAreas(state.AdvisoryAreas, TsunamiLevel.Advisory))
			.Concat(AddAreas(state.ForecastAreas, TsunamiLevel.Forecast))
			.ToArray();

		IEnumerable<HistoricalTsunamiAreaDisplay> AddAreas(IEnumerable<string> areas, TsunamiLevel level)
			=> areas.Select(area => new HistoricalTsunamiAreaDisplay(area,
				forecasts.TryGetValue(area, out var forecast) ? forecast : "", level));
	}
	public void RefreshHistoricalTsunamiAreaLabels() => OnPropertyChanged(nameof(HistoricalTsunamiAreas));
	private static string ExtractHistoricalTsunamiForecastHeight(string forecast)
	{
		var match = Regex.Match(forecast, @"[（(](?<height>[^）)]+)[）)]");
		return match.Success ? match.Groups["height"].Value : forecast;
	}
	public bool HasHistoricalTsunamiMap => CurrentHistoricalTsunamiUpdate?.MapUri != null;
	public bool HasHistoricalTsunamiCurrentUpdate => CurrentHistoricalTsunamiUpdate != null;
	public bool HasHistoricalTsunamiObservations => HistoricalTsunamiObservations.Count > 0;
	public bool HasHistoricalTsunamiObservationImages => HistoricalTsunamiObservationImages.Count > 0;
	public string HistoricalTsunamiObservationImageTitle => HistoricalTsunamiObservationImages.Count > 0 &&
		_selectedHistoricalTsunamiObservationImageIndex >= 0 && _selectedHistoricalTsunamiObservationImageIndex < HistoricalTsunamiObservationImages.Count
			? HistoricalTsunamiObservationImages[_selectedHistoricalTsunamiObservationImageIndex].Title : "";

	private async Task<JmaTsunamiArchive?> LoadHistoricalTsunamiArchiveAsync(HistoricalReplayHypocenter hypocenter, CancellationToken replayCancellationToken)
	{
		var cancellation = CancellationTokenSource.CreateLinkedTokenSource(replayCancellationToken);
		Interlocked.Exchange(ref _tsunamiArchiveCancellation, cancellation)?.Cancel();
		IsHistoricalTsunamiLoading = true;
		_historicalTsunamiError = null;
		OnPropertyChanged(nameof(IsHistoricalTsunamiLoading));
		OnPropertyChanged(nameof(HistoricalTsunamiStatus));
		try
		{
			var archive = await _tsunamiArchiveService.FindAsync(hypocenter, cancellation.Token);
			if (cancellation.IsCancellationRequested || !ReferenceEquals(_tsunamiArchiveCancellation, cancellation))
				return null;
			_historicalTsunamiArchive = archive;
			HistoricalTsunamiUpdates.Clear();
			HistoricalTsunamiObservations.Clear();
			HistoricalTsunamiObservationImages.Clear();
			_selectedHistoricalTsunamiUpdateIndex = -1;
			_selectedHistoricalTsunamiObservationImageIndex = 0;
			if (archive != null)
			{
				foreach (var update in archive.Updates.OrderBy(update => update.PublishedAt))
					HistoricalTsunamiUpdates.Add(update);
				foreach (var observation in archive.Observations)
					HistoricalTsunamiObservations.Add(observation);
				foreach (var image in archive.ObservationImages)
					HistoricalTsunamiObservationImages.Add(image);
			}
			OnPropertyChanged(nameof(CurrentHistoricalTsunamiUpdate));
			OnPropertyChanged(nameof(HasHistoricalTsunamiMajorWarningAreas));
			OnPropertyChanged(nameof(HasHistoricalTsunamiWarningAreas));
			OnPropertyChanged(nameof(HasHistoricalTsunamiAdvisoryAreas));
			OnPropertyChanged(nameof(HasHistoricalTsunamiForecastAreas));
			OnPropertyChanged(nameof(HasHistoricalTsunamiAllAreasCleared));
			OnPropertyChanged(nameof(HistoricalTsunamiMajorWarningAreasText));
			OnPropertyChanged(nameof(HistoricalTsunamiWarningAreasText));
			OnPropertyChanged(nameof(HistoricalTsunamiAdvisoryAreasText));
			OnPropertyChanged(nameof(HistoricalTsunamiForecastAreasText));
			OnPropertyChanged(nameof(HistoricalTsunamiAreas));
			OnPropertyChanged(nameof(HasHistoricalTsunamiMap));
			OnPropertyChanged(nameof(HasHistoricalTsunamiCurrentUpdate));
			OnPropertyChanged(nameof(HasHistoricalTsunamiObservations));
			OnPropertyChanged(nameof(HasHistoricalTsunamiObservationImages));
			OnPropertyChanged(nameof(HistoricalTsunamiObservationImageTitle));
			OnPropertyChanged(nameof(SelectedHistoricalTsunamiObservationImageIndex));
			OnPropertyChanged(nameof(HistoricalTsunamiStatus));
			OnPropertyChanged(nameof(HasHistoricalTsunamiArchive));
			if (archive != null)
			{
				UpdateHistoricalTsunamiForTime(CurrentDisplayTime);
				_ = LoadHistoricalTsunamiObservationImageAsync();
			}
			return archive;
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			return null;
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "過去の津波情報を取得できませんでした: {OccurrenceTime}", hypocenter.OccurrenceTime);
			_historicalTsunamiError = LocalizedExtension.Get("HistoricalTsunamiFetchFailed");
			OnPropertyChanged(nameof(HistoricalTsunamiStatus));
			return null;
		}
		finally
		{
			if (ReferenceEquals(Interlocked.CompareExchange(ref _tsunamiArchiveCancellation, null, cancellation), cancellation))
			{
				IsHistoricalTsunamiLoading = false;
				OnPropertyChanged(nameof(IsHistoricalTsunamiLoading));
				OnPropertyChanged(nameof(HistoricalTsunamiStatus));
				OnPropertyChanged(nameof(HistoricalTsunamiNoUpdateText));
			}
			cancellation.Dispose();
		}
	}

	private async Task LoadHistoricalTsunamiMapAsync()
	{
		var uri = CurrentHistoricalTsunamiUpdate?.MapUri;
		if (uri != null && uri == _requestedHistoricalTsunamiMapUri && (HistoricalTsunamiMap != null || IsHistoricalTsunamiMapLoading))
			return;
		Interlocked.Exchange(ref _tsunamiMapCancellation, null)?.Cancel();
		HistoricalTsunamiMap?.Dispose();
		HistoricalTsunamiMap = null;
		_requestedHistoricalTsunamiMapUri = uri;
		IsHistoricalTsunamiMapLoading = uri != null;
		OnPropertyChanged(nameof(IsHistoricalTsunamiMapUnavailable));
		if (uri == null)
			return;
		var cancellation = new CancellationTokenSource();
		Interlocked.Exchange(ref _tsunamiMapCancellation, cancellation)?.Cancel();
		try
		{
			if (await _tsunamiArchiveService.FetchMapAsync(uri, cancellation.Token, CurrentHistoricalHypocenter) is not { Length: > 0 } bytes || cancellation.IsCancellationRequested)
				return;
			using var stream = new MemoryStream(bytes);
			var bitmap = new Bitmap(stream);
			if (cancellation.IsCancellationRequested || !ReferenceEquals(_tsunamiMapCancellation, cancellation))
				bitmap.Dispose();
			else
				HistoricalTsunamiMap = bitmap;
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or ArgumentException || ex is OperationCanceledException && cancellation.IsCancellationRequested)
		{
			Logger.LogDebug(ex, "津波警報区域図を読み込めませんでした: {Uri}", uri);
			if (ReferenceEquals(_tsunamiMapCancellation, cancellation))
				_requestedHistoricalTsunamiMapUri = null;
		}
		finally
		{
			if (ReferenceEquals(Interlocked.CompareExchange(ref _tsunamiMapCancellation, null, cancellation), cancellation))
				IsHistoricalTsunamiMapLoading = false;
			cancellation.Dispose();
			OnPropertyChanged(nameof(IsHistoricalTsunamiMapUnavailable));
		}
	}

	private async Task LoadHistoricalTsunamiObservationImageAsync()
	{
		Interlocked.Exchange(ref _tsunamiObservationImageCancellation, null)?.Cancel();
		HistoricalTsunamiObservationBitmap?.Dispose();
		HistoricalTsunamiObservationBitmap = null;
		IsHistoricalTsunamiObservationImageLoading = false;
		OnPropertyChanged(nameof(HistoricalTsunamiObservationImageTitle));
		OnPropertyChanged(nameof(IsHistoricalTsunamiObservationImageUnavailable));
		if (_selectedHistoricalTsunamiObservationImageIndex < 0 || _selectedHistoricalTsunamiObservationImageIndex >= HistoricalTsunamiObservationImages.Count)
			return;
		var image = HistoricalTsunamiObservationImages[_selectedHistoricalTsunamiObservationImageIndex];
		var cancellation = new CancellationTokenSource();
		Interlocked.Exchange(ref _tsunamiObservationImageCancellation, cancellation)?.Cancel();
		IsHistoricalTsunamiObservationImageLoading = true;
		try
		{
			if (await _tsunamiArchiveService.FetchMapAsync(image.Source, cancellation.Token, CurrentHistoricalHypocenter) is not { Length: > 0 } bytes || cancellation.IsCancellationRequested)
				return;
			using var stream = new MemoryStream(bytes);
			var bitmap = new Bitmap(stream);
			if (cancellation.IsCancellationRequested || !ReferenceEquals(_tsunamiObservationImageCancellation, cancellation))
				bitmap.Dispose();
			else
				HistoricalTsunamiObservationBitmap = bitmap;
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or ArgumentException || ex is OperationCanceledException && cancellation.IsCancellationRequested)
		{
			Logger.LogDebug(ex, "津波潮位観測図を読み込めませんでした: {Uri}", image.Source);
		}
		finally
		{
			if (ReferenceEquals(Interlocked.CompareExchange(ref _tsunamiObservationImageCancellation, null, cancellation), cancellation))
				IsHistoricalTsunamiObservationImageLoading = false;
			cancellation.Dispose();
			OnPropertyChanged(nameof(IsHistoricalTsunamiObservationImageUnavailable));
		}
	}

	private void ResetHistoricalTsunamiArchive()
	{
		Interlocked.Exchange(ref _tsunamiArchiveCancellation, null)?.Cancel();
		Interlocked.Exchange(ref _tsunamiMapCancellation, null)?.Cancel();
		Interlocked.Exchange(ref _tsunamiObservationImageCancellation, null)?.Cancel();
		_historicalTsunamiArchive = null;
		_historicalTsunamiError = null;
		HistoricalTsunamiUpdates.Clear();
		HistoricalTsunamiObservations.Clear();
		HistoricalTsunamiObservationImages.Clear();
		_historicalTsunamiMap?.Dispose();
		_historicalTsunamiMap = null;
		_historicalTsunamiObservationBitmap?.Dispose();
		_historicalTsunamiObservationBitmap = null;
		_selectedHistoricalTsunamiUpdateIndex = -1;
		_selectedHistoricalTsunamiObservationImageIndex = 0;
		_requestedHistoricalTsunamiMapUri = null;
		IsHistoricalTsunamiLoading = false;
		IsHistoricalTsunamiMapLoading = false;
		IsHistoricalTsunamiObservationImageLoading = false;
		foreach (var name in new[] { nameof(CurrentHistoricalTsunamiUpdate), nameof(CurrentHistoricalTsunamiState), nameof(CurrentHistoricalTsunamiMapInfo), nameof(HistoricalTsunamiMap), nameof(HistoricalTsunamiObservationBitmap), nameof(IsHistoricalTsunamiMapLoading), nameof(IsHistoricalTsunamiObservationImageLoading), nameof(IsHistoricalTsunamiMapUnavailable), nameof(IsHistoricalTsunamiObservationImageUnavailable), nameof(IsHistoricalTsunamiLoading), nameof(HasHistoricalTsunamiArchive), nameof(HasHistoricalTsunamiMajorWarningAreas), nameof(HasHistoricalTsunamiWarningAreas), nameof(HasHistoricalTsunamiAdvisoryAreas), nameof(HasHistoricalTsunamiForecastAreas), nameof(HasHistoricalTsunamiAllAreasCleared), nameof(HistoricalTsunamiMajorWarningAreasText), nameof(HistoricalTsunamiWarningAreasText), nameof(HistoricalTsunamiAdvisoryAreasText), nameof(HistoricalTsunamiForecastAreasText), nameof(HistoricalTsunamiAreas), nameof(HasHistoricalTsunamiMap), nameof(HasHistoricalTsunamiCurrentUpdate), nameof(HasHistoricalTsunamiObservations), nameof(HasHistoricalTsunamiObservationImages), nameof(HistoricalTsunamiObservationImageTitle), nameof(SelectedHistoricalTsunamiObservationImageIndex), nameof(HistoricalTsunamiStatus), nameof(HistoricalTsunamiNoUpdateText) })
			OnPropertyChanged(name);
	}

	private void ProcessJmaXmlEew(string xml, DateTime time)
	{
		using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
		using var report = new JmaXmlDocument(stream);

		// サポート外であれば見なかったことにする
		if (report.Control.Title == "緊急地震速報配信テスト")
		{
			//Logger.LogInformation("dmdataから緊急地震速報のテスト電文を受信しました: {EventId} / {EditorialOffice}", report.Head.EventId, report.Control.EditorialOffice);
			return;
		}

		// 訓練･試験は今のところ非対応
		if (report.Control.Status != "通常")
			return;

		// 今のところ予報電文のみ対応
		if (report.Control.Title != "緊急地震速報（地震動予報）")
		{
			if (report.Control.Title == "緊急地震速報（警報）")
			{
				var earthquake2 = report.EarthquakeBody.Earthquake ?? throw new Exception("Earthquake 要素が見つかりません");
				var warningAreas2 = report.EarthquakeBody.Intensity?.Forecast?.Prefs.SelectMany(p => p.Areas.Where(a => a.Category?.Kind.Code == "19")).ToArray();
				EewController.UpdateWarning(new Models.Eew
				{
					Id = report.Head.EventId,
					Source = EewSource.Dmdata,
					DisplaySource = $"DM-D.S.S({report.Control.EditorialOffice}) 警報電文",
					ReceiveTime = time,
					SerialNo = int.Parse(report.Head.Serial),
					IsFinal = report.EarthquakeBody.NextAdvisory == "この情報をもって、緊急地震速報：最終報とします。",
					MaxIntensity = report.EarthquakeBody.Intensity?.Forecast?.ForecastIntFrom.ToJmaIntensity() ?? JmaIntensity.Unknown,
					IsIntensityOver = report.EarthquakeBody.Intensity?.Forecast?.ForecastIntTo == "over",
					Hypocenter = new EewHypocenter
					{
						OccurrenceTime = earthquake2.OriginTime?.DateTime ?? report.EarthquakeBody.Earthquake?.ArrivalTime?.DateTime ?? throw new Exception("OccurrenceTime が取得できません"),
						Place = earthquake2.Hypocenter.Area.Name,
						Location = CoordinateConverter.GetLocation(earthquake2.Hypocenter.Area.Coordinate.Value),
						Magnitude = earthquake2.Magnitude.TryGetFloatValue(out var m2) ? (float.IsNaN(m2) ? null : m2) : null,
						Depth = CoordinateConverter.GetDepth(earthquake2.Hypocenter.Area.Coordinate.Value) ?? -1,
						IsTemporary = earthquake2.Condition == "仮定震源要素",
					},

					IsWarning = true,
					WarningAreas = new EewWarningAreas
					{
						DisplaySource = "リプレイ 警報電文",
						SerialNo = int.Parse(report.Head.Serial),
						Codes = warningAreas2?.Select(a => a.Code).ToArray() ?? [],
						Names = EewAreaGroups.Compressor.Compress(warningAreas2?.Select(a => a.Name).ToArray() ?? []),
						IsWarningTelegram = true,
					},
				}, time);
				return;
			}
			//if (report.Control.Title != "緊急地震速報（予報）")
			//	Logger.LogWarning("dmdataからEEW予報以外の電文を受信しました: {Title}", report.Control.Title);
			return;
		}

		// 取消報
		if (report.Head.InfoType == "取消")
		{
			//Logger.LogInformation("dmdataからEEW取消報を受信しました: {EventId}", report.Head.EventId);
			EewController.Cancelled(report.Head.EventId, time);
			return;
		}
		//Logger.LogInformation("dmdataからEEWを受信しました: {EventId}", report.Head.EventId);

		var earthquake = report.EarthquakeBody.Earthquake ?? throw new Exception("Earthquake 要素が見つかりません");
		var warningAreas = report.EarthquakeBody.Intensity?.Forecast?.Prefs.SelectMany(p => p.Areas.Where(a => a.Category?.Kind.Code is "10" or "11" or "19")).ToArray();
		var eew = new Models.Eew
		{
			Id = report.Head.EventId,
			Source = EewSource.Dmdata,
			DisplaySource = $"リプレイ({report.Control.EditorialOffice})",
			ReceiveTime = time,
			SerialNo = int.Parse(report.Head.Serial),
			IsFinal = report.EarthquakeBody.NextAdvisory == "この情報をもって、緊急地震速報：最終報とします。",
			MaxIntensity = report.EarthquakeBody.Intensity?.Forecast?.ForecastIntFrom.ToJmaIntensity() ?? JmaIntensity.Unknown,
			IsIntensityOver = report.EarthquakeBody.Intensity?.Forecast?.ForecastIntTo == "over",
			// TODO LPGM
			Hypocenter = new EewHypocenter
			{
				OccurrenceTime = earthquake.OriginTime?.DateTime ?? report.EarthquakeBody.Earthquake?.ArrivalTime?.DateTime ?? throw new Exception("OccurrenceTime が取得できません"),
				Place = earthquake.Hypocenter.Area.Name,
				Location = CoordinateConverter.GetLocation(earthquake.Hypocenter.Area.Coordinate.Value),
				Magnitude = earthquake.Magnitude.TryGetFloatValue(out var m) ? (float.IsNaN(m) ? null : m) : null,
				Depth = CoordinateConverter.GetDepth(earthquake.Hypocenter.Area.Coordinate.Value) ?? -1,
				IsTemporary = earthquake.Condition == "仮定震源要素",
				Accuracy = new EewHypocenterAccuracy
				{
					IsLocked = earthquake.Hypocenter.Accuracy.EpicenterRank2 == 9,
					LocationAccuracy = earthquake.Hypocenter.Accuracy.EpicenterRank,
					DepthAccuracy = earthquake.Hypocenter.Accuracy.DepthRank,
					MagnitudeAccuracy = earthquake.Hypocenter.Accuracy.MagnitudeCalculationRank,
				},
			},
			IntensityForecastMap = report.EarthquakeBody.Intensity?.Forecast?.Prefs
				.SelectMany(p => p.Areas.Select(a => (a.Code, a.ForecastIntTo == "over" ? a.ForecastIntFrom.ToJmaIntensity() : a.ForecastIntTo.ToJmaIntensity())))
				.Where(a => a.Item2 != JmaIntensity.Unknown)
				.ToDictionary(k => k.Code, v => v.Item2),
			WarningAreas = (warningAreas?.Any() ?? false) ? new EewWarningAreas
			{
				DisplaySource = "リプレイ 予報電文",
				SerialNo = int.Parse(report.Head.Serial),
				Codes = warningAreas?.Select(a => a.Code).ToArray() ?? [],
				Names = EewAreaGroups.Compressor.Compress(warningAreas?.Select(a => a.Name).ToArray() ?? []),
			} : null,
			IsWarning = report.EarthquakeBody.Comments?.WarningCommentCode?.Contains("0201") ?? false,
		};

		EewController.Update(eew, time);
	}
}
