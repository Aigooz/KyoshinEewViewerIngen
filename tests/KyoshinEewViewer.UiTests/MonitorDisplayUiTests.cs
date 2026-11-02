using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.UiTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text.Json;

namespace KyoshinEewViewer.UiTests;

public sealed class MonitorDisplayUiTests
{
	[Fact]
	public void HistoricalReplayConfigurationDefaultsToMeasuredAndForecastWithoutChangingLiveSettings()
	{
		var config = new KyoshinEewViewerConfiguration();
		config.KyoshinMonitor.DisplayMode = KyoshinMonitorDisplayMode.RealtimeIntensity;
		config.Eew.FillForecastIntensity = false;

		var replayConfig = HistoricalReplaySeries.CreateReplayConfiguration(config);

		Assert.Equal(KyoshinMonitorDisplayMode.MeasuredAndForecast, replayConfig.KyoshinMonitor.DisplayMode);
		Assert.True(replayConfig.Eew.FillForecastIntensity);
		Assert.Equal(KyoshinMonitorDisplayMode.RealtimeIntensity, config.KyoshinMonitor.DisplayMode);
		Assert.False(config.Eew.FillForecastIntensity);
	}

	[AvaloniaFact]
	public void HistoricalReplaySelectorDefaultsToRealStationsAndSupportsBothChoicesAndLanguages()
	{
		var language = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "ja";
		LocalizationCulture.SetLanguage("zh-Hans");
		var services = new ServiceCollection();
		services.AddSingleton(new KyoshinEewViewerConfiguration());
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		using var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);
		var series = provider.GetRequiredService<EarthquakeSeries>();
		series.IsHistoricalDatabase = true;
		series.RecreateDisplayControl();
		var window = new Window { Width = 1000, Height = 800, Content = series.DisplayControl };
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();
			var selector = series.DisplayControl.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "HistoricalReplayModeSelector");
			Assert.Equal(2, selector.ItemCount);
			Assert.Equal(HistoricalReplayMode.StationWaveform, selector.SelectedValue);
			Assert.Contains("真实逐站", Ui.VisibleTexts(selector));
			selector.SelectedValue = HistoricalReplayMode.Standard;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(HistoricalReplayMode.Standard, series.SelectedHistoricalReplayMode);
			selector.SelectedValue = HistoricalReplayMode.StationWaveform;
			LocalizationCulture.SetLanguage("ja");
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(HistoricalReplayMode.StationWaveform, series.SelectedHistoricalReplayMode);
			Assert.Contains("実測観測点", Ui.VisibleTexts(selector));
		}
		finally
		{
			window.Close();
			LocalizationCulture.SetLanguage(language);
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void ModeMenuSwitchesAndPersistsAllFourModesAndHotSwitchesLanguage()
	{
		var language = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "ja";
		LocalizationCulture.SetLanguage("zh-Hans");
		var config = new KyoshinEewViewerConfiguration();
		config.Update.Enable = false;
		var services = new ServiceCollection();
		services.AddSingleton(config);
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		using var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);
		var series = provider.GetRequiredService<KyoshinMonitorSeries>();
		series.RecreateDisplayControl();
		var window = new Window { Width = 1000, Height = 800, Content = series.DisplayControl };
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();
			var button = series.DisplayControl.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DisplayModeButton");
			var menu = Assert.IsType<MenuFlyout>(button.Flyout);
			var items = menu.Items.OfType<MenuItem>().ToArray();
			Assert.Equal(4, items.Length);
			foreach (var (index, mode) in new[] { (0, KyoshinMonitorDisplayMode.Pga), (2, KyoshinMonitorDisplayMode.MeasuredAndForecast), (3, KyoshinMonitorDisplayMode.Forecast), (1, KyoshinMonitorDisplayMode.RealtimeIntensity) })
			{
				menu.ShowAt(button);
				Dispatcher.UIThread.RunJobs();
				Assert.NotNull(items[index].Command);
				items[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(mode, config.KyoshinMonitor.DisplayMode);
				Assert.True(items[index].IsChecked);
				Assert.Single(items, i => i.IsChecked);
				Assert.Contains(series.DisplayModeName, Ui.VisibleTexts(window));
				var restored = JsonSerializer.Deserialize<KyoshinEewViewerConfiguration>(JsonSerializer.Serialize(config))!;
				Assert.Equal(mode, restored.KyoshinMonitor.DisplayMode);
				Assert.Equal(KyoshinMonitorDisplay.ShowsForecast(mode), restored.Eew.FillForecastIntensity);
				menu.Hide();
			}
			series.SelectForecastMode();
			Assert.Contains("没有预测", series.DisplayDataStatus);
			LocalizationCulture.SetLanguage("ja");
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("予想", series.DisplayModeName);
			Assert.Equal(KyoshinMonitorDisplayMode.Forecast, config.KyoshinMonitor.DisplayMode);
			config.Eew.FillForecastIntensity = false;
			Assert.True(series.IsRealtimeIntensityMode);
			config.Eew.FillForecastIntensity = true;
			Assert.True(series.IsMeasuredAndForecastMode);
		}
		finally
		{
			window.Close();
			LocalizationCulture.SetLanguage(language);
			Dispatcher.UIThread.RunJobs();
		}
	}
}
