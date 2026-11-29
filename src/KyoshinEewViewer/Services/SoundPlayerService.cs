using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Services.Audio;
using R3;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services;

/// <summary>
/// 音声を再生するサービス
/// </summary>
public class SoundPlayerService
{
	internal KyoshinEewViewerConfiguration Config { get; }

	/// <summary>
	/// 利用可能かどうか
	/// </summary>
	public bool IsAvailable { get; }
#if DEBUG
	public Sound TestSound { get; }
#endif
	internal ILogger Logger { get; }
	internal IAudioBackend Backend { get; }
	private readonly IDisposable _audioSettingSubscription;

	public SoundPlayerService(
		KyoshinEewViewerConfiguration config,
		ILogger<SoundPlayerService> logger,
		IAudioBackend? backend = null)
	{
		Config = config;
		Logger = logger;
		Backend = backend ?? NullAudioBackend.Instance;
		if (JQuakeSoundPreset.Apply(config, AppContext.BaseDirectory))
			ConfigurationLoader.Save(config);

		IsAvailable = Backend.IsAvailable;
		_audioSettingSubscription = Observable.Merge(
			Config.Audio.ObservePropertyChanged(x => x.GlobalVolume).AsUnitObservable(),
			Config.Audio.ObservePropertyChanged(x => x.IsMuted).AsUnitObservable())
			.Subscribe(_ => ApplyGlobalVolume());
#if DEBUG
		TestSound = RegisterSound(
			new SoundCategory("Test", "テスト"),
			"TestPlay",
			"揺れ検出(震度1未満)",
			"{test}: 奇数秒|偶数秒\n{!test}: testを反転したもの",
			new()
			{
				{ "test", "奇数秒" },
				{ "!test", "偶数秒" },
			}
		);
#endif
	}
	~SoundPlayerService()
	{
		DisposeItems();
		_audioSettingSubscription.Dispose();
		Backend.Dispose();
	}

	private Dictionary<SoundCategory, List<Sound>> Sounds { get; } = [];
	internal object PlaybackLock { get; } = new();
	private readonly Dictionary<string, (IAudioPlayback Playback, string Path, int Priority)> _exclusivePlayback = [];

	internal double EffectiveVolume => Config.Audio.IsMuted ? 0 : Math.Clamp(Config.Audio.GlobalVolume, 0, 1);

	private void ApplyGlobalVolume()
	{
		foreach (var sound in Sounds.Values.SelectMany(s => s))
			sound.ApplyGlobalVolume();
	}

	internal bool SuppressGroupedPlayback(string group, string path, int priority)
	{
		if (string.IsNullOrEmpty(group) || !_exclusivePlayback.TryGetValue(group, out var active)
			|| !active.Playback.IsActive)
			return false;
		return SoundPlaybackPolicy.Suppress(active.Path, active.Priority, path, priority);
	}

	internal bool TryRestartGroupedPlayback(string group, string path, int priority, double volume)
	{
		if (string.IsNullOrEmpty(group) || !_exclusivePlayback.TryGetValue(group, out var active)
			|| !active.Playback.IsActive
			|| !SoundPlaybackPolicy.Restart(active.Path, active.Priority, path, priority))
			return false;
		return active.Playback.Restart(Math.Clamp(volume, 0, 1) * EffectiveVolume);
	}

	internal void BeginGroupedPlayback(string group, string path, int priority, IAudioPlayback playback)
	{
		if (string.IsNullOrEmpty(group))
			return;
		if (_exclusivePlayback.TryGetValue(group, out var active) && active.Playback != playback)
			active.Playback.Stop();
		_exclusivePlayback[group] = (playback, path, priority);
	}
	public IReadOnlyDictionary<SoundCategory, List<Sound>> RegisteredSounds => Sounds;

	public async Task<bool> PlayAsync(string path, double volume, bool waitToEnd)
	{
		if (!IsAvailable)
		{
			Logger.LogWarning("音声を再生できません。オーディオバックエンドが利用できません。 Path:{Path}", path);
			return false;
		}

		var playback = Backend.Create(path);
		if (playback == null)
		{
			Logger.LogWarning("音声ストリームの作成に失敗しました。 Exists:{Exists} Path:{Path}", File.Exists(path), path);
			return false;
		}

		if (!playback.Play(Math.Clamp(volume, 0, 1) * EffectiveVolume))
		{
			Logger.LogWarning("音声の再生開始に失敗しました。 Path:{Path}", path);
			playback.Dispose();
			return false;
		}
		if (waitToEnd)
		{
			try
			{
				await playback.WaitForEndAsync();
			}
			finally
			{
				playback.Dispose();
			}
			return true;
		}
		_ = Task.Run(async () =>
		{
			try
			{
				await playback.WaitForEndAsync();
			}
			catch
			{
				// The player owns its native error state.
			}
			finally
			{
				playback.Dispose();
			}
		});
		return true;
	}

