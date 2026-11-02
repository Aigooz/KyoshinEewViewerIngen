using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Core.Models.EarthquakeReplay;

public class ReplayFileRunner
{
	private sealed record ReplayFrame(DateTime Time, ReplayData[] Data);

	private readonly ReplayFrame[] _frames;
	private readonly object _sync = new();
	private readonly Stopwatch _stopwatch = new();
	private Task _runnerTask = Task.CompletedTask;
	private DateTime _clockTime;
	private DateTime? _seekTarget;
	private int _nextFrameIndex;
	private float _speedMultiplier = 1;
	private bool _started;
	private bool _isPlaying;
	private bool _finished;
	private bool _stopRequested;
	private long _lastPublishedSecondTicks;

	public ReplayFileRunner(IEnumerable<ReplayData> data)
	{
		_frames = data
			.GroupBy(item => item.Time)
			.OrderBy(group => group.Key)
			.Select(group => new ReplayFrame(group.Key, group.ToArray()))
			.ToArray();
	}

	public event Action<DateTime, ReplayData[]>? DataArrived;
	public event Action<DateTime>? Finished;
	public event Action<DateTime>? TimeUpdated;
	public event Action<DateTime>? Seeked;

	public bool IsPlaying { get { lock (_sync) return _isPlaying; } }
	public bool IsPaused { get { lock (_sync) return _started && !_isPlaying && !_finished && !_stopRequested; } }
	public bool IsFinished { get { lock (_sync) return _finished; } }
	public DateTime StartTime => _frames.Length == 0 ? DateTime.MinValue : _frames[0].Time;
	public DateTime EndTime => _frames.Length == 0 ? DateTime.MinValue : _frames[^1].Time;

	public DateTime CurrentTime
	{
		get {
			lock (_sync)
			{
				var time = _isPlaying ? _clockTime + TimeSpan.FromTicks((long)(_stopwatch.Elapsed.Ticks * _speedMultiplier)) : _clockTime;
				return time > EndTime ? EndTime : time;
			}
		}
	}

	public float SpeedMultiplier
	{
		get { lock (_sync) return _speedMultiplier; }
		set {
			lock (_sync)
			{
				if (_isPlaying)
					UpdateClockLocked();
				_speedMultiplier = Math.Clamp(value, 0.1f, 30f);
				if (_isPlaying)
					_stopwatch.Restart();
			}
		}
	}

	public void Start()
	{
		lock (_sync)
		{
			if (_started || _frames.Length == 0 || _stopRequested)
				return;
			_started = true;
			_isPlaying = true;
			_clockTime = StartTime;
			_nextFrameIndex = 0;
			_lastPublishedSecondTicks = StartTime.Ticks / TimeSpan.TicksPerSecond;
			_stopwatch.Restart();
			_runnerTask = Task.Run(RunAsync);
		}
	}

	public void Pause()
	{
		DateTime time;
		lock (_sync)
		{
			if (!_isPlaying)
				return;
			UpdateClockLocked();
			_isPlaying = false;
			_stopwatch.Stop();
			time = _clockTime;
		}
		TimeUpdated?.Invoke(time);
	}

	public void Resume()
	{
		lock (_sync)
		{
			if (!_started || _isPlaying || _stopRequested || _frames.Length == 0)
				return;
			var restartRunner = false;
			if (_finished)
			{
				_clockTime = StartTime;
				_nextFrameIndex = 0;
				_finished = false;
				_seekTarget = StartTime;
				_lastPublishedSecondTicks = StartTime.Ticks / TimeSpan.TicksPerSecond;
				restartRunner = true;
			}
			_isPlaying = true;
			_stopwatch.Restart();
			if (restartRunner || _runnerTask.IsCompleted)
				_runnerTask = Task.Run(RunAsync);
		}
	}

	public void Seek(DateTime time)
	{
		lock (_sync)
		{
			if (!_started || _frames.Length == 0 || _stopRequested)
				return;
			var restartRunner = _finished;
			_clockTime = time < StartTime ? StartTime : time > EndTime ? EndTime : time;
			_seekTarget = _clockTime;
			_finished = false;
			_lastPublishedSecondTicks = _clockTime.Ticks / TimeSpan.TicksPerSecond;
			if (_isPlaying)
				_stopwatch.Restart();
			if (restartRunner || _runnerTask.IsCompleted)
				_runnerTask = Task.Run(RunAsync);
		}
	}

	public async Task StopAsync()
	{
		lock (_sync)
		{
			_stopRequested = true;
			_isPlaying = false;
			_stopwatch.Stop();
		}
		await _runnerTask.ConfigureAwait(false);
	}

	private async Task RunAsync()
	{
		while (true)
		{
			DateTime? emitTime = null;
			ReplayData[]? emitData = null;
			bool finish = false;
			DateTime? seekedTime = null;

			lock (_sync)
			{
				if (_stopRequested)
					return;

				if (_seekTarget is { } seekTarget)
				{
					var frameIndex = Array.FindLastIndex(_frames, frame => frame.Time <= seekTarget);
					if (frameIndex < 0)
						frameIndex = 0;
					_nextFrameIndex = Math.Min(frameIndex + 1, _frames.Length);
					_clockTime = seekTarget;
					_seekTarget = null;
					emitTime = seekTarget;
					emitData = _frames[frameIndex].Data;
					seekedTime = seekTarget;
				}
				else if (_isPlaying && !_finished)
				{
					UpdateClockLocked();
					if (_nextFrameIndex >= _frames.Length && _clockTime >= EndTime)
					{
						_clockTime = EndTime;
						_isPlaying = false;
						_finished = true;
						_stopwatch.Stop();
						finish = true;
					}
					else if (_nextFrameIndex < _frames.Length && _frames[_nextFrameIndex].Time <= _clockTime)
					{
						var frame = _frames[_nextFrameIndex++];
						emitTime = frame.Time;
						emitData = frame.Data;
						_lastPublishedSecondTicks = frame.Time.Ticks / TimeSpan.TicksPerSecond;
					}
					else if (_clockTime >= EndTime)
					{
						_clockTime = EndTime;
						_isPlaying = false;
						_finished = true;
						_stopwatch.Stop();
						finish = true;
					}
					else if (_clockTime.Ticks / TimeSpan.TicksPerSecond > _lastPublishedSecondTicks)
					{
						_lastPublishedSecondTicks = _clockTime.Ticks / TimeSpan.TicksPerSecond;
						emitTime = new DateTime(_lastPublishedSecondTicks * TimeSpan.TicksPerSecond, _clockTime.Kind);
					}
				}
			}

			if (finish)
			{
				Finished?.Invoke(CurrentTime);
				TimeUpdated?.Invoke(CurrentTime);
				return;
			}
			if (seekedTime is { } seeked)
				Seeked?.Invoke(seeked);
			if (emitData is { } data && emitTime is { } dataTime)
			{
				DataArrived?.Invoke(dataTime, data);
				TimeUpdated?.Invoke(dataTime);
				continue;
			}
			if (emitTime is { } timeToPublish)
			{
				DataArrived?.Invoke(timeToPublish, []);
				TimeUpdated?.Invoke(timeToPublish);
			}
			else if (IsPlaying)
				TimeUpdated?.Invoke(CurrentTime);

			await Task.Delay(100).ConfigureAwait(false);
		}
	}

	private void UpdateClockLocked()
	{
		_clockTime += TimeSpan.FromTicks((long)(_stopwatch.Elapsed.Ticks * _speedMultiplier));
		if (_clockTime > EndTime)
			_clockTime = EndTime;
		_stopwatch.Restart();
	}
}
