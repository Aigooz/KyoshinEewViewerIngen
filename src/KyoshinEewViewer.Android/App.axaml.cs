using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Android.Controls;
using KyoshinEewViewer.Android.Services;
using KyoshinEewViewer.Android.ViewModels;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.CustomControl;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Notification;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Services.Audio;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using R3;
using System;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace KyoshinEewViewer.Android;

public class App : Avalonia.Application
{
	private const string LogTag = "KEViStartup";
	private static Control? _mainView;
	private static bool _initializationInProgress;
	private static string? _startupStatus;
	private static string? _startupError;
	public static Control? MainView
	{
		get => _mainView;
		set {
			_mainView = value;
			if (value == null)
			{
				KyoshinEewViewerApp.TopLevelControl = null;
			}
			else if (TopLevel.GetTopLevel(value) is { } topLevel)
			{
				KyoshinEewViewerApp.TopLevelControl = topLevel;
			}
			else
			{
				// The single-view root is assigned before Avalonia attaches it to the
				// Android window. Refresh the shared storage-provider host once the
				// visual tree is live so SAF pickers can open.
				value.AttachedToVisualTree += (_, _) =>
					KyoshinEewViewerApp.TopLevelControl = TopLevel.GetTopLevel(value);
			}
			if (value is MobileStartupView startupView)
				ApplyStartupState(startupView);
		}
	}
	public static MobileMainViewModel? MobileViewModel { get; private set; }
	public static bool IsMobileShellReady { get; private set; }

	public override void Initialize()
	{
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Avalonia Application.Initialize entered");
		AvaloniaXamlLoader.Load(this);
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Avalonia Application.Initialize completed");
	}

	public override void OnFrameworkInitializationCompleted()
	{
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Framework initialization started");
		KyoshinEewViewerApp.Application = this;

		// フォントリソースのURLメモ
		// "avares://KyoshinEewViewer.Core/Assets/Fonts/NotoSansJP-Regular.otf"
		// "avares://KyoshinEewViewer.Core/Assets/Fonts/NotoSansJP-Bold.otf"
		// "avares://KyoshinEewViewer.Core/Assets/Fonts/FontAwesome6Free-Solid-900.otf"
		// "avares://FluentAvalonia/Fonts/FluentAvalonia.ttf"
		if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
		{
			KyoshinEewViewerApp.Selector ??= ThemeSelector.Create(null);
			global::Android.Util.Log.Info(
				LogTag,
				$"[{AndroidApp.StartupElapsedMilliseconds} ms] Theme selector created");
			KyoshinEewViewerApp.Selector.EnableThemes(this);

			var config = ServiceLocator.Current.RequireService<KyoshinEewViewerConfiguration>();
			LocalizationCulture.SetLanguage(config.Language);
			if (NativeMenu.GetMenu(this)?.Items.FirstOrDefault() is NativeMenuItem settingsMenuItem)
				settingsMenuItem.Header = LocalizedExtension.Get("SettingsGeneral");

			// NOTE: 旧バージョンからの移行
			if (config.Theme.WindowThemeName is string windowTheme)
			{
				config.Theme.WindowTheme = KyoshinEewViewerApp.Selector.WindowThemes?.FirstOrDefault(t => t.Meta.Identifier == windowTheme)?.Meta ?? config.Theme.WindowTheme;
				config.Theme.WindowThemeName = null; // 古い設定を削除
			}
			if (config.Theme.IntensityThemeName is string intensityTheme)
			{
				config.Theme.IntensityTheme = KyoshinEewViewerApp.Selector.IntensityThemes?.FirstOrDefault(t => t.Meta.Identifier == intensityTheme)?.Meta ?? config.Theme.IntensityTheme;
				config.Theme.IntensityThemeName = null; // 古い設定を削除
			}

			KyoshinEewViewerApp.Selector.ApplyTheme(config.Theme.WindowTheme, config.Theme.IntensityTheme);
			global::Android.Util.Log.Info(
				LogTag,
				$"[{AndroidApp.StartupElapsedMilliseconds} ms] Themes applied");
			KyoshinEewViewerApp.Selector.ObservePropertyChanged(x => x.SelectedWindowTheme)
				.Subscribe(x =>
				{
					if (x?.Meta.Type == ThemeType.Temporary)
						return;
					if (x != null)
						config.Theme.WindowTheme = x.Meta;
					if (x != null)
						ConfigurationLoader.Save(config);
				});
			KyoshinEewViewerApp.Selector.ObservePropertyChanged(x => x.SelectedIntensityTheme)
				.Subscribe(x =>
				{
					// Intensity icons use a Skia paint snapshot rather than resolving
					// theme resources on every frame. Temporary edit previews must
					// refresh that snapshot too.
					Dispatcher.UIThread.Post(() => FixedObjectRenderer.UpdateIntensityPaintCache(this));
					if (x?.Meta.Type == ThemeType.Temporary)
						return;
					if (x != null)
						config.Theme.IntensityTheme = x.Meta;
					if (x != null)
						ConfigurationLoader.Save(config);
				});

			// Activity recreation must not strand the new Activity on the startup view.
			if (IsMobileShellReady && MobileViewModel is { } readyViewModel)
			{
				var readyMainView = new MobileMainView { DataContext = readyViewModel };
				singleViewPlatform.MainView = MainView = readyMainView;
				base.OnFrameworkInitializationCompleted();
				return;
			}

			// Complete a cheap frame first. Android treats the entire process startup as an ANR
			// window, while the shared monitoring engine eagerly creates every desktop series UI.
			var startupView = new MobileStartupView();
			startupView.RestartRequested += OnStartupRestartRequested;
			singleViewPlatform.MainView = MainView = startupView;
			ApplyStartupState(startupView);
			global::Android.Util.Log.Info(
				LogTag,
				$"[{AndroidApp.StartupElapsedMilliseconds} ms] Startup view attached");
		}

		base.OnFrameworkInitializationCompleted();
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Framework initialization completed");
	}

