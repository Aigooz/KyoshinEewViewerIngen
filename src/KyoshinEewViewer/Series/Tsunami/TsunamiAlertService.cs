using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinEewViewer.Services;
using System;
using System.Collections.Generic;

namespace KyoshinEewViewer.Series.Tsunami;

internal sealed class TsunamiAlertService
{
	private readonly Func<string, Dictionary<string, string>, bool> _play;

	public TsunamiAlertService(SoundPlayerService player) : this(RegisterSounds(player)) { }

	internal TsunamiAlertService(Func<string, Dictionary<string, string>, bool> play) => _play = play;

	public void Play(TsunamiLevel previous, TsunamiLevel current, bool isReplay = false)
	{
		var level = current switch
		{
			TsunamiLevel.MajorWarning => "major",
			TsunamiLevel.Warning => "warn",
			TsunamiLevel.Advisory => "adv",
			TsunamiLevel.Forecast => "fore",
			_ => "none",
		};
		// Neither no-alert updates nor forecast-only endings should announce a warning cancellation.
		if (current == TsunamiLevel.None && previous is TsunamiLevel.None or TsunamiLevel.Forecast)
			level = "fore";

		var parameters = new Dictionary<string, string>
		{
			["lv"] = level,
			["sound"] = JQuakeSoundPreset.TsunamiFile(level),
			["mode"] = isReplay ? "replay" : "realtime",
		};
		var name = previous == TsunamiLevel.None && current == TsunamiLevel.None ? "Updated"
			: previous <= TsunamiLevel.None && current > TsunamiLevel.None ? "New"
			: previous > TsunamiLevel.None && current < previous ? "Downgrade"
			: current > previous ? "Upgrade" : "Updated";
		if (_play(name, parameters))
			return;

		if (name != "Updated" && _play("Updated", parameters))
			return;

		if (name != "New")
			_play("New", parameters);
	}

	private static Func<string, Dictionary<string, string>, bool> RegisterSounds(SoundPlayerService player)
	{
		var category = new SoundCategory("Tsunami", "津波情報");
		var sounds = new Dictionary<string, Sound>
		{
			["New"] = player.RegisterSound(category, "New", "津波情報の発表", "未発表状態から受信した際に鳴動します。\n{lv}: 警報種別 [fore, adv, warn, major]", new() { { "lv", "fore" }, { "sound", JQuakeSoundPreset.TsunamiFile("fore") } }),
			["Upgrade"] = player.RegisterSound(category, "Upgrade", "警報/注意報の更新", "より上位の警報/注意報が発表された際に鳴動します。\n{lv}: 更新後の警報種別 [fore, adv, warn, major]", new() { { "lv", "warn" }, { "sound", JQuakeSoundPreset.TsunamiFile("warn") } }),
			["Downgrade"] = player.RegisterSound(category, "Downgrade", "警報/注意報の解除", "最大の警報レベルが下がった時に鳴動します。\n{lv}: 解除後の警報種別 [none, fore, adv, warn, major]", new() { { "lv", "none" }, { "sound", JQuakeSoundPreset.TsunamiFile("none") } }),
			["Updated"] = player.RegisterSound(category, "Updated", "津波情報の更新", "発表・警報更新・解除の専用音声が再生できない場合に鳴動します。これも再生できない場合は「津波情報の発表」を使用します。\n{lv}: 最大の警報種別 [fore, adv, warn, major]", new() { { "lv", "adv" }, { "sound", JQuakeSoundPreset.TsunamiFile("adv") } }),
		};
		return (name, parameters) => sounds[name].PlayFromStart(parameters);
	}
}
