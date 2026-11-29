using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor;

public partial class ReplayFileEarthquakeInformationHost
{
	private readonly JmaStationWaveformService _waveformService = new(HistoricalReplayClient);
	private StationWaveformArchive? _stationWaveformArchive;
	private RealtimeObservationPoint[] _stationWaveformPoints = [];
	private (int Completed, int Total) _stationDownloadProgress;
	private DateTime _stationReadingsTime;

	[ObservableProperty]
	public partial bool IsStationWaveformReplay { get; private set; }
	partial void OnIsStationWaveformReplayChanged(bool value)
	{
		OnPropertyChanged(nameof(HistoricalReplayModeLabel));
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		OnPropertyChanged(nameof(ReplayDataSourceLabel));
	}

	[ObservableProperty]
	public partial StationWaveformReading[] StationWaveformReadings { get; private set; } = [];
	[ObservableProperty]
	public partial RegionIntensityReading[] RegionIntensityReadings { get; private set; } = [];
	public bool HasReplayStationReadings => StationWaveformReadings.Length > 0;
	public bool HasReplayObservedData => ObservationPoints.Any(p => p.LatestPga != null || p.LatestIntensity != null);
	public string ReplayMaximumPga => ObservationPoints.Where(p => p.LatestPga != null).OrderByDescending(p => p.LatestPga).FirstOrDefault() is { } point
		? $"{point.LatestPga:0.00} gal  {point.Name}" : "--";
	public string ReplayMaximumIntensity => ObservationPoints.Where(p => p.LatestIntensity != null).OrderByDescending(p => p.LatestIntensity).FirstOrDefault() is { } point
		? $"{point.LatestIntensity:0.00}  {point.Name}" : "--";
	public string ReplayMaximumPgaValue => ObservationPoints.Where(p => p.LatestPga != null).MaxBy(p => p.LatestPga)?.LatestPga is { } value ? $"{value:0.00}" : "--";
	public string ReplayMaximumPgaStation => ObservationPoints.Where(p => p.LatestPga != null).MaxBy(p => p.LatestPga)?.Name ?? "--";
	public string ReplayMaximumIntensityValue => ObservationPoints.Where(p => p.LatestIntensity != null).MaxBy(p => p.LatestIntensity)?.LatestIntensity is { } value ? $"{value:0.00}" : "--";
	public string ReplayMaximumIntensityStation => ObservationPoints.Where(p => p.LatestIntensity != null).MaxBy(p => p.LatestIntensity)?.Name ?? "--";
	public JmaIntensity ReplayMaximumJmaIntensity => ObservationPoints.Where(p => p.LatestIntensity != null).MaxBy(p => p.LatestIntensity)?.LatestIntensity?.ToJmaIntensity() ?? JmaIntensity.Unknown;
	public string ReplayDataSourceLabel => IsStationWaveformReplay
		? string.Format(LocalizedExtension.Get(_stationWaveformArchive is { LocalImportedStationCount: > 0 }
			? "HistoricalReplayWaveformCoverageWithLocal" : "HistoricalReplayWaveformCoverage"),
			_stationWaveformArchive?.JmaStationCount ?? 0,
			_stationWaveformArchive?.PublishedStationCount ?? _stationDownloadProgress.Total,
			_stationWaveformArchive?.LocalImportedStationCount ?? 0)
		: HistoricalReplayModeLabel;
	public string ReplayStationEmptyText => LocalizedExtension.Get(IsHistoricalReplayLoading ? "HistoricalReplayLoading" : "HistoricalReplayStationEmpty");
	public string ReplayMaximumIntensityLabel => LocalizedExtension.Get(IsStationWaveformReplay ? "HistoricalReplayPeakReference" : "HistoricalReplayPeakIntensity");
	public string ReplayStationIntensityLabel => LocalizedExtension.Get(IsStationWaveformReplay ? "HistoricalReplayReferenceColumn" : "HistoricalReplayStationIntensity");
	public string ReplayStationCoverage => string.Format(LocalizedExtension.Get("HistoricalReplayStationCoverage"),
		ObservationPoints.Count(p => p.LatestPga != null), ObservationPoints.Count(p => p.LatestIntensity != null), ObservationPoints.Length);
	public string ReplayIntensityHeading => LocalizedExtension.Get(IsStationWaveformReplay ? "HistoricalReferenceIntensity" : "MonitorModeRealtimeIntensity");
	public void RefreshReplayReadings()
	{
		_stationReadingsTime = DateTime.MinValue;
		RefreshReplayReadings(CurrentDisplayTime, ObservationPoints);
	}