	public Sound RegisterSound(SoundCategory category, string name, string displayName, string? description = null, Dictionary<string, string>? exampleParameter = null)
	{
		if (Sounds.TryGetValue(category, out var sounds))
		{
			var sound = sounds.FirstOrDefault(s => s.Name == name);
			if (sound is not null)
				return sound;
			sound = new(this, category, name, displayName, description, exampleParameter);
			sounds.Add(sound);
			return sound;
		}
		var sound2 = new Sound(this, category, name, displayName, description, exampleParameter);
		Sounds.Add(category, [sound2]);
		return sound2;
	}

	public void DisposeItems()
	{
		_exclusivePlayback.Clear();
		foreach (var s in Sounds.SelectMany(s => s.Value).ToArray())
			s.Dispose();
		Sounds.Clear();
	}
}

public record struct SoundCategory(string Name, string DisplayName)
{
	public string LocalizedDisplayName
	{
		get
		{
			var key = $"SoundCategory{Name}";
			var localized = LocalizedExtension.Get(key);
			return localized == key ? DisplayName : localized;
		}
	}
}
public class Sound : IDisposable
{
	internal Sound(SoundPlayerService service, SoundCategory parentCategory, string name, string displayName, string? description, IDictionary<string, string>? exampleParameter)
	{
		Service = service;
		ParentCategory = parentCategory;
		Name = name;
		DisplayName = displayName;
		Description = description;
		ExampleParameter = exampleParameter;
	}

	private SoundPlayerService Service { get; }
	public SoundCategory ParentCategory { get; }
	public string Name { get; }
	public string DisplayName { get; }
	public string? Description { get; }
	public string LocalizedDisplayName => GetLocalizedValue(GetDisplayNameResourceKey(), DisplayName);
	public string? LocalizedDescription => GetLocalizedValue(GetDescriptionResourceKey(), Description);
	public IDictionary<string, string>? ExampleParameter { get; }

	private string GetLocalizedValue(string? key, string? fallback)
	{
		if (key == null)
			return fallback ?? "";
		var localized = LocalizedExtension.Get(key);
		return localized == key ? fallback ?? "" : localized;
	}

	private string? GetDisplayNameResourceKey() => (ParentCategory.Name, Name) switch
	{
		("Test", _) => "SoundTestName",
		("Earthquake", "Updated") => "SoundEarthquakeUpdated",
		("Earthquake", "IntensityUpdated") => "SoundEarthquakeIntensityUpdated",
		("Earthquake", "TrainingUpdated") => "SoundEarthquakeTrainingUpdated",
		("Earthquake", "ForeignUpdated") => "SoundEarthquakeForeignUpdated",
		("KyoshinMonitor", "Intensity1") => "SoundObservedIntensity1",
		("KyoshinMonitor", "Intensity2") => "SoundObservedIntensity2",
		("KyoshinMonitor", "Intensity5Lower") => "SoundObservedIntensity5Lower",
		("KyoshinMonitor", "Pga8") => "SoundObservedPga8",
		("KyoshinMonitor", "Pga200") => "SoundObservedPga200",
		("KyoshinMonitor", "WeakShakeDetected") => "SoundKyoshinWeak",
		("KyoshinMonitor", "MediumShakeDetected") => "SoundKyoshinMedium",
		("KyoshinMonitor", "StrongShakeDetected") => "SoundKyoshinStrong",
		("KyoshinMonitor", "StrongerShakeDetected") => "SoundKyoshinStronger",
		("Eew", "EewReceived") => "SoundEewReceived",
		("Eew", "EewBeginReceived") => "SoundEewFirstReceived",
		("Eew", "EewFinalReceived") => "SoundEewFinalReceived",
		("Eew", "EewCanceled") => "SoundEewCanceled",
		("Eew", "EewWarningAnnounced") => "SoundEewWarning",
		("Tsunami", "New") => "SoundTsunamiNew",
		("Tsunami", "Upgrade") => "SoundTsunamiUpgrade",
		("Tsunami", "Downgrade") => "SoundTsunamiDowngrade",
		("Tsunami", "Updated") => "SoundTsunamiUpdated",
		("Qzss", "Received") => "SoundQzssReceived",
		("Qzss", "GroupAdded") => "SoundQzssGroupAdded",
		("Qzss", "NankaiTroughCompleted") => "SoundQzssNankaiCompleted",
		("Lightning", "Arrival") => "SoundLightningArrival",
		_ => null,
	};

