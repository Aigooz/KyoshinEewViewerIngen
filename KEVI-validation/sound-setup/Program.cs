using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Services;
using ManagedBass;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;

var root = Path.GetFullPath(args.Single());
var config = new KyoshinEewViewerConfiguration();
config.Audio.IsMuted = true;
config.Sounds["Eew"] = new() { ["EewReceived"] = new() { FilePath = Path.Combine(root, "sounds", "JQuake", "old.wav") } };
Require(JQuakeSoundPreset.Apply(config, root), "Annotated preset applied");
var jp = Path.Combine(root, "sounds", "JQuake", "jp");
var selected = JQuakeSoundPreset.Entries.Where(e => e.Enabled && e.File != "{sound}").Select(e => Path.Combine(jp, e.File))
    .Concat(new[] { "1", "2", "3", "4", "5-", "5+", "6-", "6+", "7", "0", "？", "-" }
        .Select(i => Path.Combine(jp, JQuakeSoundPreset.EarthquakeFile(i))))
    .Concat(new[] { "adv", "warn", "major", "fore", "none" }.Select(l => Path.Combine(jp, JQuakeSoundPreset.TsunamiFile(l))))
    .Distinct().ToArray();
var annotated = Directory.GetFiles(jp, "*.wav").Concat(Directory.GetFiles(Path.Combine(jp, "info", "female"), "*.wav")).ToArray();
Require(annotated.All(path => selected.Contains(path)), "Every annotated Japanese clip has a matching event");
Require(selected.All(File.Exists), "Every configured filename exists");
Require(Bass.Init(0), "Native BASS decode device initialized");
foreach (var path in selected)
{
    var stream = Bass.CreateStream(path, Flags: BassFlags.Decode);
    Require(stream != 0, "Decoded " + Path.GetFileName(path));
    Require(Bass.ChannelBytes2Seconds(stream, Bass.ChannelGetLength(stream)) > 0, "Nonempty clip");
    Bass.StreamFree(stream);
}
Bass.Free();

var player = new SoundPlayerService(config, NullLogger<SoundPlayerService>.Instance);
Require(player.IsAvailable, "Native muted playback initialized");
var category = new SoundCategory("Eew", "Eew");
var warning = player.RegisterSound(category, "EewWarningAnnounced", "warning");
var cancel = player.RegisterSound(category, "EewCanceled", "cancel");
var info = player.RegisterSound(new("Earthquake", "Earthquake"), "Updated", "information", exampleParameter: new() { ["sound"] = JQuakeSoundPreset.EarthquakeFile("4") });
var channelProperty = typeof(Sound).GetProperty("Channel", BindingFlags.Instance | BindingFlags.NonPublic)!;
int Channel(Sound sound) => (int?)channelProperty.GetValue(sound) ?? 0;
Require(warning.Play(new() { ["mode"] = "replay" }), "Replay warning started muted");
Require(warning.Play(new() { ["mode"] = "realtime" }), "Live warning supersedes replay priority");
Require(info.Play(), "Lower priority information handled without fallback");
Require(Channel(info) == 0, "Information did not overlap the warning");
Require(Bass.ChannelIsActive(Channel(warning)) != PlaybackState.Stopped, "Warning remained active");
Require(warning.Play(), "Duplicate warning handled");
Require(cancel.Play(), "Cancellation supersedes warning");
Require(Bass.ChannelIsActive(Channel(warning)) == PlaybackState.Stopped, "Warning stopped on cancellation");
Require(Bass.ChannelIsActive(Channel(cancel)) != PlaybackState.Stopped, "Cancellation active");
player.DisposeItems();
Bass.Free();
Console.WriteLine($"PASS: {selected.Length} annotated clips; native decoding and muted priority/overlap checks.");

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message + $"; BASS error: {Bass.LastError}");
}
