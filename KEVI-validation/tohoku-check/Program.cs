using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Win32;
using FluentAvalonia.Styling;
using KyoshinEewViewer;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Map.Data;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Controls;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.UiTests.Infrastructure;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ManagedBass;
using SkiaSharp;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
        => AppBuilder.Configure<CheckApp>().UsePlatformDetect().UseKeviFonts().UseSkia().UseHarfBuzz()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .AfterSetup(builder => Dispatcher.UIThread.Post(() => _ = CheckAsync()))
            .StartWithClassicDesktopLifetime(args);

    private static async Task CheckAsync()
    {
        var lifetime = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        try
        {
            LocalizationCulture.SetLanguage("zh-Hans");
            MapData.LoadDefaultMap();
            var services = new ServiceCollection();
            var config = new KyoshinEewViewerConfiguration();
            config.Update.Enable = false;
            config.Map.AutoFocusAnimation = false;
            config.Audio.IsMuted = true;
            config.Sounds["Tsunami"] = new();
            foreach (var name in new[] { "New", "Upgrade", "Downgrade", "Updated" })
                config.Sounds["Tsunami"][name] = new()
                {
                    Enabled = true, Volume = 1, AllowMultiPlay = false,
                    ExclusiveGroup = "JQuakeSpeech", PlaybackPriority = 100,
                    FilePath = Path.Combine(Environment.CurrentDirectory, "sounds", "JQuake", "jp", "{sound}"),
                };
            services.AddSingleton(config);
            services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
            services.AddSingleton<ISubWindowsService, CheckWindows>();
            services.AddKyoshinEewViewer();
            using var provider = services.BuildServiceProvider();
            ServiceLocator.SetProvider(provider);
            var earthquake = provider.GetRequiredService<EarthquakeSeries>();
            var monitor = provider.GetRequiredService<KyoshinMonitorSeries>();
            var windows = (CheckWindows)provider.GetRequiredService<ISubWindowsService>();
            var selector = new EarthquakeView { DataContext = earthquake };
            var window = new Window { Width = 1000, Height = 800, Content = selector, ShowInTaskbar = false };
            using var bindings = new BindingErrorRecorder();
            window.Show();
            await Task.Delay(300);
            var button = selector.FindControl<Button>("LocalTohokuReplayButton")!;
            Require(earthquake.HasLocalTohokuData && button.IsEffectivelyVisible && button.IsEffectivelyEnabled,
                "Local shortcut is visible and enabled without a catalogue search");
            using var http = new HttpRequests();
            await earthquake.PlayLocalTohokuCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(30));
            var replay = monitor.HistoricalReplay ?? throw new InvalidOperationException("Shortcut did not create a replay");
            var host = replay.ReplayFileInformationHost;
            var soundPlayer = provider.GetRequiredService<SoundPlayerService>();
            Require(soundPlayer.IsAvailable, "Native audio backend initialized");
            var nativeSounds = soundPlayer.RegisteredSounds.Single(pair => pair.Key.Name == "Tsunami").Value;
            Require(nativeSounds.Count == 4, "Live and replay share the four original tsunami registrations");
            var audioCalls = new List<(string Name, Dictionary<string, string> Parameters)>();
            var alerts = typeof(ReplayFileEarthquakeInformationHost).GetField("_tsunamiAlerts",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(host)!;
            var playField = alerts.GetType().GetField("_play", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var originalPlay = (Func<string, Dictionary<string, string>, bool>)playField.GetValue(alerts)!;
            playField.SetValue(alerts, (Func<string, Dictionary<string, string>, bool>)((name, parameters) =>
            {
                audioCalls.Add((name, new(parameters)));
                return originalPlay(name, parameters);
            }));
            Require(host.IsRunning && host.IsStationWaveformReplay, $"Local waveform replay: {host.WarningMessage}");
            host.TogglePlayback();
            Require(host.ObservationPoints.Length == 479 && host.HistoricalReplayReportCount == 15, "479 stations and 15 EEW reports");
            Require(host.HistoricalTsunamiUpdates.Count == 12 && host.HistoricalTsunamiObservations.Count == 66, "Tsunami archive counts");
            Require(earthquake.CurrentEvent?.EventId == "20110311144618" && earthquake.DisplayedEarthquakes.Contains(earthquake.CurrentEvent),
                "Shortcut selects the correct earthquake in the visible list");
            var start = host.CurrentHeader!.StartTime;
            var end = host.CurrentHeader.EndTime;
            Require(host.Timeline.WindowDuration == TimeSpan.FromMinutes(10), "Default timeline is ten minutes without truncating tsunami archive");
            Require(host.Timeline.Events.Any(e => e.TitleKey == "ReplayEventFirstEew") &&
                host.Timeline.Events.Any(e => e.TitleKey == "ReplayEventFirstTsunami") &&
                host.Timeline.Events.Any(e => e.TitleKey == "ReplayEventAllClear"), "Timeline milestones");
            async Task Seek(DateTime time)
            {
                host.SeekPlayback((time - start).TotalSeconds / (end - start).TotalSeconds);
                await Task.Delay(250);
            }
            var channelProperty = typeof(Sound).GetProperty("Channel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var fileProperty = typeof(Sound).GetProperty("LoadedFilePath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            async Task CheckTsunamiAudio(DateTime publication, string name, string level)
            {
                foreach (var sound in nativeSounds)
                    if (channelProperty.GetValue(sound) is int channel && channel != 0) Bass.ChannelStop(channel);
                audioCalls.Clear();
                await Seek(publication.AddSeconds(-1));
                Require(audioCalls.Count == 0, "Seeking does not announce historical warnings or an all-clear");
                host.TogglePlayback();
                for (var i = 0; i < 80 && audioCalls.Count == 0; i++) await Task.Delay(50);
                if (host.IsRunning) host.TogglePlayback();
                await Task.Delay(100);
                Require(audioCalls.Count == 1, $"Exactly one tsunami audio call at {publication}: {audioCalls.Count}");
                var call = audioCalls.Single();
                Require(call.Name == name && call.Parameters["lv"] == level && call.Parameters["mode"] == "replay",
                    $"Native tsunami {name}/{level} event selected");
                var soundEvent = nativeSounds.Single(s => s.Name == name);
                var expectedPath = config.Sounds["Tsunami"][name].FilePath.Replace("{sound}", call.Parameters["sound"]);
                Require(File.Exists(expectedPath) && (string?)fileProperty.GetValue(soundEvent) == expectedPath,
                    "Native sound player resolves the configured warning clip");
                Require(channelProperty.GetValue(soundEvent) is int active && active != 0 && Bass.ChannelIsActive(active) == PlaybackState.Playing,
                    "Native BASS playback channel is playing (test output muted)");
                await Seek(publication.AddSeconds(1));
                Require(audioCalls.Count == 1, "Pause and same-state seek do not repeat announcements");
                Console.WriteLine($"PASS tsunami audio: {publication:yyyy-MM-dd HH:mm:ss} {name}/{level} {Path.GetFileName(expectedPath)}");
            }
            await Seek(new DateTime(2011, 3, 11, 14, 47, 30));
            Require(host.Eews.Length > 0, "EEW telegrams restore during seek");
            Require(host.ObservationPoints.Count(p => p.LatestPga != null) > 300 && host.ObservationPoints.Any(p => p.LatestIntensity != null),
                "Local station samples are available");
            foreach (var (width, height) in new[] { (1100, 800), (850, 620), (1600, 900) })
            {
                windows.Window!.Width = width;
                windows.Window.Height = height;
                await Task.Delay(300);
                var view = (HistoricalReplayView)replay.DisplayControl;
                var transport = view.FindControl<Border>("ReplayTransport")!;
                Require(transport.Bounds.Width == view.Bounds.Width && transport.Bounds.Height == 144, "Stable transport layout");
                var eventMarkers = view.FindControl<ReplayEventMarkers>("ReplayEventMarkers")!;
                Require(eventMarkers.Children.Count >= 2, "Events visible along timeline");
                foreach (var control in transport.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible))
                {
                    var point = control.TranslatePoint(default, transport);
                    Require(point != null && point.Value.X >= -0.1 && point.Value.Y >= -0.1 &&
                        point.Value.X + control.Bounds.Width <= transport.Bounds.Width + 0.1 &&
                        point.Value.Y + control.Bounds.Height <= transport.Bounds.Height + 0.1,
                        $"Transport control outside bounds: {control.GetType().Name}:{control.Name} {point} {control.Bounds}");
                }
                Capture(windows.Window, $"tohoku-replay-{width}.png");
            }
            var replayView = (HistoricalReplayView)replay.DisplayControl;
            void Key(Control source, bool down, KeyModifiers modifiers = KeyModifiers.None)
                => source.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = down ? InputElement.KeyDownEvent : InputElement.KeyUpEvent,
                    Key = Avalonia.Input.Key.Space, KeyModifiers = modifiers,
                });
            var replayMap = windows.Window!.FindControl<MapControl>("Map")!;
            Key(replayMap, true);
            Require(host.IsRunning, "Space resumes playback after map interaction");
            Key(replayMap, true);
            Require(host.IsRunning, "Holding Space does not repeatedly toggle playback");
            Key(replayMap, false);
            Key(replayMap, true);
            Key(replayMap, false);
            Require(!host.IsRunning, "Space pauses playback after map interaction");
            var keyboardSlider = replayView.FindControl<Slider>("ReplayTimeline")!;
            Key(keyboardSlider, true);
            Key(keyboardSlider, false);
            Require(host.IsRunning, "Space resumes playback with timeline focused");
            var playButton = replayView.FindControl<Border>("ReplayTransport")!.GetVisualDescendants().OfType<Button>()
                .Single(b => ReferenceEquals(b.Command, host.TogglePlaybackCommand));
            Key(playButton, true);
            Key(playButton, false);
            Require(!host.IsRunning, "Space on play button toggles only once");
            var displayButton = replayView.FindControl<Button>("DisplayModeButton")!;
            Key(displayButton, true);
            Key(displayButton, false);
            Require(host.IsRunning && displayButton.Flyout?.IsOpen != true,
                "Space on another button toggles playback without activating that button");
            host.TogglePlayback();
            Key(keyboardSlider, true, KeyModifiers.Control);
            Key(keyboardSlider, false, KeyModifiers.Control);
            Require(!host.IsRunning, "Modified Space does not toggle playback");
            var scaleForKeys = replayView.FindControl<ComboBox>("ReplayTimelineScale")!;
            scaleForKeys.IsDropDownOpen = true;
            Key(scaleForKeys, true);
            Key(scaleForKeys, false);
            Require(!host.IsRunning, "Space preserves open dropdown interaction");
            scaleForKeys.IsDropDownOpen = false;
            var header = replayView.FindControl<Border>("ReplayHeader")!;
            var headerContent = header.Child;
            var textInput = new TextBox();
            header.Child = textInput;
            Key(textInput, true);
            Key(textInput, false);
            Require(!host.IsRunning, "Text input does not trigger playback");
            header.Child = headerContent;
            await Task.Delay(200);
            var markerPanel = replayView.FindControl<ReplayEventMarkers>("ReplayEventMarkers")!;
            var singleMarker = markerPanel.Children.OfType<Button>().First(b => b.Flyout == null);
            singleMarker.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(200);
            Require(Math.Abs((host.CurrentDisplayTime - host.CurrentHistoricalHypocenter!.OccurrenceTime).TotalSeconds) < 0.01,
                "Clicking a single timeline marker seeks exactly to that event");
            var groupedMarker = markerPanel.Children.OfType<Button>().First(b => b.Flyout is MenuFlyout);
            var eventMenu = (MenuFlyout)groupedMarker.Flyout!;
            var groupedEvent = (MenuItem)eventMenu.Items[0]!;
            groupedEvent.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(200);
            Require(host.Timeline.Events.Any(e => e.DisplayText == (string?)groupedEvent.Header &&
                Math.Abs((e.Time - host.CurrentDisplayTime).TotalSeconds) < 0.01), "Grouped marker events seek without losing precision");
            var scale = replayView.FindControl<ComboBox>("ReplayTimelineScale")!;
            scale.SelectedIndex = 3;
            await Task.Delay(100);
            Require(host.Timeline.WindowEnd == end && host.Timeline.WindowStart == start, "Full-range scale preserves all tsunami updates");
            var selectorCombo = replayView.FindControl<ComboBox>("ReplayEventSelector")!;
            selectorCombo.IsDropDownOpen = true;
            await Task.Delay(200);
            Capture(windows.Window!, "tohoku-event-menu.png");
            selectorCombo.IsDropDownOpen = false;
            selectorCombo.SelectedItem = host.Timeline.Events.First(e => e.TitleKey == "ReplayEventFirstTsunami");
            await Task.Delay(200);
            Require(host.CurrentHistoricalTsunamiUpdate != null, "Event selector jumps exactly to first tsunami alert");
            scale.SelectedIndex = 0;
            await Task.Delay(100);
            var slider = replayView.FindControl<Slider>("ReplayTimeline")!;
            slider.Value += slider.SmallChange;
            await Task.Delay(200);
            Require(Math.Abs((host.CurrentDisplayTime - host.Timeline.Events.First(e => e.TitleKey == "ReplayEventFirstTsunami").Time).TotalSeconds - 1) < 0.2,
                "One slider keyboard step advances one second after changing scale while paused");
            host.NextReplayEventCommand.Execute(null);
            await Task.Delay(200);
            Require(host.CurrentDisplayTime > host.Timeline.Events.First(e => e.TitleKey == "ReplayEventFirstTsunami").Time, "Next event command");
            await Seek(host.HistoricalTsunamiUpdates.First(u => u.MapUri != null).PublishedAt.AddSeconds(1));
            for (var i = 0; i < 100 && host.IsHistoricalTsunamiMapLoading; i++) await Task.Delay(50);
            Require(host.HistoricalTsunamiMap != null && host.CurrentHistoricalTsunamiMapInfo != null, "Local tsunami warning map renders");
            var map = windows.Window!.FindControl<MapControl>("Map")!;
            map.CenterLocation = new KyoshinMonitorLib.Location(35.7f, 140.1f);
            map.Zoom = 7.4;
            host.TogglePlayback();
            await Task.Delay(2500);
            Require(Math.Abs(map.CenterLocation.Latitude - 35.7) < 0.001 && Math.Abs(map.CenterLocation.Longitude - 140.1) < 0.001 &&
                Math.Abs(map.Zoom - 7.4) < 0.001, "Playback does not override manual map pan and zoom after tsunami publication");
            host.TogglePlayback();
            windows.Window.Width = 1100;
            windows.Window.Height = 800;
            await Task.Delay(200);
            Capture(windows.Window, "tohoku-tsunami-markers.png");
            var tsunamiLayer = replay.MapDisplayParameter.OverlayLayers!.OfType<KyoshinEewViewer.Series.Tsunami.MapLayers.TsunamiBorderLayer>().Single();
            bool LinesVisible() => (bool)typeof(KyoshinEewViewer.Series.Tsunami.MapLayers.TsunamiBorderLayer)
                .GetProperty("WarningLinesVisible", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(tsunamiLayer)!;
            var firstPhase = LinesVisible();
            for (var i = 0; i < 60 && LinesVisible() == firstPhase; i++) await Task.Delay(50);
            await Task.Delay(200);
            var firstVisible = LinesVisible();
            Capture(windows.Window, firstVisible ? "tohoku-tsunami-blink-on.png" : "tohoku-tsunami-blink-off.png");
            for (var i = 0; i < 60 && LinesVisible() == firstVisible; i++) await Task.Delay(50);
            await Task.Delay(200);
            Require(LinesVisible() != firstVisible, "Warning coastlines blink in the real paused replay window");
            Capture(windows.Window, firstVisible ? "tohoku-tsunami-blink-off.png" : "tohoku-tsunami-blink-on.png");
            var phase = LinesVisible();
            for (var i = 0; i < 100 && LinesVisible() == phase; i++) await Task.Delay(20);
            Require(LinesVisible() != phase, "Blink phase transition occurs");
            for (var i = 0; i < 2; i++)
            {
                phase = LinesVisible();
                var duration = Stopwatch.StartNew();
                while (LinesVisible() == phase && duration.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(20);
                var expected = phase ? 2.0 : 1.0;
                Require(LinesVisible() != phase && Math.Abs(duration.Elapsed.TotalSeconds - expected) < 0.2,
                    $"Blink phase {(phase ? "visible" : "hidden")} lasted {duration.Elapsed.TotalSeconds:0.000}s, expected {expected}s");
                Console.WriteLine($"Blink {(phase ? "visible" : "hidden")}: {duration.Elapsed.TotalSeconds:0.000}s");
            }
            await Seek(host.HistoricalTsunamiUpdates[2].PublishedAt);
            Require(Math.Abs(map.Zoom - 7.4) < 0.001 && Math.Abs(map.CenterLocation.Latitude - 35.7) < 0.001,
                "Seeking to a new tsunami announcement also preserves the map");
            for (var i = 0; i < host.HistoricalTsunamiObservationImages.Count; i++)
            {
                host.SelectedHistoricalTsunamiObservationImageIndex = i;
                for (var wait = 0; wait < 100 && host.IsHistoricalTsunamiObservationImageLoading; wait++) await Task.Delay(50);
                Require(host.HistoricalTsunamiObservationBitmap != null, $"Local tsunami observation image {i}");
            }
            await Seek(end);
            Require(host.HasHistoricalTsunamiAllAreasCleared, "Final tsunami all-clear restores");
            Require(audioCalls.Count == 0, "All manual timeline tests restored tsunami state silently");
            var tohokuFirst = host.HistoricalTsunamiUpdates[0].PublishedAt;
            await CheckTsunamiAudio(tohokuFirst, "New", "major");
            await CheckTsunamiAudio(tohokuFirst, "New", "major");
            Require(http.Requests.IsEmpty, $"Replay made HTTP requests: {string.Join(", ", http.Requests)}");
            using var missingObservationClient = new HttpClient(new MissingObservations());
            var hostType = typeof(ReplayFileEarthquakeInformationHost);
            void ReplaceObservationService(string fieldName, string typeName, object?[] arguments)
            {
                var type = hostType.Assembly.GetType("KyoshinEewViewer.Series.KyoshinMonitor.Services." + typeName, true)!;
                hostType.GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .SetValue(host, Activator.CreateInstance(type, arguments));
            }
            // Avoid downloading unrelated station observations while exercising the normal Noto replay path.
            ReplaceObservationService("_monitorFrameService", "HistoricalMonitorFrameService", [missingObservationClient]);
            ReplaceObservationService("_waveformService", "JmaStationWaveformService", [missingObservationClient, null, null]);
            var noto = new HistoricalReplayHypocenter(new(2024, 1, 1, 16, 10, 22, 500), "石川県能登地方",
                new KyoshinMonitorLib.Location(37.495f, 137.27f), 7.6f, 16, KyoshinMonitorLib.JmaIntensity.Int7);
            await host.StartHistoricalReplayAsync(noto).WaitAsync(TimeSpan.FromSeconds(40));
            Require(host.IsRunning && host.HistoricalReplayReportCount == 46, $"Noto replay and local EEW: {host.WarningMessage}");
            host.TogglePlayback();
            Require(host.HistoricalTsunamiUpdates.Count == 7 && host.HasHistoricalTsunamiArchive, "Noto seven tsunami publications loaded");
            start = host.CurrentHeader!.StartTime;
            end = host.CurrentHeader.EndTime;
            Require(host.Timeline.Events.Single(e => e.TitleKey == "ReplayEventFirstTsunami").Time == new DateTime(2024, 1, 1, 16, 12, 0),
                "Noto first tsunami marker is 16:12 JST");
            await Seek(new(2024, 1, 1, 16, 11, 59));
            Require(host.CurrentHistoricalTsunamiMapInfo == null, "Noto has no warning before first publication");
            foreach (var (time, major, warning, advisory) in new (DateTime, int, int, int)[]
            {
                (new(2024, 1, 1, 16, 12, 0), 0, 5, 11),
                (new(2024, 1, 1, 16, 22, 0), 1, 7, 13),
                (new(2024, 1, 1, 20, 30, 0), 0, 8, 13),
                (new(2024, 1, 2, 1, 15, 0), 0, 0, 21),
                (new(2024, 1, 2, 2, 30, 0), 0, 0, 19),
                (new(2024, 1, 2, 7, 30, 0), 0, 0, 17),
            })
            {
                await Seek(time);
                var info = host.CurrentHistoricalTsunamiMapInfo;
                Require(info != null && (info.MajorWarningAreas?.Length ?? 0) == major &&
                    (info.WarningAreas?.Length ?? 0) == warning && (info.AdvisoryAreas?.Length ?? 0) == advisory,
                    $"Noto map coastline counts at {time:MM-dd HH:mm}");
            }
            await Seek(new(2024, 1, 2, 10, 0, 0));
            Require(host.HasHistoricalTsunamiAllAreasCleared && host.CurrentHistoricalTsunamiMapInfo == null,
                "Noto all-clear removes coastlines");
            await Seek(new(2024, 1, 1, 16, 22, 0));
            Require(host.CurrentHistoricalTsunamiMapInfo?.MajorWarningAreas?.Single().Name == "石川県能登",
                "Rewind restores the Noto major tsunami warning");
            map.CenterLocation = new KyoshinMonitorLib.Location(37.5f, 136.8f);
            map.Zoom = 6.0;
            if (!LinesVisible())
                for (var i = 0; i < 100 && !LinesVisible(); i++) await Task.Delay(20);
            await Task.Delay(100);
            Capture(windows.Window!, "noto-tsunami-major-warning.png");
            await CheckTsunamiAudio(new(2024, 1, 1, 16, 12, 0), "New", "warn");
            await CheckTsunamiAudio(new(2024, 1, 1, 16, 22, 0), "Upgrade", "major");
            await CheckTsunamiAudio(new(2024, 1, 1, 20, 30, 0), "Downgrade", "warn");
            await CheckTsunamiAudio(new(2024, 1, 2, 1, 15, 0), "Downgrade", "adv");
            await CheckTsunamiAudio(new(2024, 1, 2, 2, 30, 0), "Updated", "adv");
            await CheckTsunamiAudio(new(2024, 1, 2, 7, 30, 0), "Updated", "adv");
            await CheckTsunamiAudio(new(2024, 1, 2, 10, 0, 0), "Downgrade", "none");
            var liveTsunami = provider.GetRequiredService<KyoshinEewViewer.Series.Tsunami.TsunamiSeries>();
            Require(liveTsunami.Current == null, "Historical playback does not change live tsunami state");
            Console.WriteLine("PASS: Noto normal replay startup, 46 local EEWs, seven tsunami publications, exact first marker, all six coastline states, partial releases, final all-clear and rewind restoration.");
            var unexpectedBindings = bindings.Errors.Where(e => !e.EndsWith("Value is null.]", StringComparison.Ordinal)).ToArray();
            Require(unexpectedBindings.Length == 0, $"Unexpected binding errors: {string.Join(Environment.NewLine, unexpectedBindings)}");
            Console.WriteLine($"Optional-field binding diagnostics: {bindings.Errors.Length}");
            await host.DisposeAsync();
            Require(audioCalls.Count == 1, "Disposing a replay does not emit an all-clear sound");
            windows.Window!.Close();
            window.Close();
            Console.WriteLine("PASS: Space play/pause across map/slider/buttons, repeat/modifier/text/dropdown guards, 2s visible/1s hidden blinking, timeline markers, event selection, full/detail scales, one-second slider precision, 850/1100/1600 layout, manual map pan/zoom, 479 stations, all tsunami updates and images; zero HTTP requests.");
            lifetime.Shutdown(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            lifetime.Shutdown(1);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Capture(Window window, string filename)
    {
        var handle = window.TryGetPlatformHandle()!.Handle;
        GetWindowRect(handle, out var rect);
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var dc = GetDC(handle);
        var memory = CreateCompatibleDC(dc);
        var nativeBitmap = CreateCompatibleBitmap(dc, width, height);
        var previous = SelectObject(memory, nativeBitmap);
        try
        {
            Require(PrintWindow(handle, memory, 2), "Native capture");
            SelectObject(memory, previous);
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            Require(GetDIBits(dc, nativeBitmap, 0, (uint)height, bitmap.GetPixels(), ref header, 0) != 0, "Read native capture");
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
            using var output = File.Create(Path.Combine(AppContext.BaseDirectory, filename));
            encoded.SaveTo(output);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(nativeBitmap);
            DeleteDC(memory);
            ReleaseDC(handle, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr handle, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr handle);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr handle, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapHeader info, uint usage);
}

internal sealed class MissingObservations : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
}

internal sealed class HttpRequests : EventListener
{
    public ConcurrentQueue<string> Requests { get; } = new();
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational);
    }
    protected override void OnEventWritten(EventWrittenEventArgs args)
    {
        if (args.EventName == "RequestStart") Requests.Enqueue(string.Join(" ", args.Payload?.Select(p => p?.ToString()) ?? []));
    }
}

internal sealed class CheckWindows : ISubWindowsService
{
    public SettingWindow? SettingWindow => null;
    public SetupWizardWindow? SetupWizardWindow => null;
    public DebugWindow? DebugWindow => null;
    public SeriesWindow? Window { get; private set; }
    public bool IsShuttingDown { get; set; }
    public event Action<SeriesBase>? SeriesWindowOpened;
    public event Action<SeriesBase>? SeriesWindowClosed;
    public void ShowTransientSeriesWindow(SeriesBase series, Action closed)
    {
        var vm = new SeriesWindowViewModel(series, ServiceLocator.Current.GetRequiredService<KyoshinEewViewerConfiguration>());
        vm.AttachToSeries();
        Window = new SeriesWindow { DataContext = vm, Width = 1100, Height = 800, ShowInTaskbar = false };
        Window.Closed += (_, _) => { vm.DetachFromSeries(); closed(); SeriesWindowClosed?.Invoke(series); };
        Window.Show();
        SeriesWindowOpened?.Invoke(series);
    }
    public void CloseSeriesWindow(SeriesBase series) => Window?.Close();
    public void CloseAllSeriesWindows() => Window?.Close();
    public bool IsSeriesSeparated(SeriesBase series) => Window?.IsVisible == true;
    public void ShowSeriesWindow(SeriesBase series) => throw new NotSupportedException();
    public void ShowSettingWindow() => throw new NotSupportedException();
    public void ShowDebugWindow() => throw new NotSupportedException();
    public Task ShowDialogSetupWizardWindow(Action<SetupWizardWindow> opened) => throw new NotSupportedException();
    public Task ShowDialogWindowThemeEditWindow(ThemeSelector.WindowTheme? theme) => throw new NotSupportedException();
    public Task ShowDialogIntensityThemeEditWindow(ThemeSelector.IntensityTheme? theme) => throw new NotSupportedException();
}

internal sealed class CheckApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new StyleInclude(new Uri("avares://KyoshinEewViewer.Core/")) { Source = new Uri("avares://KyoshinEewViewer.Core/Common.axaml") });
        Styles.Add(new KyoshinEewViewerWindowTheme());
        Styles.Add(new KyoshinEewViewerIntensityTheme());
        Styles.Add(new FluentAvaloniaTheme { UseSystemFontOnWindows = false });
        Resources.MergedDictionaries.Add(WindowTheme.DefaultThemes.Single(t => t.Name == "Quarog").CreateResourceDictionary());
        RequestedThemeVariant = ThemeVariant.Dark;
        KyoshinEewViewerApp.Application = this;
        KyoshinEewViewerApp.Selector = ThemeSelector.Create(null);
        KyoshinEewViewerApp.Selector.SelectedWindowTheme = KyoshinEewViewerApp.Selector.WindowThemes!.Single(t => t.Theme.Name == "Quarog");
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime) lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnFrameworkInitializationCompleted();
    }
}
