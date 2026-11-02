using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Services;
using System;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed class ObservationAlertService
{
	private readonly ObservationThresholdDetector _detector = new();
	private readonly Sound[] _intensity;
	private readonly Sound[] _pga;
	private readonly SoundPlayerService _player;

	public ObservationAlertService(SoundPlayerService player)
	{
		_player = player;
		var category = new SoundCategory("KyoshinMonitor", "強震モニタ");
		_intensity = [Register("Intensity1", "観測震度1以上"), Register("Intensity2", "観測震度2以上"), Register("Intensity5Lower", "観測震度5弱以上")];
		_pga = [Register("Pga8", "観測加速度8 gal以上"), Register("Pga200", "観測加速度200 gal以上")];
		Sound Register(string name, string label) => player.RegisterSound(category, name, label);
	}

	public void Reset() => _detector.Reset();
	public ObservationAlertService CreateReplayAlerts() => new(_player);

	public void Update(DateTime time, RealtimeObservationPoint[] points, bool isReplay = false)
	{
		double? maxIntensity = null, maxPga = null;
		foreach (var point in points)
		{
			if (point.IsSuspended || point.IsTmpDisabled)
				continue;
			if (point.LatestIntensity is { } intensity && double.IsFinite(intensity))
				maxIntensity = Math.Max(maxIntensity ?? intensity, intensity);
			if (point.LatestPga is { } pga && double.IsFinite(pga) && pga >= 0)
				maxPga = Math.Max(maxPga ?? pga, pga);
		}
		var triggered = _detector.Update(time, maxIntensity, maxPga);
		var parameters = new System.Collections.Generic.Dictionary<string, string> { { "mode", isReplay ? "replay" : "realtime" } };
		if (triggered.Intensity >= 0)
			_intensity[triggered.Intensity].Play(parameters);
		if (triggered.Pga >= 0)
			_pga[triggered.Pga].Play(parameters);
	}

	public static bool NeedsPga(KyoshinEewViewerConfiguration config)
		=> config.Sounds.TryGetValue("KyoshinMonitor", out var sounds)
			&& ((sounds.TryGetValue("Pga8", out var low) && low.Enabled)
				|| (sounds.TryGetValue("Pga200", out var high) && high.Enabled));
}