	public string HistoricalReplayLoadingText => IsStationWaveformReplay && _stationDownloadProgress.Total > 0
		? string.Format(LocalizedExtension.Get("HistoricalStationWaveformProgress"), _stationDownloadProgress.Completed, _stationDownloadProgress.Total)
		: LocalizedExtension.Get("HistoricalReplayLoading");

	private string StationWaveformDataSummary => _stationWaveformArchive is not { } archive
		? LocalizedExtension.Get(IsHistoricalReplayLoading ? "HistoricalReplayLoading" : "HistoricalStationWaveformUnavailable")
		: string.Format(LocalizedExtension.Get("HistoricalStationWaveformSource"), archive.JmaStationCount, archive.PublishedStationCount, HistoricalReplayReportCount) +
			(archive.LocalImportedStationCount > 0 ? " " + string.Format(LocalizedExtension.Get("HistoricalStationWaveformLocalSource"), archive.LocalImportedStationCount) : "") +
			(archive.Stations.Any(s => s.HasTimingWarning) ? " " + LocalizedExtension.Get("HistoricalStationWaveformTimingWarning") : "");

	private void ClearStationWaveforms()
	{
		_stationWaveformArchive = null;
		_stationWaveformPoints = [];
		_stationDownloadProgress = default;
		_stationReadingsTime = DateTime.MinValue;
		StationWaveformReadings = [];
		IsStationWaveformReplay = false;
		OnPropertyChanged(nameof(HistoricalReplayLoadingText));
		RefreshReplayReadings(DateTime.MinValue, []);
	}

	private async Task<bool> StartStationWaveformReplayAsync(HistoricalReplayHypocenter hypocenter,
		Func<Task<JmaEewArchive?>> fetchReports, Task<JmaTsunamiArchive?> tsunamiArchiveTask, CancellationToken cancellationToken)
	{
		IsStationWaveformReplay = true;
		var progress = new Progress<(int Completed, int Total)>(value =>
		{
			if (cancellationToken.IsCancellationRequested || !IsStationWaveformReplay)
				return;
			_stationDownloadProgress = value;
			OnPropertyChanged(nameof(HistoricalReplayLoadingText));
			OnPropertyChanged(nameof(ReplayDataSourceLabel));
		});
		var waveformTask = _waveformService.FindAsync(hypocenter, progress, cancellationToken);
		var reportsTask = fetchReports();
		await Task.WhenAll(waveformTask, reportsTask, tsunamiArchiveTask);
		cancellationToken.ThrowIfCancellationRequested();
		if (await waveformTask is not { } archive)
		{
			WarningMessage = LocalizedExtension.Get("HistoricalStationWaveformUnavailable");
			OnPropertyChanged(nameof(HistoricalReplayDataSummary));
			return false;
		}
		_stationWaveformArchive = archive;
		_stationWaveformPoints = archive.Stations.Select(station => new RealtimeObservationPoint(new ObservationPointV2
		{
			Code = station.Code, Name = station.Name, Region = station.Region, Location = station.Location,
			Type = ObservationPointType.Unknown,
			Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
		})).ToArray();
		_historicalArchive = await reportsTask;
		_historicalTsunamiArchive = await tsunamiArchiveTask;
		_historicalReplayReports = (_historicalArchive?.Reports ?? [])
			.OrderBy(report => report.ReceiveTime)
			.ThenBy(report => report.SerialNo)
			.DistinctBy(report => (report.Id, report.SerialNo, report.IsWarningTelegram, report.IsCancelled, report.IsTrueCancelled))
			.ToArray();
		HistoricalReplayReportCount = _historicalReplayReports.Length;

		var start = new[] { archive.StartTime, hypocenter.OccurrenceTime.AddSeconds(-10),
			_historicalReplayReports.FirstOrDefault()?.ReceiveTime.AddSeconds(-5) ?? archive.StartTime }.Min();
		start = new DateTime(start.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, start.Kind);
		var end = new[] { archive.EndTime, _historicalReplayReports.LastOrDefault()?.ReceiveTime.AddSeconds(60) ?? archive.EndTime,
			Services.HistoricalTsunamiTimeline.GetReplayEndTime(archive.EndTime, _historicalTsunamiArchive?.Updates ?? []) }.Max();
		var timeline = new ReplayData[]
			{
				new SNPLogEntryReplayData { Time = start, Message = "Station waveform clock" },
				new SNPLogEntryReplayData { Time = end, Message = "Station waveform clock" },
			}
			.Concat(_historicalReplayReports.Select(report => (ReplayData)new KEViJsonReplayData
			{
				Time = report.ReceiveTime,
				Type = report.IsWarningTelegram
					? report.IsCancelled ? KEViJsonReplayData.JsonType.EewWarningCancelled : KEViJsonReplayData.JsonType.EewWarning
					: report.IsCancelled ? KEViJsonReplayData.JsonType.EewCancelled : KEViJsonReplayData.JsonType.Eew,
				Json = JsonSerializer.Serialize(report),
			}))
			.Concat(Services.HistoricalTsunamiTimeline.GetPublicationTimes(_historicalTsunamiArchive?.Updates ?? [])
				.Select(time => (ReplayData)new SNPLogEntryReplayData { Time = time, Message = "Historical tsunami update" }))
			.OrderBy(frame => frame.Time).ToArray();
		LoadedHeader = null;
		LoadedData = null;
		CurrentHeader = new ReplayFileHeader { SoftwareName = "KyoshinEewViewer JMA Station Waveform Replay", StartTime = start, EndTime = timeline[^1].Time };
		CurrentData = timeline;
		CurrentDisplayTime = start;
		Runner = new ReplayFileRunner(timeline) { SpeedMultiplier = SpeedMultiplier };
		AttachRunnerEvents(Runner);
		await InitializeReplayAsync();
		UpdateHistoricalTsunamiForTime(start);
		OnPropertyChanged(nameof(HistoricalTsunamiStatus));
		ApplyStationWaveforms(start);
		if (hypocenter.Location is { } location)
			MapNavigationRequest = new(new Rect(location.Latitude - 2, location.Longitude - 2, 4, 4));
		cancellationToken.ThrowIfCancellationRequested();
		WarningMessage = null;
		OnPropertyChanged(nameof(HistoricalReplayDataSummary));
		UpdateReplayDescription();
		Runner.Start();
		NotifyPlaybackChanged();
		return true;
	}