	public static void RequestMobileInitialization()
	{
		if (Current is not App app ||
			app.ApplicationLifetime is not ISingleViewApplicationLifetime lifetime ||
			_initializationInProgress ||
			IsMobileShellReady)
			return;

		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Focused activity requested mobile initialization");
		app.StartMobileInitialization(lifetime);
	}

	private void StartMobileInitialization(
		ISingleViewApplicationLifetime lifetime)
	{
		if (_initializationInProgress || IsMobileShellReady)
			return;
		_initializationInProgress = true;
		_ = InitializeMobileExperienceAsync(lifetime);
	}

	private void OnStartupRestartRequested(object? sender, EventArgs e)
	{
		if (IsMobileShellReady)
			return;
		ShowStartupError("Restarting KEVi...");
		if (!RestartApplication())
			ShowStartupError("Restart failed. Close KEVi from recent apps, then launch it again.");
	}

	private async Task InitializeMobileExperienceAsync(
		ISingleViewApplicationLifetime lifetime)
	{
		try
		{
			// Let the lightweight startup view reach the compositor before loading the shared
			// engine. The engine constructors do substantial synchronous work and must never
			// occupy the Android UI thread during process startup.
			await Task.Delay(750);
			var stopwatch = Stopwatch.StartNew();
			UpdateStartupStatus(LocalizedExtension.Get("MobileStartupPreparing"));

			global::Android.Util.Log.Info(LogTag, "Creating lightweight shared engine view model");
			var mainViewModel = ServiceLocator.Current.RequireService<MainViewModel>();
			global::Android.Util.Log.Info(LogTag,
				$"Lightweight shared engine view model ready in {stopwatch.ElapsedMilliseconds} ms");

			var progress = new Progress<string>(message =>
			{
				UpdateStartupStatus(message);
				global::Android.Util.Log.Info(
					LogTag,
					$"[{AndroidApp.StartupElapsedMilliseconds} ms] {message}");
			});
			await mainViewModel.InitializeAsync(progress);
			global::Android.Util.Log.Info(LogTag,
				$"Shared engine initialized incrementally in {stopwatch.ElapsedMilliseconds} ms");

			// The foreground service is only marked as monitoring after the shared engine
			// has completed initialization. Keeping these states separate prevents a live
			// service process from being reported as a working monitor after Activity/process
			// recreation.
			MonitoringForegroundService.SetEngineRunning(true);
			InitializeMobileViewModel(lifetime, mainViewModel, stopwatch);
		}
		catch (Exception ex)
		{
			_initializationInProgress = false;
			global::Android.Util.Log.Error(LogTag, $"Mobile initialization failed: {ex}");
			ShowStartupError($"Startup failed: {ex.Message}");
		}
	}

	private static void InitializeMobileViewModel(
		ISingleViewApplicationLifetime lifetime,
		MainViewModel mainViewModel,
		Stopwatch stopwatch)
	{
		try
		{
			global::Android.Util.Log.Info(LogTag, "Creating mobile application view model");
			MobileViewModel ??= new MobileMainViewModel(
				mainViewModel,
				ServiceLocator.Current.RequireService<KyoshinEewViewerConfiguration>(),
				ServiceLocator.Current.RequireService<ISubWindowsService>());
			global::Android.Util.Log.Info(LogTag,
				$"Mobile view model ready in {stopwatch.ElapsedMilliseconds} ms");

			// The Android single-view host can keep the old visual root when the view is
			// swapped from inside the startup callback. Attach the shell on one queued
			// dispatcher turn so the live AvaloniaView observes the new root.
			UpdateStartupStatus(LocalizedExtension.Get("MobileStartupPreparingShell"));
			Dispatcher.UIThread.Post(() =>
			{
				try
				{
					var mainView = new MobileMainView { DataContext = MobileViewModel };
					// Avalonia Android's ISingleViewApplicationLifetime.MainView only updates
					// the factory used by the next Activity. Swap the live AvaloniaView content
					// directly so the already-running activity shows the application shell.
					lifetime.MainView = MainView = mainView;
					MainActivity.Current?.SetAvaloniaContent(mainView);
					IsMobileShellReady = true;
					global::Android.Util.Log.Info(LogTag,
						$"Application shell attached in {stopwatch.ElapsedMilliseconds} ms");
					MainActivity.Current?.ApplyPendingNotificationTarget();

					// The foreground service can start now. The application service itself
					// remains alive after the activity was process-created again.
					MainActivity.Current?.EnsureMonitoringServiceStarted();
					_startupError = null;
					_startupStatus = null;
				}
				catch (Exception ex)
				{
					global::Android.Util.Log.Error(LogTag, $"Mobile shell attachment failed: {ex}");
					ShowStartupError($"Startup failed: {ex.Message}");
				}
				finally
				{
					_initializationInProgress = false;
				}
			}, DispatcherPriority.Background);
		}
		catch (Exception)
		{
			_initializationInProgress = false;
			throw;
		}
	}

