using KyoshinEewViewer.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace KyoshinEewViewer.Services;

internal static class JQuakeSoundPreset
{
	internal const string Detection = "EEW1_地震检出.wav";
	internal const string Foreign = "海外で強い地震が発生しました.wav";
	internal const string Cancelled = "EEW_canceled_先ほどの緊急地震速報は取り消されました.wav";
	internal const string Warning = "EEW2_緊急地震速報です、強い揺れに警戒してください.wav";

	internal static string EarthquakeFile(string intensity) => intensity switch
	{
		"1" or "2" or "3" or "4" or "5-" or "5+" or "6-" or "6+" or "7"
			=> Path.Combine("info", "female", $"最大震度{intensity}の地震情報が発表されました.wav"),
		_ => Detection,
	};

	internal static string TsunamiFile(string level) => level switch
	{
		"adv" => "Tsunami_1_津波注意報が発表されました.wav",
		"warn" => "Tsunami_2_津波警報が発表されました.wav",
		"major" => "Tsunami_3_大津波警報が発表されました.wav",
		"none" => "Tsunami_lifted_すべての大津波警報、津波警報、津波注意報が解除されました.wav",
		_ => Detection,
	};

	internal sealed record Entry(string Category, string Event, string File, bool Enabled = true,
		string Group = "", int Priority = 0);

	internal static Entry[] Entries => [
		new("KyoshinMonitor", "WeakShakeDetected", Detection, false),
		new("KyoshinMonitor", "MediumShakeDetected", Detection, false),
		new("KyoshinMonitor", "StrongShakeDetected", Detection, false),
		new("KyoshinMonitor", "StrongerShakeDetected", Detection, false),
		new("KyoshinMonitor", "Intensity1", "Shindo0_阈值对应震度1.wav", Group: "JQuakeTone", Priority: 10),
		new("KyoshinMonitor", "Intensity2", "Shindo1_阈值对应震度2.wav", Group: "JQuakeTone", Priority: 20),
		new("KyoshinMonitor", "Intensity5Lower", "Shindo2_阈值对应震度5-.wav", Group: "JQuakeTone", Priority: 30),
		new("KyoshinMonitor", "Pga8", "PGA1_阈值对应加速度8gal.wav", Group: "JQuakeTone", Priority: 15),
		new("KyoshinMonitor", "Pga200", "PGA2_阈值对应加速度200gal.wav", Group: "JQuakeTone", Priority: 35),
		new("Eew", "EewReceived", Detection, Group: "JQuakeTone", Priority: 5),
		new("Eew", "EewBeginReceived", Detection, Group: "JQuakeTone", Priority: 5),
		new("Eew", "EewFinalReceived", Detection, Group: "JQuakeTone", Priority: 5),
		new("Eew", "EewCanceled", Cancelled, Group: "JQuakeSpeech", Priority: 90),
		new("Eew", "EewWarningAnnounced", Warning, Group: "JQuakeSpeech", Priority: 80),
		new("Earthquake", "Updated", "{sound}", Group: "JQuakeSpeech", Priority: 10),
		new("Earthquake", "IntensityUpdated", "{sound}", Group: "JQuakeSpeech", Priority: 10),
		new("Earthquake", "ForeignUpdated", Path.Combine("info", "female", Foreign), Group: "JQuakeSpeech", Priority: 10),
		new("Tsunami", "New", "{sound}", Group: "JQuakeSpeech", Priority: 100),
		new("Tsunami", "Upgrade", "{sound}", Group: "JQuakeSpeech", Priority: 100),
		new("Tsunami", "Downgrade", "{sound}", Group: "JQuakeSpeech", Priority: 100),
		new("Tsunami", "Updated", "{sound}", Group: "JQuakeSpeech", Priority: 100),
	];

	internal static bool Apply(KyoshinEewViewerConfiguration config, string baseDirectory)
	{
		var directory = Path.Combine(baseDirectory, "sounds", "JQuake", "jp");
		if (config.Audio.JQuakeAnnotatedPresetVersion >= 1 || !File.Exists(Path.Combine(directory, Warning)))
			return false;
		// This is an opt-in migration of an existing local JQuake installation, not a global default.
		var optedIn = false;
		foreach (var category in config.Sounds.Values)
			foreach (var sound in category.Values)
				optedIn |= sound.FilePath.Contains("JQuake", StringComparison.OrdinalIgnoreCase);
		if (!optedIn)
			return false;
		foreach (var entry in Entries)
		{
			if (!config.Sounds.TryGetValue(entry.Category, out var category))
				config.Sounds[entry.Category] = category = new();
			if (!category.TryGetValue(entry.Event, out var sound))
				category[entry.Event] = sound = new();
			sound.FilePath = Path.Combine(directory, entry.File);
			sound.Enabled = entry.Enabled;
			sound.AllowMultiPlay = false;
			sound.ExclusiveGroup = entry.Group;
			sound.PlaybackPriority = entry.Priority;
		}
		config.Audio.JQuakeAnnotatedPresetVersion = 1;
		return true;
	}
}
