using System;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

// Missing samples never count as calm. Rearm only after ten seconds of measured calm.
internal sealed class ObservationThresholdDetector
{
	private readonly ThresholdState _intensity = new([0.5, 1.5, 4.5]);
	private readonly ThresholdState _pga = new([8, 200]);
	private DateTime? _lastTime;

	public (int Intensity, int Pga) Update(DateTime time, double? intensity, double? pga)
	{
		if (_lastTime is { } last)
		{
			if (time == last)
				return (-1, -1);
			if (time < last || time - last > TimeSpan.FromSeconds(30))
				Reset();
		}
		_lastTime = time;
		return (_intensity.Update(time, intensity), _pga.Update(time, pga));
	}

	public void Reset()
	{
		_lastTime = null;
		_intensity.Reset();
		_pga.Reset();
	}

	private sealed class ThresholdState(double[] thresholds)
	{
		private int _peak = -1;
		private DateTime? _calmSince;

		public int Update(DateTime time, double? sample)
		{
			if (sample is not { } value || !double.IsFinite(value))
			{
				_calmSince = null;
				return -1;
			}
			if (value < thresholds[0] * 0.8)
			{
				_calmSince ??= time;
				if (time - _calmSince >= TimeSpan.FromSeconds(10))
					_peak = -1;
				return -1;
			}
			_calmSince = null;
			var level = Array.FindLastIndex(thresholds, threshold => value >= threshold);
			if (level <= _peak)
				return -1;
			_peak = level;
			return level;
		}

		public void Reset() { _peak = -1; _calmSince = null; }
	}
}