	private static void ApplyStartupState(MobileStartupView startupView)
	{
		if (_startupError is { } error)
		{
			startupView.ShowRestart(error);
			return;
		}

		if (_startupStatus is { } status)
			startupView.UpdateStatus(status);
	}

	private static void UpdateStartupStatus(string status)
	{
		_startupStatus = status;
		if (_startupError != null)
			return;
		RunOnUiThread(() => (MainView as MobileStartupView)?.UpdateStatus(status));
	}

	private static void ShowStartupError(string message)
	{
		_startupError = message;
		RunOnUiThread(() => (MainView as MobileStartupView)?.ShowRestart(message));
	}

	private static void RunOnUiThread(Action action)
	{
		if (Dispatcher.UIThread.CheckAccess())
			action();
		else
			Dispatcher.UIThread.Post(action);
	}

	/// <summary>
	/// override RegisterServices register custom service
	/// </summary>
	public override void RegisterServices()
	{
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] RegisterServices entered");
		var services = new ServiceCollection();
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Reading configuration");
		var config = services.SetupConfigurationAndLogging(config =>
		{
			// APK distribution is not compatible with the desktop self-updater or tray integration.
			config.Update.Enable = false;
			// Sentry's Android SDK initialization is expensive during process startup and
			// has no desktop crash-reporting endpoint configured for this sideloaded build.
			config.Update.SendCrashReport = false;
			config.Notification.RegisterDesktopEntry = false;
			config.Notification.TrayIconEnable = false;
			config.Logging.UseCurrentDirectory = false;
		});
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Configuration and logging ready");
		LocalizationCulture.SetLanguage(config.Language);
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Registering shared services");
		services.AddKyoshinEewViewer();
		services.AddSingleton<IAudioBackend, AndroidAudioBackend>();
		services.AddSingleton<NotificationProvider, AndroidNotificationProvider>();
		services.AddSingleton<ISubWindowsService, MobileSubWindowsService>();
		MobileActivationBridge.RequestOverride = series =>
		{
			if (MobileViewModel is { } viewModel)
			{
				if (series != null)
					viewModel.RevealSeries(series);
				else
					viewModel.RevealMainWindow();
			}
			else
				AndroidNotificationProvider.SendActivationNotification(
					global::Android.App.Application.Context,
					series?.Meta.Key,
					series?.Meta.LocalizedName ?? "KEVi");
		};
		services.AddSingleton<MainViewModel>(sp => new MainViewModel(
			sp.GetRequiredService<SeriesController>(),
			sp.GetRequiredService<KyoshinEewViewerConfiguration>(),
			sp.GetRequiredService<UpdateCheckService>(),
			sp.GetRequiredService<NotificationService>(),
			sp.GetRequiredService<TelegramProvideService>(),
			sp.GetRequiredService<WorkflowService>(),
			sp.GetRequiredService<VoicevoxService>(),
			sp.GetRequiredService<ISubWindowsService>(),
			deferHeavyInitialization: true));
		services.AddSingleton<MobileSettingsViewModel>();
		services.AddSingleton<MobileFeedbackViewModel>();
		services.AddSingleton<MobileVersionViewModel>();
		services.AddSingleton<MobileThemeEditorViewModel>();

		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Building DI container");
		ServiceLocator.SetProvider(services.BuildServiceProvider());
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] DI container ready");
		AndroidUrlOpener.Register();
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] Calling Avalonia base.RegisterServices");
		base.RegisterServices();
		global::Android.Util.Log.Info(
			LogTag,
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] RegisterServices completed");
	}

	public void OpenSettingsClicked(object sender, EventArgs args)
		=> (ServiceLocator.Current.GetService(typeof(ISubWindowsService)) as ISubWindowsService)?.ShowSettingWindow();

	public bool RestartApplication()
		=> MainActivity.Current?.RestartApplication() == true;

}
