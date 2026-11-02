using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.KyoshinMonitor.Controls;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using KyoshinEewViewer.Services.Workflows;
using KyoshinEewViewer.UiTests.Infrastructure;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using KyoshinEewViewer.Views.SettingPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace KyoshinEewViewer.UiTests;

public sealed class LocalizationUiTests
{
	private sealed class BindingSource
	{
		public double Speed { get; init; } = 1.5;
		public string Input { get; set; } = "stored value";
	}

	[AvaloniaFact]
	public void LanguageSwitchRefreshesTextAndInlineRunsWithoutReplacingUncommittedInput()
	{
		var application = Avalonia.Application.Current!;
		var previousLifetime = application.ApplicationLifetime;
		var previousCulture = CultureInfo.CurrentCulture;
		var previousUiCulture = CultureInfo.CurrentUICulture;
		var previousDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
		var previousDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
		var previousResourceCulture = Properties.Resources.Culture;
		var source = new BindingSource();
		var localizedText = new TextBlock();
		var languageLabel = LocalizedExtension.GetValue("Language");
		localizedText.Bind(TextBlock.TextProperty, new Binding(nameof(LocalizedValue.Value))
		{
			Source = languageLabel,
		});
		var localizedButton = new Button();
		localizedButton.Bind(ContentControl.ContentProperty, new Binding(nameof(LocalizedValue.Value))
		{
			Source = languageLabel,
		});

		var formattedText = new TextBlock();
		formattedText.Bind(TextBlock.TextProperty, new Binding(nameof(BindingSource.Speed))
		{
			Source = source,
			Converter = LocalizedFormatConverter.Instance,
			ConverterParameter = "PlaybackSpeedFormat",
		});

		var run = new Run();
		run.Bind(Run.TextProperty, new Binding(nameof(BindingSource.Speed))
		{
			Source = source,
			Converter = LocalizedFormatConverter.Instance,
			ConverterParameter = "PlaybackSpeedFormat",
		});
		var textWithInline = new TextBlock
		{
			Inlines = new InlineCollection { new Span { Inlines = new InlineCollection { run } } },
		};
		var input = new TextBox();
		input.Bind(TextBox.TextProperty, new Binding(nameof(BindingSource.Input))
		{
			Source = source,
			Mode = BindingMode.TwoWay,
			UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
		});
		var workflowDescription = new DummyAction().DisplayControl as TextBlock
			?? throw new InvalidOperationException("Workflow description is not a TextBlock");
		var seriesMeta = new SeriesMeta(typeof(object), "earthquake", "native name", null!, true);
		var localizedSeriesName = new TextBlock();
		localizedSeriesName.Bind(TextBlock.TextProperty, new Binding(nameof(SeriesMeta.LocalizedName)) { Source = seriesMeta });
		var shakePanel = new ShakeDetectedRegionPanel { Level = KyoshinEventLevel.Strong };

		var mainWindow = new Window
		{
			Width = 420,
			Height = 160,
			Content = new StackPanel
			{
				Children = { localizedText, localizedButton, formattedText, workflowDescription, localizedSeriesName, shakePanel },
			},
		};
		var settingsWindow = new Window
		{
			Width = 420,
			Height = 160,
			Content = new StackPanel
			{
				Children = { textWithInline, input },
			},
		};
		var lifetime = new ClassicDesktopStyleApplicationLifetime { MainWindow = mainWindow };
		application.ApplicationLifetime = lifetime;
		try
		{
			mainWindow.Show();
			settingsWindow.Show();
			Assert.Contains(mainWindow, lifetime.Windows);
			Assert.Contains(settingsWindow, lifetime.Windows);
			LocalizationCulture.SetLanguage("ja");
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("表示言語", localizedText.Text);
			Assert.Equal("表示言語", localizedButton.Content);
			Assert.Equal("再生速度: 1.5 倍", formattedText.Text);
			Assert.Equal("再生速度: 1.5 倍", run.Text);
			Assert.Contains("何もしない", workflowDescription.Text);
			Assert.Equal("地震情報", localizedSeriesName.Text);
			Assert.Equal("強い揺れを検知", shakePanel.Title);

			input.Text = "unfinished edit";
			Assert.Equal("stored value", source.Input);
			LocalizationCulture.SetLanguage("zh-Hans");
			Dispatcher.UIThread.RunJobs();

			Assert.Equal("显示语言", localizedText.Text);
			Assert.Equal("显示语言", localizedButton.Content);
			Assert.Equal("播放速度：1.5 倍", formattedText.Text);
			Assert.Equal("播放速度：1.5 倍", run.Text);
			Assert.Contains("不执行任何操作", workflowDescription.Text);
			Assert.Equal("地震信息", localizedSeriesName.Text);
			Assert.Equal("检测到较强震动", shakePanel.Title);
			Assert.Equal("unfinished edit", input.Text);
			Assert.Equal("stored value", source.Input);
		}
		finally
		{
			LocalizationCulture.SetLanguage(previousUiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "ja");
			mainWindow.Close();
			settingsWindow.Close();
			application.ApplicationLifetime = previousLifetime;
			Properties.Resources.Culture = previousResourceCulture;
			CultureInfo.CurrentCulture = previousCulture;
			CultureInfo.CurrentUICulture = previousUiCulture;
			CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
			CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUiCulture;
		}
	}

