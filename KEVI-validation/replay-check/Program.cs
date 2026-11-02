using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KyoshinEewViewer;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.EarthquakeReplay;
using KyoshinEewViewer.Desktop;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Controls;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.Earthquake.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using KyoshinEewViewer.Localization;
using KyoshinMonitorLib;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkiaSharp;
using Location = KyoshinMonitorLib.Location;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        StartupOptions.Current = new() { NoSplash = true };
        AppBuilder.Configure<App>().UsePlatformDetect().UseKeviFonts().UseSkia().UseHarfBuzz()
            .AfterSetup(builder => Dispatcher.UIThread.Post(() => _ = CheckAsync()))
            .StartWithClassicDesktopLifetime(args);
    }

    private static async Task CheckAsync()
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(900));
            while (App.MainWindow?.DataContext is null)
                await Task.Delay(100, deadline.Token);
            var series = ServiceLocator.Current.GetRequiredService<KyoshinMonitorSeries>();
            var config = ServiceLocator.Current.GetRequiredService<KyoshinEewViewerConfiguration>();
            var earthquakeSeries = ServiceLocator.Current.GetRequiredService<EarthquakeSeries>();
            earthquakeSeries.IsHistoricalDatabase = true;
            earthquakeSeries.RecreateDisplayControl();
            var selectorWindow = new Window { Width = 1000, Height = 800, Content = earthquakeSeries.DisplayControl };
            selectorWindow.Show();
            await Task.Delay(500, deadline.Token);
            var replaySelector = earthquakeSeries.DisplayControl.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.Name == "HistoricalReplayModeSelector");
            Require((HistoricalReplayMode)replaySelector.SelectedValue! == HistoricalReplayMode.StationWaveform, "Default real-station selection");
            Require(replaySelector.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("真实逐站") == true), "Real-station label rendered");
            replaySelector.SelectedValue = HistoricalReplayMode.Standard;
            Require(earthquakeSeries.SelectedHistoricalReplayMode == HistoricalReplayMode.Standard, "Standard replay selection binding");
            replaySelector.SelectedValue = HistoricalReplayMode.StationWaveform;
            LocalizationCulture.SetLanguage("ja");
            await Task.Delay(150, deadline.Token);
            Require(replaySelector.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("実測観測点") == true), "Selector Japanese hot switch");
            LocalizationCulture.SetLanguage("zh-Hans");
            await Task.Delay(150, deadline.Token);
            Capture("waveform-selector.png", selectorWindow);
            selectorWindow.Close();
            var main = (MainViewModel)App.MainWindow!.DataContext!;
            main.SelectedSeries = series;
            await Task.Delay(300, deadline.Token);
            var button = series.DisplayControl.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DisplayModeButton");
            var menu = (MenuFlyout)button.Flyout!;
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Require(items.Length == 4, "Four display menu choices");
            foreach (var (index, mode) in new[] { (0, KyoshinMonitorDisplayMode.Pga), (2, KyoshinMonitorDisplayMode.MeasuredAndForecast), (3, KyoshinMonitorDisplayMode.Forecast), (1, KyoshinMonitorDisplayMode.RealtimeIntensity) })
            {
                menu.ShowAt(button);
                await Task.Delay(100, deadline.Token);
                Require(items[index].Command != null, $"Mode command {mode}");
                items[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(100, deadline.Token);
                Require(config.KyoshinMonitor.DisplayMode == mode, $"Mode command changed config: {mode}");
                Require(items[index].IsChecked && items.Count(i => i.IsChecked) == 1, $"Radio menu: {mode}");
                var restored = JsonSerializer.Deserialize<KyoshinEewViewerConfiguration>(JsonSerializer.Serialize(config))!;
                Require(restored.KyoshinMonitor.DisplayMode == mode && restored.Eew.FillForecastIntensity == KyoshinMonitorDisplay.ShowsForecast(mode), "Persisted mode");
                menu.Hide();
            }
            series.SelectForecastMode();
            Require(series.DisplayDataStatus.Contains("没有预测"), "No forecast state");
            LocalizationCulture.SetLanguage("ja");
            Require(series.DisplayModeName.Contains("予想"), "Japanese hot switch");
            LocalizationCulture.SetLanguage("zh-Hans");
            Require(series.DisplayModeName.Contains("预测"), "Chinese hot switch");
            series.SelectMeasuredAndForecastMode();
            var liveHost = (RealtimeEarthquakeInformationHost)series.CurrentInformationHost;
            var liveController = (EewController)typeof(RealtimeEarthquakeInformationHost)
                .GetProperty("EewController", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(liveHost)!;
            var liveLayer = series.MapDisplayParameter.OverlayLayers!.OfType<KyoshinMonitorLayer>().Single();
            config.KyoshinMonitor.KeepReceiveDuringReplay = false;
            config.Eew.SwitchAtAnnounce = true;
            config.Map.AutoFocus = false;
            var earthquake = new HistoricalReplayHypocenter(new(2024, 1, 1, 16, 10, 22, 500),
                "石川県能登地方", new Location(37.5f, 137.2f), 7.6f, 16, JmaIntensity.Int7);
            var historicalEvent = new EarthquakeEvent("20240101161022")
            {
                Time = earthquake.OccurrenceTime, Place = earthquake.Place, Location = earthquake.Location,
                Magnitude = earthquake.Magnitude!.Value, Depth = earthquake.Depth, Intensity = earthquake.Intensity,
            };
            earthquakeSeries.HistoricalEarthquakes.Add(historicalEvent);
            earthquakeSeries.SelectedHistoricalReplayMode = HistoricalReplayMode.Standard;
            main.SelectedSeries = earthquakeSeries;
            var startReplay = earthquakeSeries.PlayHistoricalEarthquakeCommand.ExecuteAsync(historicalEvent);
            var session = series.HistoricalReplay ?? throw new InvalidOperationException("Standalone replay not created");
            var host = session.ReplayFileInformationHost;
            var window = ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows
                .OfType<SeriesWindow>().Single(w => w.DataContext is SeriesWindowViewModel vm && vm.Series == session);
            Require(!window.Topmost && window.Owner == null, "Replay is a nonmodal independent window");
            Require(!window.FindControl<Button>("HomeButton")!.IsVisible, "Replay uses its own epicenter navigation control");
            Require(main.SelectedSeries == earthquakeSeries, "Opening replay preserves main selected history tab");
            Require(!config.MultiWindow.SeriesWindows.ContainsKey("historical-replay"), "Replay is not persisted as a main tab");
            RequireLiveIsolation("loading");
            RequireHistoricalFocus("loading");
            await Task.Delay(300, deadline.Token);
            RequireReplayLayout();
            Capture("independent-loading.png", window);
            await startReplay.WaitAsync(deadline.Token);
            Require(host.IsRunning, $"Standard archive started: {host.WarningMessage}");
            Require(host.IsStationWaveformReplay, "Standard replay automatically loads archived station waveforms when images are unavailable");
            host.TogglePlayback();
            RequireHistoricalFocus("initial");
            await Task.Delay(500, deadline.Token);
            var map = window.FindControl<MapControl>("Map") ?? throw new InvalidOperationException("Independent replay map not found");
            button = session.DisplayControl.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DisplayModeButton");
            menu = (MenuFlyout)button.Flyout!;
            Require(Math.Abs(map.CenterLocation.Latitude - earthquake.Location!.Latitude) < 0.2 &&
                Math.Abs(map.CenterLocation.Longitude - earthquake.Location.Longitude) < 0.2,
                $"Initial map center: {map.CenterLocation}");
            config.Map.AutoFocus = true;
            CaptureReplay("independent-initial.png");
            var reports = host.CurrentData!.OfType<KEViJsonReplayData>()
                .Select(d => JsonSerializer.Deserialize<Eew>(d.Json)!).ToArray();
            Require(reports.Length == 46, $"Noto reports: {reports.Length}");
            Require(!host.IsHistoricalPropagationReplay, "Archive mode");
            var runner = (ReplayFileRunner)typeof(ReplayFileEarthquakeInformationHost)
                .GetProperty("Runner", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            var checks = new List<object>();

            await SeekAsync(runner.StartTime);
            Require(host.Eews.Length == 0, "No report before first issue");
            Require(session.CurrentEew == null && string.IsNullOrEmpty(session.CurrentEewTitle), "No report title before the first report");
            Require(session.DisplayControl.FindControl<Border>("ReplayHypocenterPanel")!.IsEffectivelyVisible,
                "Catalog fallback before the first report");
            RequireHistoricalFocus("before-first-report");
            checks.Add(new { phase = "before-first-report", count = host.Eews.Length,
                latitude = map.CenterLocation.Latitude, longitude = map.CenterLocation.Longitude });
            await SeekAsync(reports[0].ReceiveTime.AddMilliseconds(50));
            Require(host.Eews.Single().SerialNo == reports[0].SerialNo, "First report restored");
            await Task.Delay(150, deadline.Token);
            CaptureReplay("independent-first.png");
            var reportCard = session.DisplayControl.FindControl<Border>("ReplayEewCard")!;
            var reportTitle = GetReportTitle(reportCard);
            Require(reportTitle.IsEffectivelyVisible && reportTitle.Text?.Contains("01") == true, "Report title is always visible outside the EEW tab");
            RequireEewPanel(reports[0]);
            checks.Add(new { phase = "first", serial = host.Eews.Single().SerialNo, magnitude = host.Eews.Single().Hypocenter?.Magnitude });
            await SeekAsync(reports[^1].ReceiveTime.AddMilliseconds(50));
            Require(host.Eews.Single().SerialNo == reports[^1].SerialNo, "Last report restored");
            await Task.Delay(300, deadline.Token);
            CaptureReplay("independent-last.png");
            var currentReport = host.Eews.Single();
            reportTitle = GetReportTitle(reportCard);
            Require(reportTitle.IsEffectivelyVisible && reportTitle.Text?.Contains("46") == true &&
                (!currentReport.IsFinal || reportTitle.Text.Contains("最终") || reportTitle.Text.Contains("最終")),
                $"Latest report number and final state in the upper-left panel: '{reportTitle.Text}', model='{session.CurrentEewTitle}', final={currentReport.IsFinal}, visible={reportTitle.IsEffectivelyVisible}");
            RequireEewPanel(currentReport);
            Require(host.MapDisplayParameter.CustomColorMap?.Values.Sum(m => m.Count) > 0, "Combined mode forecast regions colored");
            checks.Add(new { phase = "last", serial = host.Eews.Single().SerialNo, magnitude = host.Eews.Single().Hypocenter?.Magnitude,
                regions = host.Eews.Single().IntensityForecastMap?.Count });
            Require(main.SelectedSeries == earthquakeSeries, "Historical reports do not trigger live automatic tab switching");
            session.SelectRealtimeIntensityMode();
            Require(host.MapDisplayParameter.CustomColorMap == null, "Measured mode removes forecast fill");
            session.SelectForecastMode();
            Require(host.HasForecastData && !host.IsImageForecast, "Forecast telegram selected");
            await Task.Delay(300);
            CaptureReplay("independent-forecast.png");
            session.SelectPgaMode();
            Require(host.MapDisplayParameter.CustomColorMap == null, "PGA removes forecast fill");
            Require(host.IsStationWaveformReplay || session.DisplayDataStatus.Contains("PGA"), "Historical data source or missing PGA indicated");
            await Task.Delay(300);
            CaptureReplay("independent-pga-no-data.png");
            session.SelectMeasuredAndForecastMode();
            Require(host.HasForecastData, "Combined mode restores forecast");
            menu.ShowAt(button);
            await Task.Delay(300);
            CaptureReplay("independent-menu.png");
            menu.Hide();
            var oldWidth = window.Width;
            var oldHeight = window.Height;
            window.Width = 850;
            window.Height = 700;
            await Task.Delay(500);
            Require(button.Bounds.Width >= 290 && button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == session.DisplayModeName), "Compact window mode selector");
            RequireReplayLayout();
            CaptureReplay("independent-compact.png");
            window.Width = oldWidth;
            window.Height = oldHeight;
            await SeekAsync(reports[0].ReceiveTime.AddMilliseconds(50));
            Require(host.Eews.Single().SerialNo == reports[0].SerialNo, "Backward seek removes later reports");
            RequireEewPanel(reports[0]);
            reportTitle = GetReportTitle(reportCard);
            Require(reportTitle.IsEffectivelyVisible && reportTitle.Text?.Contains("01") == true &&
                !reportTitle.Text.Contains("最終"), "Report number rewinds with replay time");
            CaptureReplay("independent-first.png");
            await SeekAsync(runner.StartTime);
            RequireHistoricalFocus("rewind-before-first-report");
            await SeekAsync(reports[0].ReceiveTime.AddMilliseconds(50));
            host.SelectedPlaybackSpeed = 8;
            host.TogglePlayback();
            await Task.Delay(2200);
            host.TogglePlayback();
            Require(host.Eews.Single().SerialNo > reports[0].SerialNo, "Reports advance during playback");
            checks.Add(new { phase = "playing", serial = host.Eews.Single().SerialNo });
            Require(host.HistoricalReplayAvailableFrames == 0, "No fabricated old station frames");
            Require(config.KyoshinMonitor.DisplayMode == KyoshinMonitorDisplayMode.MeasuredAndForecast, "Replay preserves selected display mode");
            await SeekAsync(runner.EndTime);
            // Station recordings can finish before the last EEW's three-minute expiry.
            if (runner.EndTime - reports[^1].ReceiveTime >= TimeSpan.FromMinutes(3))
                RequireHistoricalFocus("after-reports-expire");
            else
                Require(host.Eews.Single().SerialNo == reports[^1].SerialNo, "Unexpired final report remains at waveform end");
            RequireLiveIsolation("standard playback and seek");
            LocalizationCulture.SetLanguage("ja");
            await Task.Delay(150, deadline.Token);
            Require(window.Title!.Contains("地震リプレイ") && session.ReplayExitTooltip.Contains("閉じる"), "Replay title and close tooltip hot switch to Japanese");
            reportTitle = GetReportTitle(reportCard);
            Require(reportTitle.Text?.Contains("緊急地震速報") == true && reportTitle.Text?.Contains("報") == true, "Report title hot switches to Japanese");
            LocalizationCulture.SetLanguage("zh-Hans");
            await Task.Delay(150, deadline.Token);
            Require(window.Title!.Contains("历史地震回放") && session.ReplayExitTooltip.Contains("关闭"), "Replay title and close tooltip hot switch to Chinese");
            await series.StartHistoricalReplayAsync(earthquake, HistoricalReplayMode.StationWaveform).WaitAsync(deadline.Token);
            Require(ReferenceEquals(series.HistoricalReplay, session), "Existing replay window is reused");
            Require(host.IsStationWaveformReplay && host.IsRunning, $"Real waveform started: {host.WarningMessage}");
            host.TogglePlayback();
            Require(session.IsPgaMode && series.IsMeasuredAndForecastMode, "Waveform PGA display does not alter live display mode");
            Require(host.ObservationPoints.Length >= 20, $"Noto actual stations: {host.ObservationPoints.Length}");
            Require(host.HistoricalReplayReportCount == 46, "Waveforms preserve 46 EEW reports");
            runner = (ReplayFileRunner)typeof(ReplayFileEarthquakeInformationHost)
                .GetProperty("Runner", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            RequireHistoricalFocus("waveform-initial");
            await SeekAsync(earthquake.OccurrenceTime.AddSeconds(45));
            Require(host.ObservationPoints.Count(p => p.LatestPga != null) >= 20, "Measured station samples are visible");
            Require(host.ObservationPoints.Count(p => p.LatestIntensity != null) >= 20, "Waveform reference intensity is available");
            Require(host.HistoricalReplayDataSummary.Contains("非官方") && host.ReplayIntensityHeading.Contains("参考"), "Reference intensity is explicitly distinguished from official observations");
            Require(host.ReplayMaximumPga != "--" && host.ReplayMaximumIntensity != "--", "Numeric replay maxima are visible");
            var pgas = host.ObservationPoints.ToDictionary(p => p.Code, p => p.LatestPga);
            var intensities = host.ObservationPoints.ToDictionary(p => p.Code, p => p.LatestIntensity);
            window.Width = 1000;
            window.Height = 800;
            await Task.Delay(500, deadline.Token);
            RequireReplayLayout();
            CaptureReplay("independent-waveform-noto.png");
            var sourceButton = session.DisplayControl.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReplayDataSourceButton");
            sourceButton.Flyout!.ShowAt(sourceButton);
            await Task.Delay(300, deadline.Token);
            var sourceContent = (Control)((Flyout)sourceButton.Flyout).Content!;
            Require(TopLevel.GetTopLevel(sourceContent) != null && sourceContent.Bounds.Height > 0, "Data source flyout opens");
            Require(sourceContent.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == host.HistoricalReplayDataSummary), "Data source flyout shows bound source and calculation details");
            CaptureReplay("independent-waveform-source.png");
            sourceButton.Flyout.Hide();
            session.SelectRealtimeIntensityMode();
            Require(session.DisplayModeName.Contains("参考") && session.IntensityLegendTitle.Contains("参考"), "Waveform map labels identify reference intensity");
            Require(host.StationWaveformReadings.Zip(host.StationWaveformReadings.Skip(1))
                .All(pair => double.Parse(pair.First.IntensityValue) >= double.Parse(pair.Second.IntensityValue)), "Paused station table immediately sorts by intensity");
            await Task.Delay(500, deadline.Token);
            CaptureReplay("independent-waveform-intensity.png");
            var tabs = session.DisplayControl.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "ReplayDataTabs");
            tabs.SelectedIndex = 1;
            await Task.Delay(300, deadline.Token);
            CaptureReplay("independent-waveform-eew.png");
            var detailButton = session.DisplayControl.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Flyout is Flyout && b != sourceButton);
            detailButton.Flyout!.ShowAt(detailButton);
            await Task.Delay(300, deadline.Token);
            var detailContent = (ScrollViewer)((Flyout)detailButton.Flyout).Content!;
            var detailPanel = (KyoshinEewViewer.Series.KyoshinMonitor.Controls.EewPanel)detailContent.Content!;
            Require(TopLevel.GetTopLevel(detailPanel) != null && detailPanel.Bounds.Height > 0, "EEW detail flyout opens");
            Require(ReferenceEquals(detailPanel.DataContext, host.Eews.Single()) && detailPanel.ShowAccuracy,
                "EEW detail flyout preserves the selected report and accuracy details");
            Require(detailPanel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == host.Eews.Single().Hypocenter?.Place),
                "EEW detail flyout renders the report hypocenter");
            detailButton.Flyout.Hide();
            tabs.SelectedIndex = 0;
            var selector = KyoshinEewViewerApp.Selector!;
            var originalTheme = selector.SelectedWindowTheme;
            selector.SelectedWindowTheme = selector.WindowThemes!.Single(t => t.Meta.Identifier == "Dark");
            await Task.Delay(500, deadline.Token);
            CaptureReplay("independent-waveform-dark.png");
            window.Width = 1600;
            window.Height = 900;
            await Task.Delay(500, deadline.Token);
            RequireReplayLayout();
            CaptureReplay("independent-waveform-wide.png");
            selector.SelectedWindowTheme = originalTheme;
            session.SelectPgaMode();
            checks.Add(new { phase = "waveform-noto", stations = host.ObservationPoints.Length,
                observed = host.ObservationPoints.Count(p => p.LatestPga != null), summary = host.HistoricalReplayDataSummary,
                maximumPga = host.ReplayMaximumPga, maximumIntensity = host.ReplayMaximumIntensity });
            await SeekAsync(earthquake.OccurrenceTime.AddSeconds(55));
            Require(host.ObservationPoints.Any(p => p.LatestPga != pgas[p.Code]), "Station measurements change with actual time");
            await SeekAsync(earthquake.OccurrenceTime.AddSeconds(45));
            Require(host.ObservationPoints.All(p => p.LatestPga == pgas[p.Code]), "Backward seek restores identical observations");
            Require(host.ObservationPoints.All(p => p.LatestIntensity == intensities[p.Code]), "Backward seek restores identical reference intensity");
            var stoppedTime = host.CurrentDisplayTime;
            var liveTime = liveHost.CurrentTime;
            await Task.Delay(1200, deadline.Token);
            Require(host.CurrentDisplayTime == stoppedTime, "Paused waveform clock stays still");
            Require(liveHost.CurrentTime > liveTime, "Live clock continues while historical replay is paused");
            window.Width = 850;
            window.Height = 620;
            await Task.Delay(500, deadline.Token);
            RequireReplayLayout();
            CaptureReplay("independent-waveform-compact.png");
            host.SelectedPlaybackSpeed = 8;
            host.TogglePlayback();
            await Task.Delay(1200, deadline.Token);
            host.TogglePlayback();
            Require(host.CurrentDisplayTime > stoppedTime.AddSeconds(5), "Waveform playback advances at selected speed");
            RequireLiveIsolation("waveform playback");
            var now = liveHost.CurrentTime;
            liveController.Update(new Eew
            {
                Id = "isolation-test-live", Source = EewSource.JmaArchive, DisplaySource = "TEST ONLY",
                ReceiveTime = now, SerialNo = 1, IsFinal = false, IsWarning = false, MaxIntensity = JmaIntensity.Int1,
                Hypocenter = new EewHypocenter { OccurrenceTime = now, Place = "TEST ONLY", Location = new Location(34.7f, 135.5f), Magnitude = 3, Depth = 10, IsTemporary = false },
            }, now);
            await Task.Delay(1000, deadline.Token);
            Require(main.SelectedSeries == series, "New live EEW still activates main monitor during historical replay");
            Require(liveHost.Eews.Single().Id == "isolation-test-live" && liveLayer.CurrentEews!.Single().Id == "isolation-test-live", "New live EEW reaches main host and map layer");
            Require(host.Eews.All(e => e.Id != "isolation-test-live"), "Live EEW never appears in the historical window");
            var liveMap = App.MainWindow!.FindControl<MainView>("MainView")!.FindControl<MapControl>("Map")!;
            config.Map.AutoFocus = false;
            await Task.Delay(500, deadline.Token);
            var liveCenter = liveMap.CenterLocation;
            var liveBound = series.MapNavigationRequest?.Bound;
            await SeekAsync(earthquake.OccurrenceTime.AddSeconds(45));
            session.SelectForecastMode();
            await Task.Delay(500, deadline.Token);
            Require(series.IsMeasuredAndForecastMode && liveBound == series.MapNavigationRequest?.Bound, "Replay controls leave live mode and navigation bounds unchanged");
            Require(liveMap.CenterLocation.Latitude == liveCenter.Latitude && liveMap.CenterLocation.Longitude == liveCenter.Longitude, "Historical seek does not move main map");
            Capture("independent-live-main.png");
            window.Width = 1100;
            window.Height = 800;
            await Task.Delay(500, deadline.Token);
            CaptureReplay("independent-replay-window.png");
            await session.ReturnToRealtimeCommand.ExecuteAsync(null);
            Require(series.HistoricalReplay == null && !window.IsVisible, "Replay close control closes only the historical window");
            for (var i = 0; i < 100 && host.CurrentData != null; i++)
                await Task.Delay(50, deadline.Token);
            Require(host.CurrentData == null && !host.IsRunning, "Closing releases replay runner and data");
            RequireLiveIsolation("closed");
            var cancelledStart = series.StartHistoricalReplayAsync(earthquake, HistoricalReplayMode.StationWaveform);
            var cancelledSession = series.HistoricalReplay!;
            var cancelledHost = cancelledSession.ReplayFileInformationHost;
            Require(cancelledHost.IsHistoricalReplayLoading, "Reopened replay has its own loading session");
            await cancelledSession.ReturnToRealtimeCommand.ExecuteAsync(null);
            var reopen = series.StartHistoricalReplayAsync(earthquake);
            var reopenedSession = series.HistoricalReplay!;
            Require(!ReferenceEquals(reopenedSession, cancelledSession), "Immediate reopen allocates independent session");
            await cancelledStart.WaitAsync(deadline.Token);
            await reopen.WaitAsync(deadline.Token);
            Require(ReferenceEquals(series.HistoricalReplay, reopenedSession), "Old close cannot clear newly opened session");
            Require(!cancelledHost.IsRunning && !cancelledHost.IsHistoricalReplayLoading, "Close during download cancels old loading");
            Require(reopenedSession.ReplayFileInformationHost.IsRunning, "Replay can start normally after close during loading");
            RequireLiveIsolation("reopened");
            await reopenedSession.ReturnToRealtimeCommand.ExecuteAsync(null);
            liveController.Clear();
            LocalizationCulture.SetLanguage("ja");
            await Task.Delay(100, deadline.Token);
            Require(session.CurrentEewTypeTitle.Contains("緊急地震速報"), "Japanese EEW panel hot switch");
            LocalizationCulture.SetLanguage("zh-Hans");
            await Task.Delay(100, deadline.Token);
            Require(session.CurrentEewTypeTitle.Contains("紧急地震速报"), "Chinese EEW panel hot switch");
            checks.Add(new { phase = "independence", liveReception = true, selectedTabPreserved = true, separateModes = true,
                liveEewDelivered = true, liveMapPreserved = true, closeAndReopen = true, cancelLoading = true });
            File.WriteAllText("result.json", JsonSerializer.Serialize(new { passed = true, checks }, new JsonSerializerOptions { WriteIndented = true }));

            void CaptureReplay(string path) => Capture(path, window);

            void RequireReplayLayout()
            {
                var view = (HistoricalReplayView)session.DisplayControl;
                var header = view.FindControl<Border>("ReplayHeader")!;
                var sidebar = view.FindControl<Border>("ReplayReadingsPanel")!;
                var transport = view.FindControl<Border>("ReplayTransport")!;
                Require(header.Bounds.Height == 76 && sidebar.Bounds.Width == 336 && transport.Bounds.Height == 112,
                    "Replay regions have stable dimensions");
                Require(Math.Abs(header.Bounds.Bottom - sidebar.Bounds.Top) < 0.01 && Math.Abs(sidebar.Bounds.Bottom - transport.Bounds.Top) < 0.01,
                    "Replay regions meet without overlap");
                Require(transport.Bounds.Width == view.Bounds.Width, "Transport spans the full window");
                var upperLeft = view.FindControl<StackPanel>("ReplayUpperLeftPanel")!;
                var hypocenterPanel = view.FindControl<Border>("ReplayHypocenterPanel")!;
                var eewPanel = view.FindControl<Grid>("ReplayEewSummaryPanel")!;
                Require(hypocenterPanel.IsEffectivelyVisible == (session.CurrentEew == null) &&
                    eewPanel.IsEffectivelyVisible == (session.CurrentEew != null) && Math.Abs(upperLeft.Bounds.Width - 340) < 0.01,
                    "Current report and catalog fallback are mutually exclusive");
                var panelPosition = upperLeft.TranslatePoint(default, view)!.Value;
                Require(Math.Abs(panelPosition.X - 12) < 0.01 && Math.Abs(panelPosition.Y - 88) < 0.01,
                    "The epicenter panel stays at the map's upper left");
                Require(panelPosition.X + upperLeft.Bounds.Width < sidebar.Bounds.Left &&
                    panelPosition.Y + upperLeft.Bounds.Height < transport.Bounds.Top,
                    "The upper-left panel does not overlap the sidebar or playback controls");
                Require(Math.Abs(session.MapDisplayParameter.Padding.Left - (panelPosition.X + upperLeft.Bounds.Width + 10)) < 0.01 &&
                    Math.Abs(session.WidgetRect.Width - upperLeft.Bounds.Width) < 0.01 && Math.Abs(session.WidgetRect.Height - upperLeft.Bounds.Height) < 0.01,
                    $"The map focuses beside the whole upper-left panel: bounds={upperLeft.Bounds}, position={panelPosition}, padding={session.MapDisplayParameter.Padding.Left}");
                if (session.CurrentEew == null)
                {
                    var panelText = string.Join("\n", hypocenterPanel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
                    Require(panelText.Contains("石川県能登地方") && panelText.Contains("7.6") && panelText.Contains("16") &&
                        panelText.Contains("16:10") && panelText.Contains("震源和震度信息"), "Epicenter details are directly readable");
                    Require(view.FindControl<IntensityIcon>("ReplayHypocenterIntensity")!.Intensity == JmaIntensity.Int7,
                        "The catalog maximum intensity icon is visible on the map");
                }
                else
                    RequireEewPanel(host.Eews.Single());
                var select = view.FindControl<Button>("DisplayModeButton")!;
                var legend = view.FindControl<Grid>("ReplayLegend")!;
                var selectorPosition = select.TranslatePoint(default, view)!.Value;
                var legendPosition = legend.TranslatePoint(default, view)!.Value;
                Require(Math.Abs(select.Bounds.Width - 340) < 0.01 && selectorPosition.X + select.Bounds.Width < legendPosition.X,
                    "Mode selector and legend are aligned without overlap");
                Require(view.FindControl<Slider>("ReplayTimeline")!.Bounds.Width > 350, "Replay timeline remains usable");
                foreach (var text in view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
                {
                    var textPosition = text.TranslatePoint(default, view)!.Value;
                    Require(text.FontSize >= 12, $"'{text.Name}:{text.Text}' is too small: {text.FontSize}px");
                    Require(text.Bounds.Width > 0 && text.Bounds.Height > 0,
                        $"Text has no rendered area: {text.Name}:{text.Text}");
                    var textRight = textPosition.X + text.Bounds.Width;
                    var textBottom = textPosition.Y + text.Bounds.Height;
                    if (textPosition.X < -0.01 || textPosition.Y < -0.01 || textRight > view.Bounds.Width + 0.01 || textBottom > view.Bounds.Height + 0.01)
                    {
                        var clippedByAncestor = text.GetVisualAncestors().OfType<Control>().Any(ancestor => ancestor.ClipToBounds &&
                            (textPosition.X < ancestor.TranslatePoint(default, view)!.Value.X - 0.01 ||
                             textPosition.Y < ancestor.TranslatePoint(default, view)!.Value.Y - 0.01 ||
                             textRight > ancestor.TranslatePoint(default, view)!.Value.X + ancestor.Bounds.Width + 0.01 ||
                             textBottom > ancestor.TranslatePoint(default, view)!.Value.Y + ancestor.Bounds.Height + 0.01));
                        Require(clippedByAncestor,
                            $"Text is outside its replay window: {text.Name}:{text.Text}, position={textPosition}, bounds={text.Bounds}, view={view.Bounds}");
                    }
                }
            }

            void RequireEewPanel(Eew expected)
            {
                var view = (HistoricalReplayView)session.DisplayControl;
                var panel = view.FindControl<Grid>("ReplayEewSummaryPanel")!;
                Require(panel.IsEffectivelyVisible && session.CurrentEew?.Id == expected.Id &&
                    session.CurrentEew.SerialNo == expected.SerialNo,
                    "Compact EEW summary shows the current report");
                var card = view.FindControl<Border>("ReplayEewCard")!;
                var title = GetReportTitle(card);
                Require(title.Text?.Contains(expected.SerialNo.ToString("00")) == true &&
                    (!expected.IsFinal || title.Text.Contains("最终") || title.Text.Contains("最終")), "EEW card uses the current serial and final state");
                var intensity = card.FindControl<IntensityIcon>("ReplayEewMaximumIntensity")!;
                Require(intensity.Intensity == expected.MaxIntensity, "EEW summary uses the current forecast intensity");
                Require(card.FindControl<TextBlock>("ReplayEewPlace")!.Text == expected.Hypocenter?.Place &&
                    card.FindControl<TextBlock>("ReplayEewMagnitude")!.Text == $"M{expected.Hypocenter?.Magnitude:0.0}" &&
                    card.FindControl<TextBlock>("ReplayEewDepth")!.Text == $"{expected.Hypocenter?.Depth} km" &&
                    card.FindControl<TextBlock>("ReplayEewOccurrenceTime")!.Text == expected.Hypocenter?.OccurrenceTime.ToString("dd HH:mm:ss") &&
                    card.FindControl<TextBlock>("ReplayEewSource")!.Text == expected.DisplaySource, "EEW card fields match the current report");
                Require(view.FindControl<Border>("ReplayObservedPanel")!.IsEffectivelyVisible == host.HasReplayObservedData,
                    "Observed data is independent of EEW and only appears when measurements exist");
                var observed = view.FindControl<Border>("ReplayObservedPanel")!;
                var forecastPosition = panel.TranslatePoint(default, view)!.Value;
                var observedPosition = observed.TranslatePoint(default, view)!.Value;
                Require(observedPosition.Y >= forecastPosition.Y + panel.Bounds.Height - 1 &&
                    observedPosition.Y <= forecastPosition.Y + panel.Bounds.Height + 9 || !observed.IsEffectivelyVisible,
                    $"The forecast and observed sections form one continuous upper-left information panel: forecast={forecastPosition}+{panel.Bounds}, observed={observedPosition}+{observed.Bounds}");
                var metrics = card.FindControl<StackPanel>("ReplayEewMetrics")!;
                var magnitudeText = card.FindControl<TextBlock>("ReplayEewMagnitude")!;
                var depthText = card.FindControl<TextBlock>("ReplayEewDepth")!;
                var intensityPosition = intensity.TranslatePoint(default, view)!.Value;
                var magnitudePosition = magnitudeText.TranslatePoint(default, view)!.Value;
                var depthPosition = depthText.TranslatePoint(default, view)!.Value;
                var metricsPosition = metrics.TranslatePoint(default, view)!.Value;
                Require(metricsPosition.X + metrics.Bounds.Width <= intensityPosition.X + 1 &&
                    magnitudePosition.X >= metricsPosition.X && depthPosition.X >= metricsPosition.X,
                    "Magnitude and depth stay in the left metric column beside the intensity icon");
                Require(title.IsEffectivelyVisible &&
                    title.Bounds.Width > 0 && intensity.Bounds.Width > 0,
                    "Compact report title and intensity icon render");
            }

            TextBlock GetReportTitle(Border card) => card.FindControl<TextBlock>("ReplayEewTitle")!;

            void RequireLiveIsolation(string phase)
            {
                Require(ReferenceEquals(series.CurrentInformationHost, liveHost) && !series.NowReplaying && !series.IsReplayFileActive, $"Main host remains realtime ({phase})");
                Require((bool)typeof(RealtimeEarthquakeInformationHost).GetProperty("IsRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(liveHost)!, $"Live reception is running ({phase})");
                Require(series.IsMeasuredAndForecastMode && config.Eew.FillForecastIntensity, $"Main display settings preserved ({phase})");
                Require(!ReferenceEquals(liveLayer, session.MapDisplayParameter.OverlayLayers!.OfType<KyoshinMonitorLayer>().Single()), $"Maps own separate layers ({phase})");
            }

            async Task SeekAsync(DateTime time)
            {
                host.SeekPlayback((time - runner.StartTime).TotalSeconds / (runner.EndTime - runner.StartTime).TotalSeconds);
                await Task.Delay(350);
            }

            void RequireHistoricalFocus(string phase)
            {
                Require(host.MapNavigationRequest?.Bound is { } bound &&
                    Math.Abs(bound.Center.X - earthquake.Location!.Latitude) < 0.001 &&
                    Math.Abs(bound.Center.Y - earthquake.Location.Longitude) < 0.001,
                    $"Historical map focus ({phase}): {host.MapNavigationRequest?.Bound}");
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText("result.json", JsonSerializer.Serialize(new { passed = false, error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            Environment.ExitCode = 1;
        }
        finally
        {
            (Application.Current!.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)!.Shutdown(Environment.ExitCode);
        }
    }

    private static void Capture(string path, Window? target = null)
    {
        var window = target ?? App.MainWindow!;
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
            Require(PrintWindow(handle, memory, 2), "Native window capture");
            SelectObject(memory, previous);
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            Require(GetDIBits(dc, nativeBitmap, 0, (uint)height, bitmap.GetPixels(), ref header, 0) != 0, "Read native capture");
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var output = File.Create(path);
            data.SaveTo(output);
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
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint count, IntPtr pixels, ref BitmapHeader header, uint usage);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
