using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Map;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinEewViewer.Services;
using R3;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Series.KyoshinMonitor;
public class TimeshiftEarthquakeInformationHost : EarthquakeInformationHost
{
	private EewController EewController { get; set; }
	public EewPointForecastController PointForecastController { get; }
	private KyoshinMonitorWatchService KyoshinMonitorWatcher { get; }
	private TimerService TimerService { get; }

	internal bool IsRunning { get; private set; }
	private int TimeshiftSeconds { get; set; } = 0;

	private KyoshinEventStateTracker EventStateTracker { get; } = new();

	public override DateTime CurrentTime =>
		Config.Eew.SyncKyoshinMonitorPsWave ? KyoshinMonitorWatcher.CurrentDisplayTime : TimerService.CurrentTime.AddSeconds(-TimeshiftSeconds);

	public TimeshiftEarthquakeInformationHost(
		ILogger<TimeshiftEarthquakeInformationHost> logger,
		KyoshinMonitorSeries series,
		KyoshinEewViewerConfiguration config,
		TimerService timerService,
		NotificationService notificationService,
		SoundPlayerService soundPlayer,
		WorkflowService workflowService,
		ObservationPointsUpdateService observationPointsUpdateService
	) : base(true, config)
	{
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		TimerService = timerService;
		EewController = new(AppLog.Create<EewController>(), series, config, soundPlayer, workflowService, isReplay: true);
		PointForecastController = new(AppLog.Create<EewPointForecastController>(), config, EewController, timerService, () => CurrentTime);
		KyoshinMonitorWatcher = new(AppLog.Create<KyoshinMonitorWatchService>(), Config, EewController, observationPointsUpdateService);
		KyoshinMonitorWatcher.WarningMessageUpdated += m => WarningMessage = m;
		KyoshinMonitorWatcher.RealtimeDataParseProcessStarted += t => IsWorking = true;

		TimerService.DelayedTimerElapsed += (time) =>
		{
			if (!IsRunning)
				return;

			var shiftedTime = time.AddSeconds(-TimeshiftSeconds);
			KyoshinMonitorWatcher.TimerElapsed(shiftedTime).Wait();
		};
		TimerService.TimerElapsed += (time) =>
		{
			if (!IsRunning)
				return;

			var shiftedTime = time.AddSeconds(-TimeshiftSeconds);
			EewController.TimerElapsed(shiftedTime);
		};

		// EEW受信
		EewController.EewUpdated += (time, eews) =>
		{
			Eews = eews.OrderByDescending(eew => eew.Hypocenter?.OccurrenceTime).ToArray();

			RefreshForecastDisplay();

			UpateFocusPoint(time);
			OnEewUpdated(time, eews);
		};

		KyoshinMonitorWatcher.RealtimeDataUpdated += e =>
		{
			if (e.data != null)
				WarningMessage = null;
			IsWorking = false;
			CurrentDisplayTime = e.time;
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

			UpateFocusPoint(e.time);
			OnRealtimeDataUpdated(e);
		};

		// 全EEWソース受信失敗の判定
		Observable.CombineLatest(
				this.ObservePropertyChanged(x => x.Config, x => x.Eew, x => x.EnableKyoshinMonitor).AsUnitObservable(),
				this.ObservePropertyChanged(x => x.Config, x => x.KyoshinMonitor, x => x.ReceiveMode).AsUnitObservable())
			.Subscribe(e => {
				AllEewSourceFailed = !Config.Eew.EnableKyoshinMonitor || Config.KyoshinMonitor.ReceiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.None;
			});
	}

	public void Start(int timeshiftSeconds)
	{
		// タイムシフト開始
		TimeshiftSeconds = timeshiftSeconds;
		UpdateReplayDescription();
		IsRunning = true;

		Eews = [];
		KyoshinEvents = [];
		ShakeDetectedRegions = [];
		MapNavigationRequest = null;
		EewController.Clear();
		OnEewUpdated(DateTime.Now, []);
		KyoshinMonitorWatcher.ResetHistories();
		EventStateTracker.Clear();
		_ = KyoshinMonitorWatcher.Initalize();

		// 観測点から地域マッピングを構築
		KyoshinMonitorWatcher.RealtimeDataUpdated += BuildRegionMap;

		// 時刻ジャンプ(スリープ復帰など)時のリセット
		KyoshinMonitorWatcher.TimeJumpDetected += OnTimeJumpDetected;

		TimerService.StartMainTimer();
	}

	private void OnTimeJumpDetected(TimeSpan jump)
	{
		EventStateTracker.Clear();
		KyoshinEvents = [];
		ShakeDetectedRegions = [];
	}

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

	public void Stop()
	{
		IsRunning = false;
		// タイムシフト終了
		TimeshiftSeconds = 0;
		ReplayDescription = "";
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		if (IsRunning)
			UpdateReplayDescription();
	}

	private void UpdateReplayDescription()
	{
		var sb = new StringBuilder();
		var time = TimeSpan.FromSeconds(TimeshiftSeconds);
		if (time.TotalHours >= 1)
			sb.Append((int)time.TotalHours + LocalizedExtension.Get("TimeUnitHours"));
		if (time.Minutes > 0)
			sb.Append(time.Minutes + LocalizedExtension.Get("TimeUnitMinutes"));
		if (time.Seconds > 0)
			sb.Append(time.Seconds + LocalizedExtension.Get("TimeUnitSeconds"));
		sb.Append(LocalizedExtension.Get("TimeAgoSuffix"));

		ReplayDescription = string.Format(LocalizedExtension.Get("TimeshiftDescriptionFormat"), sb);
	}
}
