using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinMonitorLib;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Eew = KyoshinEewViewer.Series.KyoshinMonitor.Models.Eew;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

/// <summary>
/// 実受信したEEWを、通常の過去再生で使うJMA互換アーカイブへ逐次保存する。
/// </summary>
internal sealed class RealtimeEewArchiveRecorder : IAsyncDisposable
{
	private const string RealtimeArchivePrefix = "eew-realtime-";
	private readonly ILogger _logger;
	private readonly HistoricalReplayDataStore _dataStore;
	private readonly object _lock = new();
	private readonly Dictionary<string, EventArchive> _events = new(StringComparer.Ordinal);
	private readonly SemaphoreSlim _writeGate = new(1, 1);
	private EewController? _controller;
	private CancellationTokenSource _cancellation = new();
	private Task _flushTask = Task.CompletedTask;
	private bool _started;
	private bool _disposed;

	public RealtimeEewArchiveRecorder(ILogger<RealtimeEewArchiveRecorder> logger, HistoricalReplayDataStore? dataStore = null)
	{
		_logger = logger;
		_dataStore = dataStore ?? HistoricalReplayDataStore.Default;
	}

	public void Attach(EewController controller)
	{
		lock (_lock)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_controller == null)
			{
				_controller = controller;
				controller.EewReportReceived += OnEewReportReceived;
			}
			if (_started)
				return;
			_started = true;
			_cancellation = new();
			_flushTask = FlushLoopAsync(_cancellation.Token);
		}
	}

	private void OnEewReportReceived(DateTime time, Models.Eew eew, bool isWarningTelegram)
		=> Record(time, eew, isWarningTelegram);

	internal void Record(DateTime time, Models.Eew eew, bool isWarningTelegram)
	{
		if (eew.Hypocenter is not { } hypocenter || hypocenter.OccurrenceTime == default)
		{
			_logger.LogDebug("EEW archive skipped because hypocenter is unavailable: {Id}", eew.Id);
			return;
		}
		var report = eew with
		{
			ReceiveTime = time,
			IsWarningTelegram = eew.IsWarningTelegram || isWarningTelegram,
		};
		var envelope = new HistoricalReplayHypocenter(
			hypocenter.OccurrenceTime,
			hypocenter.Place,
			hypocenter.Location,
			hypocenter.Magnitude is > 0 ? hypocenter.Magnitude : null,
			hypocenter.Depth,
			eew.MaxIntensity);

		lock (_lock)
		{
			if (_disposed)
				return;
			if (!_events.TryGetValue(eew.Id, out var archive))
			{
				archive = new EventArchive(eew.Id, envelope, []);
				_events[eew.Id] = archive;
			}
			else
				archive.UpdateEnvelope(envelope);

			// 同じ報を複数ソースから受信しても、状態を表す部分が同一なら重複として扱う。
			archive.Reports.RemoveAll(existing =>
				existing.SerialNo == report.SerialNo &&
				existing.ReceiveTime == report.ReceiveTime &&
				existing.IsCancelled == report.IsCancelled &&
				existing.IsTrueCancelled == report.IsTrueCancelled &&
				existing.IsWarningTelegram == report.IsWarningTelegram);
			archive.Reports.Add(report);
			archive.MarkDirty();
		}
	}

	internal static string ArchiveFilename(string eventId)
		=> RealtimeArchivePrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(eventId))) + ".json.gz";

	internal async Task FlushAsync(CancellationToken token = default)
	{
		await _writeGate.WaitAsync(token).ConfigureAwait(false);
		try
		{
			EventArchiveSnapshot[] archives;
			lock (_lock)
			{
				archives = _events.Values
					.Where(archive => archive.Dirty && archive.Reports.Count > 0)
					.Select(archive => archive.Snapshot())
					.ToArray();
			}
			foreach (var archive in archives)
			{
				var saved = await _dataStore.WriteRealtimeEewArchiveAsync(
					archive.Hypocenter,
					new JmaEewArchive(new Uri("app://realtime-eew/" + Uri.EscapeDataString(archive.Id)), archive.Reports),
					token).ConfigureAwait(false);
				if (!saved)
				{
					_logger.LogWarning("EEW archive couldn't be written: {Id} {OccurrenceTime}", archive.Id, archive.Hypocenter.OccurrenceTime);
					continue;
				}
				lock (_lock)
				{
					if (_events.TryGetValue(archive.Id, out var current) && current.Revision == archive.Revision)
						current.Dirty = false;
				}
				_logger.LogDebug("EEW archive updated: {Id} {Count} reports", archive.Id, archive.Reports.Length);
			}
		}
		finally
		{
			_writeGate.Release();
		}
	}

	private async Task FlushLoopAsync(CancellationToken token)
	{
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
		try
		{
			while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
			{
				try { await FlushAsync(token).ConfigureAwait(false); }
				catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
				catch (Exception ex) { _logger.LogWarning(ex, "Failed to flush the realtime EEW archive."); }
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
	}

	public async ValueTask DisposeAsync()
	{
		Task flushTask;
		lock (_lock)
		{
			if (_disposed)
				return;
			_disposed = true;
			if (_controller is { } controller)
			{
				controller.EewReportReceived -= OnEewReportReceived;
				_controller = null;
			}
			if (!_started)
			{
				_writeGate.Dispose();
				_cancellation.Dispose();
				return;
			}
			_started = false;
			_cancellation.Cancel();
			flushTask = _flushTask;
		}
		try { await flushTask.ConfigureAwait(false); }
		catch (OperationCanceledException) { }
		await FlushAsync().ConfigureAwait(false);
		_cancellation.Dispose();
		_writeGate.Dispose();
	}

	private sealed class EventArchive(string id, HistoricalReplayHypocenter hypocenter, List<Models.Eew> reports)
	{
		public string Id { get; } = id;
		public HistoricalReplayHypocenter Hypocenter { get; private set; } = hypocenter;
		public List<Models.Eew> Reports { get; } = reports;
		public int Revision { get; private set; }
		public bool Dirty { get; set; }

		public void MarkDirty()
		{
			Revision++;
			Dirty = true;
		}

		public void UpdateEnvelope(HistoricalReplayHypocenter next)
			=> Hypocenter = new(
				Hypocenter.OccurrenceTime,
				string.IsNullOrWhiteSpace(Hypocenter.Place) ? next.Place : Hypocenter.Place,
				Hypocenter.Location ?? next.Location,
				Hypocenter.Magnitude ?? next.Magnitude,
				Hypocenter.Depth >= 0 ? Hypocenter.Depth : next.Depth,
				Hypocenter.Intensity is not JmaIntensity.Unknown and not JmaIntensity.Error ? Hypocenter.Intensity : next.Intensity);

		public EventArchiveSnapshot Snapshot()
		{
			Revision++;
			return new(Id, Hypocenter, Reports
				.OrderBy(report => report.ReceiveTime)
				.ThenBy(report => report.SerialNo)
				.ThenBy(report => report.IsWarningTelegram)
				.ThenBy(report => report.IsCancelled)
				.ThenBy(report => report.IsTrueCancelled)
				.ToArray(), Revision);
		}
	}

	private sealed record EventArchiveSnapshot(string Id, HistoricalReplayHypocenter Hypocenter, Models.Eew[] Reports, int Revision);
}