	private void ApplyStationWaveforms(DateTime time)
	{
		if (_stationWaveformArchive is not { } archive)
			return;
		for (var i = 0; i < archive.Stations.Length; i++)
		{
			var point = _stationWaveformPoints[i];
			point.LatestPga = archive.Stations[i].GetPga(time);
			point.LatestPgaColor = point.LatestPga is { } pga ? KyoshinMonitorDisplay.GetPgaColor(pga) : null;
			var intensity = archive.Stations[i].GetIntensity(time);
			point.Update(intensity is { } value ? KyoshinMonitorDisplay.GetIntensityColor(value) : null, intensity);
			point.HasValidHistory = point.LatestPga != null;
		}
		OnRealtimeDataUpdated((time, _stationWaveformPoints, []));
		if (time.Millisecond == 0)
			UpateFocusPoint(time, CurrentHistoricalHypocenter?.Location);
		RefreshReplayReadings(time, _stationWaveformPoints);
	}

	internal void RefreshReplayReadings(DateTime time, RealtimeObservationPoint[] points)
	{
		if (_stationReadingsTime == DateTime.MinValue || time < _stationReadingsTime || time - _stationReadingsTime >= TimeSpan.FromMilliseconds(500))
		{
			_stationReadingsTime = time;
			StationWaveformReadings = points.Where(p => IsStationWaveformReplay || p.LatestPga != null || p.LatestIntensity != null)
				.OrderByDescending(p => Config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.Pga ? p.LatestPga ?? -1000 : p.LatestIntensity ?? -1000)
				.ThenBy(p => p.Code, StringComparer.Ordinal)
				.Select(p => new StationWaveformReading(p.Name, p.LatestPga is { } pga ? $"{pga:0.00}" : "--",
					p.LatestIntensity is { } intensity ? $"{intensity:0.00}" : "--")).ToArray();
			RegionIntensityReadings = RegionIntensityAggregator.Build(points);
			foreach (var property in new[] { nameof(HasReplayStationReadings), nameof(HasReplayObservedData), nameof(ReplayMaximumPga), nameof(ReplayMaximumIntensity), nameof(ReplayStationCoverage), nameof(ReplayIntensityHeading),
				nameof(ReplayMaximumPgaValue), nameof(ReplayMaximumPgaStation), nameof(ReplayMaximumIntensityValue), nameof(ReplayMaximumIntensityStation),
				nameof(ReplayMaximumJmaIntensity), nameof(ReplayMaximumIntensityLabel), nameof(ReplayDataSourceLabel), nameof(ReplayStationIntensityLabel) })
				OnPropertyChanged(property);
		}
	}
}
