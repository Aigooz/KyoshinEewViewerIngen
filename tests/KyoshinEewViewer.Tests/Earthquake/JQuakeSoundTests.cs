using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Services;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class JQuakeSoundTests
{
	private static readonly DateTime Start = new(2026, 10, 26);

	[Theory]
	[InlineData(0.49, -1)]
	[InlineData(0.5, 0)]
	[InlineData(1.49, 0)]
	[InlineData(1.5, 1)]
	[InlineData(4.49, 1)]
	[InlineData(4.5, 2)]
	public void IntensityThresholdsMatchJmaRounding(double measured, int expected)
	{
		var result = new ObservationThresholdDetector().Update(Start, measured, null);
		Assert.Equal(expected, result.Intensity);
		Assert.Equal(-1, result.Pga);
	}

	[Theory]
	[InlineData(7.99, -1)]
	[InlineData(8, 0)]
	[InlineData(199.99, 0)]
	[InlineData(200, 1)]
	public void PgaThresholdsUseMeasuredGal(double measured, int expected)
	{
		var result = new ObservationThresholdDetector().Update(Start, null, measured);
		Assert.Equal(-1, result.Intensity);
		Assert.Equal(expected, result.Pga);
	}

	[Fact]
	public void ContinuousShakingOnlyAlertsOnEscalationAndRearmsAfterMeasuredCalm()
	{
		var detector = new ObservationThresholdDetector();
		Assert.Equal((0, 0), detector.Update(Start, 0.5, 8));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(1), 1, 20));
		Assert.Equal((2, 1), detector.Update(Start.AddSeconds(2), 5, 200));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(3), 1, 10));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(4), 0, 0));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(13), 0, 0));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(14), 0, 0));
		Assert.Equal((0, 0), detector.Update(Start.AddSeconds(15), 0.5, 8));
	}

	[Fact]
	public void MissingOrInvalidDataDoesNotRearmAlertsOrFabricateMeasurements()
	{
		var detector = new ObservationThresholdDetector();
		Assert.Equal((2, 1), detector.Update(Start, 5, 200));
		detector.Update(Start.AddSeconds(1), 0, 0);
		detector.Update(Start.AddSeconds(5), null, double.NaN);
		detector.Update(Start.AddSeconds(12), 0, 0);
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(13), 5, 200));
		Assert.Equal((-1, -1), detector.Update(Start.AddSeconds(14), double.PositiveInfinity, null));
	}

	[Fact]
	public void SeekingAndChangingSessionsResetThresholdsButDuplicateFramesDoNot()
	{
		var detector = new ObservationThresholdDetector();
		Assert.Equal((0, 0), detector.Update(Start, 1, 8));
		Assert.Equal((-1, -1), detector.Update(Start, 5, 200));
		Assert.Equal((2, 1), detector.Update(Start.AddSeconds(-1), 5, 200));
		detector.Reset();
		Assert.Equal((0, 0), detector.Update(Start, 1, 8));
		Assert.Equal((0, 0), detector.Update(Start.AddMinutes(1), 1, 8));
	}

	[Theory]
	[InlineData("1")]
	[InlineData("2")]
	[InlineData("3")]
	[InlineData("4")]
	[InlineData("5-")]
	[InlineData("5+")]
	[InlineData("6-")]
	[InlineData("6+")]
	[InlineData("7")]
	public void AllIntensityVoicesResolveToAnnotatedNames(string intensity)
		=> Assert.Equal(Path.Combine("info", "female", $"最大震度{intensity}の地震情報が発表されました.wav"),
			JQuakeSoundPreset.EarthquakeFile(intensity));

	[Theory]
	[InlineData("0")]
	[InlineData("？")]
	[InlineData("-")]
	[InlineData("unexpected")]
	public void UnknownIntensityUsesANonverbalCueNotAnOverseasAnnouncement(string intensity)
		=> Assert.Equal(JQuakeSoundPreset.Detection, JQuakeSoundPreset.EarthquakeFile(intensity));

	[Theory]
	[InlineData("adv", "Tsunami_1_")]
	[InlineData("warn", "Tsunami_2_")]
	[InlineData("major", "Tsunami_3_")]
	[InlineData("none", "Tsunami_lifted_")]
	public void TsunamiVoicesFollowRemainingLevel(string level, string prefix)
		=> Assert.StartsWith(prefix, JQuakeSoundPreset.TsunamiFile(level));

	[Fact]
	public void ForecastDoesNotFalselyAnnounceAnAllClear()
		=> Assert.Equal(JQuakeSoundPreset.Detection, JQuakeSoundPreset.TsunamiFile("fore"));

	[Theory]
	[InlineData("same.wav", 10, "same.wav", 10, true)]
	[InlineData("warning.wav", 80, "info.wav", 10, true)]
	[InlineData("info.wav", 10, "warning.wav", 80, false)]
	[InlineData("warning.wav", 80, "cancel.wav", 90, false)]
	[InlineData("adv.wav", 100, "major.wav", 100, false)]
	[InlineData("warning.wav", -920, "warning.wav", 80, false)]
	public void SpeechPriorityPreventsSelfOverlapAndProtectsLiveWarnings(string active, int activePriority,
		string requested, int priority, bool suppressed)
		=> Assert.Equal(suppressed, SoundPlaybackPolicy.Suppress(active, activePriority, requested, priority));

	[Theory]
	[InlineData("warning.wav", 100, "warning.wav", 100, true)]
	[InlineData("warning.wav", 100, "warning.wav", 99, false)]
	[InlineData("warning.wav", 100, "major.wav", 100, false)]
	public void RepeatedAlertRestartsOnlyTheSameVoiceAtTheSamePriority(string active, int activePriority,
		string requested, int priority, bool shouldRestart)
		=> Assert.Equal(shouldRestart, SoundPlaybackPolicy.Restart(active, activePriority, requested, priority));

	[Fact]
	public void PresetMigratesOncePreservingVolumesAndUnrelatedSoundSettings()
	{
		var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
		try
		{
			var jp = Path.Combine(directory, "sounds", "JQuake", "jp");
			Directory.CreateDirectory(jp);
			File.WriteAllBytes(Path.Combine(jp, JQuakeSoundPreset.Warning), []);
			var config = new KyoshinEewViewerConfiguration();
			config.Audio.GlobalVolume = 0.37;
			config.Audio.IsMuted = true;
			config.Sounds["Earthquake"] = new() { ["Updated"] = new() { FilePath = "sounds/JQuake/old.wav", Volume = 0.43 } };
			var untouched = new KyoshinEewViewerConfiguration.SoundConfig { FilePath = "custom.wav", Enabled = true, AllowMultiPlay = true };
			config.Sounds["Qzss"] = new() { ["Received"] = untouched };
			Assert.True(JQuakeSoundPreset.Apply(config, directory));
			Assert.Equal(0.37, config.Audio.GlobalVolume);
			Assert.True(config.Audio.IsMuted);
			Assert.Equal(0.43, config.Sounds["Earthquake"]["Updated"].Volume);
			Assert.Same(untouched, config.Sounds["Qzss"]["Received"]);
			Assert.True(untouched.AllowMultiPlay);
			Assert.False(config.Sounds["KyoshinMonitor"]["MediumShakeDetected"].Enabled);
			Assert.True(ObservationAlertService.NeedsPga(config));
			foreach (var entry in JQuakeSoundPreset.Entries)
			{
				var sound = config.Sounds[entry.Category][entry.Event];
				Assert.Equal(Path.Combine(jp, entry.File), sound.FilePath);
				Assert.False(sound.AllowMultiPlay);
			}
			config.Sounds["Earthquake"]["Updated"].FilePath = "user-choice.wav";
			Assert.False(JQuakeSoundPreset.Apply(config, directory));
			Assert.Equal("user-choice.wav", config.Sounds["Earthquake"]["Updated"].FilePath);
			Assert.False(JQuakeSoundPreset.Apply(new(), directory));
		}
		finally { Directory.Delete(directory, recursive: true); }
	}
}