	private string? GetDescriptionResourceKey() => (ParentCategory.Name, Name) switch
	{
		("Test", _) => "SoundTestDescription",
		("Earthquake", _) => "SoundEarthquakeIntensityDescription",
		("KyoshinMonitor", "Intensity1" or "Intensity2" or "Intensity5Lower" or "Pga8" or "Pga200") => "SoundObservationThresholdDescription",
		("KyoshinMonitor", "WeakShakeDetected") => "SoundKyoshinDescription",
		("KyoshinMonitor", _) => "SoundKyoshinIntensityDescription",
		("Eew", "EewReceived" or "EewFinalReceived") => "SoundEewIntensityDescription",
		("Eew", "EewBeginReceived") => "SoundEewFirstIntensityDescription",
		("Eew", "EewWarningAnnounced") => "SoundEewWarningDescription",
		("Tsunami", "New") => "SoundTsunamiNewDescription",
		("Tsunami", "Upgrade") => "SoundTsunamiUpgradeDescription",
		("Tsunami", "Downgrade") => "SoundTsunamiDowngradeDescription",
		("Tsunami", "Updated") => "SoundTsunamiUpdatedDescription",
		("Qzss", "Received") => "SoundQzssReceivedDescription",
		("Qzss", "GroupAdded") => "SoundQzssGroupAddedDescription",
		("Qzss", "NankaiTroughCompleted") => "SoundQzssNankaiCompletedDescription",
		_ => null,
	};

	// 設定を取得する 存在しなければ項目を作成する
	public KyoshinEewViewerConfiguration.SoundConfig Config
	{
		get {
			KyoshinEewViewerConfiguration.SoundConfig? config;
			if (!Service.Config.Sounds.TryGetValue(ParentCategory.Name, out var sounds))
			{
				config = new();
				Service.Config.Sounds[ParentCategory.Name] = new() { { Name, config } };
				return config;
			}
			if (sounds.TryGetValue(Name, out config))
				return config;

			return sounds[Name] = new();
		}
	}

	private string? LoadedFilePath { get; set; }
	private IAudioPlayback? Playback { get; set; }

	private bool IsDisposed { get; set; }

	/// <summary>
	/// 音声を再生する
	/// </summary>
	public bool Play() => Play(null);

	/// <summary>
	/// 音声を再生する (設定画面の Command バインド用)
	/// </summary>
	/// <remarks>
	/// オーバーロードを持つ <see cref="Play()"/> を XAML から直接バインドすると
	/// コンパイル済みバインディングが 1引数版を選択してしまうため、別名のメソッドを用意している
	/// </remarks>
	public bool PlayFromGui() => Play(null);

	/// <summary>
	/// 音声を再生する
	/// </summary>
	/// <param name="parameters">ファイルパスの置換に使用するパラメータ</param>
	public bool Play(Dictionary<string, string>? parameters)
	{
		lock (Service.PlaybackLock)
			return PlayCore(parameters, restartIfActive: false);
	}

	internal bool PlayFromStart(Dictionary<string, string>? parameters)
	{
		lock (Service.PlaybackLock)
			return PlayCore(parameters, restartIfActive: true);
	}