	[AvaloniaFact]
	public void LanguageSelectorHotSwitchesTheOpenSettingsWindowInBothDirections()
	{
		var application = Avalonia.Application.Current!;
		var previousLifetime = application.ApplicationLifetime;
		var previousCulture = CultureInfo.CurrentCulture;
		var previousUiCulture = CultureInfo.CurrentUICulture;
		var previousDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
		var previousDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
		var previousResourceCulture = Properties.Resources.Culture;
		LocalizationCulture.SetLanguage("ja");

		var config = new KyoshinEewViewerConfiguration();
		config.Update.Enable = false;
		var services = new ServiceCollection();
		services.AddSingleton(config);
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);

		var window = new SettingWindow { DataContext = provider.GetRequiredService<SettingWindowViewModel>() };
		var lifetime = new ClassicDesktopStyleApplicationLifetime { MainWindow = window };
		application.ApplicationLifetime = lifetime;
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();

			var generalPage = window.GetVisualDescendants().OfType<GeneralPage>().Single();
			var languageSelector = generalPage.GetVisualDescendants().OfType<ComboBox>().First();
			var viewModel = (SettingWindowViewModel)window.DataContext!;

			Assert.Equal("ja", viewModel.Language);
			Assert.Equal("設定 - KyoshinEewViewer for ingen", window.Title);
			Assert.Contains("外観･基本設定", Ui.VisibleTexts(window));
			Assert.Contains("言語はすぐに切り替わります。", Ui.VisibleTexts(generalPage));

			languageSelector.SelectedValue = "zh-Hans";
			Dispatcher.UIThread.RunJobs();

			Assert.Equal("zh-Hans", viewModel.Language);
			Assert.Equal("设置 - KyoshinEewViewer for ingen", window.Title);
			Assert.Contains("外观与基本设置", Ui.VisibleTexts(window));
			Assert.Contains("语言会立即切换。", Ui.VisibleTexts(generalPage));
			Assert.Equal("zh-Hans", languageSelector.SelectedValue);
			Assert.True(window.IsVisible);
			Assert.Contains(window, lifetime.Windows);

			viewModel.SelectedSettingPage = viewModel.SettingPages.Single(page => page.Title == "VOICEVOX");
			Dispatcher.UIThread.RunJobs();
			var voicevoxPage = window.GetVisualDescendants().OfType<VoicevoxPage>().Single();
			Assert.Contains("说话人列表尚未加载", Ui.VisibleTexts(voicevoxPage));

			viewModel.SelectedSettingPage = viewModel.SettingPages.Single(page => page.Title == "外观与基本设置");
			Dispatcher.UIThread.RunJobs();
			generalPage = window.GetVisualDescendants().OfType<GeneralPage>().Single();
			languageSelector = generalPage.GetVisualDescendants().OfType<ComboBox>().First();

			languageSelector.SelectedValue = "ja";
			Dispatcher.UIThread.RunJobs();

			Assert.Equal("ja", viewModel.Language);
			Assert.Equal("設定 - KyoshinEewViewer for ingen", window.Title);
			Assert.Contains("外観･基本設定", Ui.VisibleTexts(window));
			Assert.Contains("言語はすぐに切り替わります。", Ui.VisibleTexts(generalPage));
			Assert.True(window.IsVisible);
			Assert.Contains(window, lifetime.Windows);
			Assert.Same(window, lifetime.MainWindow);
		}
		finally
		{
			LocalizationCulture.SetLanguage(previousUiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "ja");
			window.Close();
			Dispatcher.UIThread.RunJobs();
			application.ApplicationLifetime = previousLifetime;
			Properties.Resources.Culture = previousResourceCulture;
			CultureInfo.CurrentCulture = previousCulture;
			CultureInfo.CurrentUICulture = previousUiCulture;
			CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
			CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUiCulture;
			provider.Dispose();
		}
	}
}
