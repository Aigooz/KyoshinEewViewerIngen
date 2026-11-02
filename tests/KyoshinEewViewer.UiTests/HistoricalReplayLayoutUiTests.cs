using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Controls;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinEewViewer.UiTests.Infrastructure;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using KyoshinMonitorLib;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Location = KyoshinMonitorLib.Location;

namespace KyoshinEewViewer.UiTests;

public sealed class HistoricalReplayLayoutUiTests
{
	[AvaloniaFact]
	public void ReplaySeriesWindowBindsDisplayControlAfterItIsCreated()
	{
		LocalizationCulture.SetLanguage("zh-Hans");
		var config = new KyoshinEewViewerConfiguration();
		config.Update.Enable = false;
		var services = new ServiceCollection();
		services.AddSingleton(config);
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		using var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);
		var live = provider.GetRequiredService<KyoshinMonitorSeries>();
		using var replay = new HistoricalReplaySeries(config, live.ReplayFileInformationHost, () => { });
		var viewModel = new SeriesWindowViewModel(replay, config);
		var window = new SeriesWindow();
		using var bindings = new BindingErrorRecorder();
		try
		{
			viewModel.AttachToSeries();
			window.DataContext = viewModel;
			window.Show();
			Dispatcher.UIThread.RunJobs();

			var scaleBox = window.FindControl<MinScaleViewbox>("SeriesScaleBox")!;
			var content = Assert.IsType<ContentControl>(scaleBox.Child);
			var replayView = Assert.IsType<HistoricalReplayView>(content.Content);
			Assert.Same(replay.DisplayControl, replayView);
			Assert.True(replayView.IsEffectivelyVisible);
			Assert.True(replayView.Bounds.Width > 0 && replayView.Bounds.Height > 0);
			Assert.Null(replayView.FindControl<Button>("HistoricalTsunamiPreviousButton"));
			Assert.Null(replayView.FindControl<Button>("HistoricalTsunamiNextButton"));
			Assert.Null(replayView.FindControl<Slider>("HistoricalTsunamiTimeline"));
			Assert.NotNull(replayView.FindControl<Slider>("ReplayTimeline"));
			Assert.NotNull(replayView.FindControl<Border>("HistoricalTsunamiReplayPanel"));
			Assert.NotNull(replayView.FindControl<Border>("HistoricalTsunamiArchivePanel"));
			Assert.True(replayView.FindControl<Border>("ReplayHeader")!.Bounds.Width > 0);
			Assert.True(replayView.FindControl<Border>("ReplayReadingsPanel")!.Bounds.Width > 0);
			Assert.True(replayView.FindControl<Border>("ReplayTransport")!.Bounds.Height > 0);
			Assert.Empty(bindings.Errors);
		}
		finally
		{
			window.Close();
			viewModel.DetachFromSeries();
		}
	}

	[AvaloniaTheory]
	[InlineData(850, 620)]
	[InlineData(1000, 800)]
	[InlineData(1600, 900)]
	public void ReplayHasStableNonOverlappingHeaderSidebarAndTransport(double width, double height)
	{
		LocalizationCulture.SetLanguage("zh-Hans");
		var config = new KyoshinEewViewerConfiguration();
		config.Update.Enable = false;
		var services = new ServiceCollection();
		services.AddSingleton(config);
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		using var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);
		var live = provider.GetRequiredService<KyoshinMonitorSeries>();
		var host = live.ReplayFileInformationHost;
		host.CurrentHistoricalHypocenter = new(new(2024, 1, 1, 16, 10, 22), "石川県能登地方", new Location(37.5f, 137.2f), 7.6f, 16, JmaIntensity.Int7);
		using var replay = new HistoricalReplaySeries(config, host, () => { });
		replay.RecreateDisplayControl();
		using var bindings = new BindingErrorRecorder();
		var view = Assert.IsType<HistoricalReplayView>(replay.DisplayControl);
		var window = new Window { Width = width, Height = height, Content = view };
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();
			var header = view.FindControl<Border>("ReplayHeader")!;
			var replayEew = view.FindControl<Grid>("ReplayEewSummaryPanel")!;
			Assert.False(replayEew.IsEffectivelyVisible);
			var replayEewPanel = view.FindControl<EewPanel>("ReplayEewPanel")!;
			Assert.False(view.FindControl<Border>("ReplayObservedPanel")!.IsEffectivelyVisible);
			var sidebar = view.FindControl<Border>("ReplayReadingsPanel")!;
			var regionIntensity = view.FindControl<Border>("ReplayRegionIntensityPanel")!;
			var transport = view.FindControl<Border>("ReplayTransport")!;
			Assert.Equal(76, header.Bounds.Height);
			Assert.Equal(336, sidebar.Bounds.Width);
			Assert.True(regionIntensity.IsEffectivelyVisible);
			Assert.True(regionIntensity.Bounds.Width <= 168);
			var regionIntensityPosition = regionIntensity.TranslatePoint(default, view)!.Value;
			Assert.True(regionIntensityPosition.X + regionIntensity.Bounds.Width < sidebar.Bounds.Left);
			Assert.True(regionIntensityPosition.Y + regionIntensity.Bounds.Height <= transport.Bounds.Top);
			host.RefreshReplayReadings(new(2024, 1, 1, 16, 10, 30),
			[
				CreateObservationPoint("01", "宮城県", 5.1),
				CreateObservationPoint("02", "宮城県", 6.2),
				CreateObservationPoint("03", "福島県", 4.0),
				CreateObservationPoint("04", "岩手県", 3.4),
			]);
			Dispatcher.UIThread.RunJobs();
			var regionRows = regionIntensity.GetVisualDescendants().OfType<ItemsControl>().Single();
			Assert.Equal(2, regionRows.Items.Count);
			Assert.Contains("宮城県", Ui.VisibleTexts(regionIntensity));
			Assert.Contains("福島県", Ui.VisibleTexts(regionIntensity));
			Assert.DoesNotContain("岩手県", Ui.VisibleTexts(regionIntensity));
			Assert.Contains(regionRows.GetVisualDescendants().OfType<IntensityIcon>(),
				icon => icon.IsEffectivelyVisible && icon.Intensity == JmaIntensity.Int6Upper);
			Assert.Equal(144, transport.Bounds.Height);
			Assert.Equal(width, transport.Bounds.Width);
			var hypocenterPanel = view.FindControl<Border>("ReplayHypocenterPanel")!;
			Assert.True(hypocenterPanel.IsEffectivelyVisible);
			Assert.Equal(340, hypocenterPanel.Bounds.Width);
			var panelPosition = hypocenterPanel.TranslatePoint(default, view)!.Value;
			Assert.Equal(12, panelPosition.X);
			Assert.Equal(header.Bounds.Bottom + 12, panelPosition.Y);
			Assert.True(panelPosition.X + hypocenterPanel.Bounds.Width < sidebar.Bounds.Left);
			Assert.True(panelPosition.Y + hypocenterPanel.Bounds.Height < transport.Bounds.Top);
			var panelTexts = Ui.VisibleTexts(hypocenterPanel);
			Assert.Contains("震源和震度信息", panelTexts);
			Assert.Contains("强震监视器震度", Ui.VisibleTexts(regionIntensity));
			Assert.Contains("石川県能登地方", panelTexts);
			Assert.Contains("7.6", panelTexts);
			Assert.Contains("16", panelTexts);
			Assert.Contains("16:10", panelTexts);
			Assert.Equal(15, view.FindControl<TextBlock>("ReplayHypocenterTitle")!.FontSize);
			Assert.Equal(18, view.FindControl<TextBlock>("ReplayHypocenterPlace")!.FontSize);
			Assert.Equal(20, view.FindControl<TextBlock>("ReplayHypocenterMagnitude")!.FontSize);
			Assert.Equal(18, view.FindControl<TextBlock>("ReplayHypocenterDepth")!.FontSize);
			Assert.Equal(JmaIntensity.Int7, view.FindControl<IntensityIcon>("ReplayHypocenterIntensity")!.Intensity);
			host.Eews =
			[
				new()
				{
					Id = "layout-test", Source = EewSource.JmaArchive, DisplaySource = "TEST ONLY",
					ReceiveTime = new(2024, 1, 1, 16, 10, 45), SerialNo = 2, IsFinal = false,
					MaxIntensity = JmaIntensity.Int6Lower, IsWarning = true,
					Hypocenter = new()
					{
						OccurrenceTime = new(2024, 1, 1, 16, 10, 20), Place = "石川県能登地方",
						Location = new Location(37.5f, 137.2f), Magnitude = 7.1f, Depth = 10, IsTemporary = false,
					},
				},
			];
			Dispatcher.UIThread.RunJobs();
			Assert.True(replayEew.IsEffectivelyVisible);
			var upperLeft = view.FindControl<StackPanel>("ReplayUpperLeftPanel")!;
			var upperLeftPosition = upperLeft.TranslatePoint(default, view)!.Value;
			Assert.True(upperLeftPosition.X + upperLeft.Bounds.Width < sidebar.Bounds.Left);
			Assert.True(upperLeftPosition.Y + upperLeft.Bounds.Height < transport.Bounds.Top);
			Assert.Equal(upperLeft.Bounds, replay.WidgetRect);
			var eewCard = replayEewPanel.FindControl<Grid>("EewPanelRoot")!;
			Assert.True(eewCard.Classes.Contains("warning"));
			var eewTitle = replayEewPanel.FindControl<TextBlock>("EewReportTitle")!;
			Assert.True(eewTitle.IsEffectivelyVisible);
			Assert.Contains("第 02 报", eewTitle.Text);

			host.Eews = [host.Eews[0] with { SerialNo = 3, IsFinal = true }];
			Dispatcher.UIThread.RunJobs();
			var replayEewTitle = replayEewPanel.FindControl<TextBlock>("EewFinalReportTitle")!;
			Assert.True(replayEewTitle.IsVisible);
			Assert.Contains("第 03 报", replayEewTitle.Text);
			Assert.Contains("最终报", replayEewTitle.Text);
			Assert.False(hypocenterPanel.IsEffectivelyVisible);
			Assert.False(view.FindControl<Border>("ReplayObservedPanel")!.IsEffectivelyVisible);
			Assert.Equal("石川県能登地方", replayEewPanel.FindControl<TextBlock>("EewHypocenterPlace")!.Text);
			Assert.Equal("7.1", replayEewPanel.FindControl<TextBlock>("EewHypocenterMagnitude")!.Text);
			Assert.Equal("10", replayEewPanel.FindControl<TextBlock>("EewHypocenterDepth")!.Text);
			AssertReadableReplayText(view);
			var magnitude = replayEewPanel.FindControl<TextBlock>("EewHypocenterMagnitude")!;
			var depth = replayEewPanel.FindControl<TextBlock>("EewHypocenterDepth")!;
			var intensity = replayEewPanel.FindControl<IntensityIcon>("EewMaximumIntensity")!;
			var magnitudePosition = magnitude.TranslatePoint(default, view)!.Value;
			var depthPosition = depth.TranslatePoint(default, view)!.Value;
			var intensityPosition = intensity.TranslatePoint(default, view)!.Value;
			Assert.True(magnitudePosition.X + magnitude.Bounds.Width <= intensityPosition.X);
			Assert.True(depthPosition.X + depth.Bounds.Width <= intensityPosition.X);
			Assert.Equal(JmaIntensity.Int6Lower, intensity.Intensity);
			Assert.Contains("第 03 报", replayEewTitle.Text);
			Assert.Contains("最终报", replayEewTitle.Text);
			Assert.Equal(0, view.FindControl<TabControl>("ReplayDataTabs")!.SelectedIndex);
			Assert.Equal(header.Bounds.Bottom, sidebar.Bounds.Top);
			Assert.Equal(sidebar.Bounds.Bottom, transport.Bounds.Top);
			var selector = view.FindControl<Button>("DisplayModeButton")!;
			Assert.Equal(340, selector.Bounds.Width);
			var timeline = view.FindControl<Slider>("ReplayTimeline")!;
			Assert.True(timeline.Bounds.Width > 350);
			var legend = view.FindControl<Grid>("ReplayLegend")!;
			var legendPosition = legend.TranslatePoint(default, view)!.Value;
			var selectorPosition = selector.TranslatePoint(default, view)!.Value;
			Assert.True(selectorPosition.X + selector.Bounds.Width < legendPosition.X);
			Assert.True(legendPosition.X + legend.Bounds.Width <= width);
			var progress = view.FindControl<StackPanel>("ReplayLoadingProgress")!;
			Assert.False(progress.IsVisible);
			host.IsHistoricalReplayLoading = true;
			Dispatcher.UIThread.RunJobs();
			Assert.True(progress.IsVisible);
			Assert.True(view.FindControl<ScrollViewer>("ReplayStationScroll")!.Bounds.Height > 100);
			Assert.Equal(transport.Bounds.Top, sidebar.Bounds.Bottom);
			replay.SelectPgaMode();
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("PGA", Ui.VisibleTexts(selector).Single(t => t.Contains("PGA")));
			var tabs = view.FindControl<TabControl>("ReplayDataTabs")!;
			Assert.Equal(3, tabs.ItemCount);
			tabs.SelectedIndex = 1;
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("当前时刻暂无地震预警", Ui.VisibleTexts(tabs));
			var tsunamiReplay = view.FindControl<Border>("HistoricalTsunamiReplayPanel")!;
			var tsunamiArchive = view.FindControl<Border>("HistoricalTsunamiArchivePanel")!;
			Assert.True(tsunamiReplay.IsEffectivelyVisible);
			Assert.True(tsunamiArchive.IsEffectivelyVisible);
			Assert.Same(upperLeft, tsunamiReplay.Parent);
			Assert.DoesNotContain(tsunamiReplay, tabs.GetVisualDescendants());
			Assert.Contains(tsunamiArchive, tabs.GetVisualDescendants());
			Assert.Contains("当前津波警报", Ui.VisibleTexts(tsunamiReplay));
			Assert.Contains("津波资料", Ui.VisibleTexts(tsunamiArchive));
			Assert.Null(view.FindControl<Slider>("HistoricalTsunamiTimeline"));
			tabs.SelectedIndex = 2;
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("当前津波警报区域", Ui.VisibleTexts(tabs));
			Assert.Contains("当前回放时刻尚未发布津波公告。", Ui.VisibleTexts(tabs));
			var tsunamiAreas = new[]
			{
				new HistoricalTsunamiAreaDisplay("宮城県", "10m以上", TsunamiLevel.MajorWarning),
				new HistoricalTsunamiAreaDisplay("岩手県", "8.5m以上", TsunamiLevel.Warning),
				new HistoricalTsunamiAreaDisplay("福島県", "9.3m以上", TsunamiLevel.Advisory),
			};
			var sidebarTsunamiAreas = view.FindControl<ItemsControl>("HistoricalTsunamiReplayAreas")!;
			var fullTsunamiAreas = view.FindControl<ItemsControl>("HistoricalTsunamiAreaList")!;
			sidebarTsunamiAreas.ItemsSource = tsunamiAreas;
			fullTsunamiAreas.ItemsSource = tsunamiAreas;
			Dispatcher.UIThread.RunJobs();
			AssertTsunamiSeverityBadgeWidths(sidebarTsunamiAreas);
			AssertTsunamiSeverityBadgeWidths(fullTsunamiAreas);
			tabs.SelectedIndex = 1;
			LocalizationCulture.SetLanguage("ja");
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("現在の津波警報", Ui.VisibleTexts(tsunamiReplay));
			Assert.Contains("津波資料", Ui.VisibleTexts(tsunamiArchive));
			Assert.Contains("現在の津波警報・予報区", Ui.VisibleTexts(tabs));
			Assert.Contains("強震モニタ震度", Ui.VisibleTexts(regionIntensity));
			Assert.Contains("この時刻の緊急地震速報はありません", Ui.VisibleTexts(tabs));
			Assert.Contains("震源･震度情報", Ui.VisibleTexts(hypocenterPanel));
			Assert.Contains("緊急地震速報", replayEewTitle.Text);
			Assert.Contains("第03報", replayEewTitle.Text);
			Assert.Contains("最終", replayEewTitle.Text);
			Assert.Contains("最大震度", Ui.VisibleTexts(replayEew));
			AssertReadableReplayText(view);
			intensityPosition = intensity.TranslatePoint(default, view)!.Value;
			Assert.True(magnitude.TranslatePoint(default, view)!.Value.X + magnitude.Bounds.Width <= intensityPosition.X);
			Assert.True(depth.TranslatePoint(default, view)!.Value.X + depth.Bounds.Width <= intensityPosition.X);
			Assert.Contains("緊急地震速報", replayEewTitle.Text);
			Assert.Contains("第03報", replayEewTitle.Text);
			Assert.Contains("最終", replayEewTitle.Text);
			host.Eews = [];
			Dispatcher.UIThread.RunJobs();
			Assert.True(hypocenterPanel.IsEffectivelyVisible);
			Assert.False(replayEew.IsEffectivelyVisible);
			Assert.Equal(new Thickness(upperLeftPosition.X + upperLeft.Bounds.Width + 10, 76, 336, 144), replay.MapDisplayParameter.Padding);
			host.CurrentHistoricalHypocenter = new(new(2024, 1, 1, 16, 10, 22), null, null, null, 0, JmaIntensity.Unknown);
			Dispatcher.UIThread.RunJobs();
			Assert.True(view.FindControl<TextBlock>("ReplayHypocenterVeryShallow")!.IsEffectivelyVisible);
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterDepth")!.IsEffectivelyVisible);
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterDepthUnit")!.IsEffectivelyVisible);
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterUnknownDepth")!.IsEffectivelyVisible);
			Assert.Contains("ごく浅い", Ui.VisibleTexts(hypocenterPanel));
			host.CurrentHistoricalHypocenter = new(new(2024, 1, 1, 16, 10, 22), null, null, null, -1, JmaIntensity.Unknown);
			Dispatcher.UIThread.RunJobs();
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterVeryShallow")!.IsEffectivelyVisible);
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterDepth")!.IsEffectivelyVisible);
			Assert.False(view.FindControl<TextBlock>("ReplayHypocenterDepthUnit")!.IsEffectivelyVisible);
			Assert.True(view.FindControl<TextBlock>("ReplayHypocenterUnknownDepth")!.IsEffectivelyVisible);
			Assert.DoesNotContain("-1", Ui.VisibleTexts(hypocenterPanel));
			Assert.False(view.FindControl<IntensityIcon>("ReplayHypocenterIntensity")!.IsEffectivelyVisible);
			Assert.True(view.FindControl<TextBlock>("ReplayHypocenterUnknownIntensity")!.IsEffectivelyVisible);
			var readingsToggle = view.FindControl<Button>("ReplayReadingsToggleButton")!;
			readingsToggle.Command!.Execute(null);
			Dispatcher.UIThread.RunJobs();
			Assert.True(replay.IsReplayReadingsCollapsed);
			Assert.Equal(40, sidebar.Bounds.Width);
			Assert.False(view.FindControl<TabControl>("ReplayDataTabs")!.IsEffectivelyVisible);
			Assert.True(readingsToggle.IsEffectivelyVisible);
			Assert.Equal(new Thickness(upperLeftPosition.X + upperLeft.Bounds.Width + 10, 76, 40, 144), replay.MapDisplayParameter.Padding);
			var transportToggle = view.FindControl<Button>("ReplayTransportToggleButton")!;
			transportToggle.Command!.Execute(null);
			Dispatcher.UIThread.RunJobs();
			Assert.True(replay.IsReplayTransportCollapsed);
			Assert.Equal(48, view.FindControl<Border>("ReplayTransportCollapsed")!.Bounds.Height);
			Assert.True(view.FindControl<Border>("ReplayTransportCollapsed")!.IsEffectivelyVisible);
			Assert.False(transportToggle.IsEffectivelyVisible);
			var collapsedTransportToggle = view.FindControl<Button>("ReplayTransportCollapsedToggleButton")!;
			Assert.True(collapsedTransportToggle.IsEffectivelyVisible);
			Assert.Equal(view.Bounds.Width, collapsedTransportToggle.Bounds.Width);
			Assert.Equal(48, collapsedTransportToggle.Bounds.Height);
			Assert.Contains("展开回放控制栏", view.FindControl<TextBlock>("ReplayTransportCollapsedLabel")!.Text);
			Assert.Equal(new Thickness(upperLeftPosition.X + upperLeft.Bounds.Width + 10, 76, 40, 48), replay.MapDisplayParameter.Padding);
			readingsToggle.Command.Execute(null);
			Ui.Click(window, collapsedTransportToggle);
			Dispatcher.UIThread.RunJobs();
			Assert.False(replay.IsReplayReadingsCollapsed);
			Assert.False(replay.IsReplayTransportCollapsed);
			Assert.True(transportToggle.IsEffectivelyVisible);
			Assert.False(collapsedTransportToggle.IsEffectivelyVisible);
			Assert.Equal(336, sidebar.Bounds.Width);
			Assert.Equal(144, view.FindControl<Border>("ReplayTransport")!.Bounds.Height);
			Assert.Empty(bindings.Errors);
		}
		finally
		{
			window.Close();
			host.IsHistoricalReplayLoading = false;
			LocalizationCulture.SetLanguage("zh-Hans");
		}
	}

	private static RealtimeObservationPoint CreateObservationPoint(string code, string region, double intensity)
	{
		var point = new RealtimeObservationPoint(new KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint.ObservationPointV2
		{
			Code = code,
			Name = code,
			Region = region,
			Type = ObservationPointType.Unknown,
			Location = new Location(38, 140),
			Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
		});
		point.LatestIntensity = intensity;
		return point;
	}

	private static void AssertReadableReplayText(HistoricalReplayView view)
	{
		foreach (var text in view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
		{
			Assert.True(text.FontSize >= 12, $"'{text.Name}:{text.Text}' is too small: {text.FontSize}px");
			Assert.True(text.Bounds.Width > 0 && text.Bounds.Height > 0, $"'{text.Name}:{text.Text}' has no rendered area");
			var position = text.TranslatePoint(default, view);
			Assert.NotNull(position);
			Assert.True(position.Value.X >= -0.01 && position.Value.X + text.Bounds.Width <= view.Bounds.Width + 0.01 &&
				position.Value.Y >= -0.01 && position.Value.Y + text.Bounds.Height <= view.Bounds.Height + 0.01,
				$"'{text.Name}:{text.Text}' falls outside the replay window: {position}+{text.Bounds}");
		}
	}

	private static void AssertTsunamiSeverityBadgeWidths(ItemsControl areas)
	{
		var badges = areas.GetVisualDescendants().OfType<Border>()
			.Where(border => border.Classes.Contains("tsunami-major") || border.Classes.Contains("tsunami-warning") ||
				border.Classes.Contains("tsunami-advisory"))
			.ToArray();
		Assert.Equal(3, badges.Length);
		Assert.All(badges, badge => Assert.Equal(60, badge.Bounds.Width));
	}
}