	private bool PlayCore(Dictionary<string, string>? parameters, bool restartIfActive)
	{
		var config = Config;

		string GetFilePath()
		{
			if (string.IsNullOrWhiteSpace(config?.FilePath))
				return "";

			var useParams = parameters ?? ExampleParameter;
			if (useParams == null || useParams.Count == 0)
				return config.FilePath;

			// Dictionary の Key を {(key1|key2)} みたいなパターンに置換する
			var pattern = $"{{({string.Join('|', useParams.Select(kvp => Regex.Escape(kvp.Key)))})}}";
			// このパターンを使って置き換え
			return Regex.Replace(config.FilePath, pattern, m => useParams[m.Groups[1].Value]);
		}

		var filePath = GetFilePath();
		if (!config.Enabled || string.IsNullOrWhiteSpace(filePath))
			return false;

		if (!Service.IsAvailable)
		{
			Service.Logger.LogWarning("音声を再生できません。オーディオバックエンドが利用できません。 Sound:{Name}/{Name2} Path:{FilePath}", ParentCategory.Name, Name, filePath);
			return false;
		}

		if (IsDisposed)
		{
			Service.Logger.LogWarning("破棄済みの音声を再生しようとしました。 Sound:{Name}/{Name2} Path:{FilePath}", ParentCategory.Name, Name, filePath);
			return false;
		}

		var priority = config.PlaybackPriority;
		if (parameters?.GetValueOrDefault("mode") == "replay")
			priority -= 1000;
		if (restartIfActive && !config.AllowMultiPlay && Service.TryRestartGroupedPlayback(config.ExclusiveGroup, filePath, priority, config.Volume))
			return true;
		if (!config.AllowMultiPlay && Service.SuppressGroupedPlayback(config.ExclusiveGroup, filePath, priority))
			return true;

		// AllowMultiPlayが有効な場合クラス内部のキャッシュは使用しない
		// 再生ごとにファイルの読み込み･再生完了時に開放を行う
		if (config.AllowMultiPlay)
		{
			Playback?.Dispose();
			Playback = null;
			LoadedFilePath = null;

			var temporaryPlayback = Service.Backend.Create(filePath);
			if (temporaryPlayback == null)
			{
				Service.Logger.LogWarning("音声ストリームの作成に失敗しました。 Exists:{Exists} Sound:{Name}/{Name2} Path:{FilePath}", File.Exists(filePath), ParentCategory.Name, Name, filePath);
				return false;
			}
			if (temporaryPlayback.Play(Math.Clamp(config.Volume, 0, 1) * Service.EffectiveVolume))
			{
				_ = DisposeWhenFinishedAsync(temporaryPlayback);
				return true;
			}
			Service.Logger.LogWarning("音声の再生開始に失敗しました。 Sound:{Name}/{Name2} Path:{FilePath}", ParentCategory.Name, Name, filePath);
			temporaryPlayback.Dispose();
			return false;
		}

		if (Playback == null || LoadedFilePath != filePath)
		{
			LoadedFilePath = null;
			Playback?.Dispose();
			Playback = Service.Backend.Create(filePath);
			if (Playback == null)
			{
				Service.Logger.LogWarning("音声ストリームの作成に失敗しました。 Exists:{Exists} Sound:{Name}/{Name2} Path:{FilePath}", File.Exists(filePath), ParentCategory.Name, Name, filePath);
				return false;
			}
			LoadedFilePath = filePath;
		}

		if (Playback is { } playback)
		{
			var volume = Math.Clamp(config.Volume, 0, 1) * Service.EffectiveVolume;
			playback.SetVolume(volume);
			if (playback.IsActive)
			{
				if (restartIfActive)
					playback.Restart(volume);
				Service.BeginGroupedPlayback(config.ExclusiveGroup, filePath, priority, playback);
				return true;
			}
			Service.BeginGroupedPlayback(config.ExclusiveGroup, filePath, priority, playback);
			if (playback.Play(volume))
				return true;
			Service.Logger.LogWarning("音声の再生開始に失敗しました。 Sound:{Name}/{Name2} Path:{FilePath}", ParentCategory.Name, Name, filePath);
			return false;
		}
		return false;
	}

	internal void ApplyGlobalVolume()
	{
		var playback = Playback;
		if (playback == null)
			return;
		var volume = Math.Clamp(Config.Volume, 0, 1) * Service.EffectiveVolume;
		playback.SetVolume(volume);
	}

	private static async Task DisposeWhenFinishedAsync(IAudioPlayback playback)
	{
		try
		{
			await playback.WaitForEndAsync();
		}
		catch
		{
			// The player owns its native error state.
		}
		finally
		{
			playback.Dispose();
		}
	}

	public void Dispose()
	{
		Playback?.Dispose();
		Playback = null;
		LoadedFilePath = null;
		IsDisposed = true;
		GC.SuppressFinalize(this);
	}
}

internal static class SoundPlaybackPolicy
{
	internal static bool Suppress(string activePath, int activePriority, string requestedPath, int requestedPriority)
		=> requestedPriority < activePriority || (requestedPriority == activePriority
			&& string.Equals(activePath, requestedPath, StringComparison.OrdinalIgnoreCase));

	internal static bool Restart(string activePath, int activePriority, string requestedPath, int requestedPriority)
		=> requestedPriority == activePriority
			&& string.Equals(activePath, requestedPath, StringComparison.OrdinalIgnoreCase);
}
