using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.Tsunami;
using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinEewViewer.Services;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class TsunamiAlertTests
{
	[Theory]
	[InlineData(TsunamiLevel.None, TsunamiLevel.Forecast, "New", "fore")]
	[InlineData(TsunamiLevel.None, TsunamiLevel.Advisory, "New", "adv")]
	[InlineData(TsunamiLevel.None, TsunamiLevel.Warning, "New", "warn")]
	[InlineData(TsunamiLevel.None, TsunamiLevel.MajorWarning, "New", "major")]
	[InlineData(TsunamiLevel.Advisory, TsunamiLevel.Warning, "Upgrade", "warn")]
	[InlineData(TsunamiLevel.Warning, TsunamiLevel.MajorWarning, "Upgrade", "major")]
	[InlineData(TsunamiLevel.MajorWarning, TsunamiLevel.Warning, "Downgrade", "warn")]
	[InlineData(TsunamiLevel.Warning, TsunamiLevel.Advisory, "Downgrade", "adv")]
	[InlineData(TsunamiLevel.Advisory, TsunamiLevel.Forecast, "Downgrade", "fore")]
	[InlineData(TsunamiLevel.Advisory, TsunamiLevel.None, "Downgrade", "none")]
	[InlineData(TsunamiLevel.MajorWarning, TsunamiLevel.MajorWarning, "Updated", "major")]
	public void LiveAndReplayUseTheSameNativeEventsAndRemainingLevel(TsunamiLevel previous, TsunamiLevel current,
		string expectedEvent, string expectedLevel)
	{
		foreach (var replay in new[] { false, true })
		{
			var calls = new List<(string Name, Dictionary<string, string> Parameters)>();
			var alerts = new TsunamiAlertService((name, parameters) => { calls.Add((name, parameters)); return true; });
			alerts.Play(previous, current, replay);
			var call = Assert.Single(calls);
			Assert.Equal(expectedEvent, call.Name);
			Assert.Equal(expectedLevel, call.Parameters["lv"]);
			Assert.Equal(JQuakeSoundPreset.TsunamiFile(expectedLevel), call.Parameters["sound"]);
			Assert.Equal(replay ? "replay" : "realtime", call.Parameters["mode"]);
		}
	}

	[Fact]
	public void NoAlertToNoAlertUpdateUsesNeutralUpdateAudioInsteadOfCancellationVoice()
	{
		var calls = new List<(string Name, Dictionary<string, string> Parameters)>();
		var alerts = new TsunamiAlertService((name, parameters) => { calls.Add((name, parameters)); return true; });

		alerts.Play(TsunamiLevel.None, TsunamiLevel.None);

		var call = Assert.Single(calls);
		Assert.Equal("Updated", call.Name);
		Assert.Equal("fore", call.Parameters["lv"]);
		Assert.Equal(JQuakeSoundPreset.Detection, call.Parameters["sound"]);
	}

	[Fact]
	public void EndingForecastOnlyEventUsesNeutralCueInsteadOfAllClearVoice()
	{
		var calls = new List<(string Name, Dictionary<string, string> Parameters)>();
		var alerts = new TsunamiAlertService((name, parameters) => { calls.Add((name, parameters)); return true; });

		alerts.Play(TsunamiLevel.Forecast, TsunamiLevel.None);

		var call = Assert.Single(calls);
		Assert.Equal("Downgrade", call.Name);
		Assert.Equal("fore", call.Parameters["lv"]);
		Assert.Equal(JQuakeSoundPreset.Detection, call.Parameters["sound"]);
	}

	[Theory]
	[InlineData(TsunamiLevel.None, TsunamiLevel.Warning, "New")]
	[InlineData(TsunamiLevel.Warning, TsunamiLevel.MajorWarning, "Upgrade")]
	[InlineData(TsunamiLevel.MajorWarning, TsunamiLevel.Advisory, "Downgrade")]
	public void DisabledOrUnavailablePrimarySoundFallsBackToNativeUpdatedEvent(TsunamiLevel previous, TsunamiLevel current, string primary)
	{
		var calls = new List<(string Name, Dictionary<string, string> Parameters)>();
		var alerts = new TsunamiAlertService((name, parameters) => { calls.Add((name, parameters)); return false; });
		alerts.Play(previous, current, isReplay: true);
		Assert.Equal(primary == "New"
			? new[] { "New", "Updated" }
			: new[] { primary, "Updated", "New" }, calls.Select(c => c.Name));
		Assert.Same(calls[0].Parameters, calls[1].Parameters);
	}

	[Theory]
	[InlineData(TsunamiLevel.Warning, TsunamiLevel.Warning)]
	[InlineData(TsunamiLevel.Warning, TsunamiLevel.None)]
	public void UpdatedAndCancellationAudioFallBackToTheConfiguredNewSound(TsunamiLevel previous, TsunamiLevel current)
	{
		var calls = new List<string>();
		var alerts = new TsunamiAlertService((name, _) =>
		{
			calls.Add(name);
			return name == "New";
		});

		alerts.Play(previous, current);

		Assert.Equal(current == TsunamiLevel.None
			? new[] { "Downgrade", "Updated", "New" }
			: new[] { "Updated", "New" }, calls);
	}

	[Fact]
	public void AvailableUpdatedAudioStopsFallbackBeforeNewSound()
	{
		var calls = new List<string>();
		var alerts = new TsunamiAlertService((name, _) =>
		{
			calls.Add(name);
			return name == "Updated";
		});

		alerts.Play(TsunamiLevel.Warning, TsunamiLevel.Warning);

		Assert.Equal(new[] { "Updated" }, calls);
	}

	[Fact]
	public void FailedUpdatedSoundFallsBackToNewSound()
	{
		var calls = new List<string>();
		var alerts = new TsunamiAlertService((name, _) => { calls.Add(name); return false; });
		alerts.Play(TsunamiLevel.Warning, TsunamiLevel.Warning, isReplay: true);
		Assert.Equal(new[] { "Updated", "New" }, calls);
	}

	[Fact]
	public void HistoricalAudioLevelDoesNotDependOnMapAreaCodeAvailability()
	{
		Assert.Equal(TsunamiLevel.None, HistoricalTsunamiTimeline.GetLevel(HistoricalTsunamiState.Empty));
		Assert.Equal(TsunamiLevel.Forecast, HistoricalTsunamiTimeline.GetLevel(new([], [], [], ["unknown forecast area"])));
		Assert.Equal(TsunamiLevel.Advisory, HistoricalTsunamiTimeline.GetLevel(new([], [], ["unknown advisory area"], ["forecast"])));
		Assert.Equal(TsunamiLevel.Warning, HistoricalTsunamiTimeline.GetLevel(new([], ["unknown warning area"], ["advisory"], [])));
		Assert.Equal(TsunamiLevel.MajorWarning, HistoricalTsunamiTimeline.GetLevel(new(["unknown major area"], ["warning"], [], [])));
	}
}
