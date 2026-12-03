using Android.App;
using Android.Content.PM;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using Avalonia.Android;
using Avalonia.Threading;
using KyoshinEewViewer.Android.Services;
using KyoshinEewViewer.Android.ViewModels;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models.Events;
using KyoshinEewViewer.Core.Models;
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android;

[Activity(
    Label = "KEVi",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
	private const int NotificationPermissionRequestCode = 1001;
	private const string RestartOnBootEnabledKey = "restart-on-boot-enabled";
	public const string NotificationSeriesKeyExtra = "series-key";
	public const string NotificationOpenVersionExtra = "open-version";
	private const string PendingSeriesKeyState = "pending-series-key";
	private const string PendingOpenVersionState = "pending-open-version";
	private bool _monitoringServiceStarted;
	private bool _isInForeground;
	private bool _monitoringServiceStartFailed;
	private DispatcherTimer? _monitoringStatusTimer;
	private string? _pendingSeriesKey;
	private bool _pendingOpenVersion;
	private TaskCompletionSource<bool>? _notificationPermissionRequest;
	public static MainActivity? Current { get; private set; }
	public static bool IsInForeground => Current?._isInForeground == true;
	public static string AppVersionText
	{
		get {
			try
			{
				var context = global::Android.App.Application.Context;
				var packageInfo = context.PackageManager?.GetPackageInfo(
					context.PackageName ?? string.Empty,
					(PackageInfoFlags)0);
				return packageInfo?.VersionName ?? "1.2.6";
			}
			catch
			{
				return "1.2.6";
			}
		}
	}
	public static string AndroidVersionText
		=> $"Android {Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt})";
	public static string RequiredApkRuntime
		=> RuntimeInformation.ProcessArchitecture switch
		{
			Architecture.Arm64 => "arm64",
			Architecture.X64 => "x64",
			Architecture.X86 => "x86",
			Architecture.Arm => "arm",
			_ => throw new PlatformNotSupportedException(
				$"Unsupported Android APK architecture: {RuntimeInformation.ProcessArchitecture}"),
		};
	public static string AndroidDeviceText
	{
		get {
			var manufacturer = Build.Manufacturer?.Trim() ?? string.Empty;
			var model = Build.Model?.Trim() ?? string.Empty;
			if (string.IsNullOrEmpty(manufacturer))
				return model;
			if (string.IsNullOrEmpty(model) ||
				model.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase))
				return model;
			return $"{manufacturer} {model}";
		}
	}

	public void SetAvaloniaContent(object content)
		=> Content = content;

	public void BringToFront()
	{
		if (PackageName is not { } packageName)
			return;
		var launchIntent = PackageManager?.GetLaunchIntentForPackage(packageName);
		if (launchIntent == null)
			return;
		launchIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
		try
		{
			StartActivity(launchIntent);
		}
		catch (ActivityNotFoundException)
		{
			// The application task may have been removed while the monitoring service lives on.
		}
	}

	public static async Task<bool> RequestNotificationPermissionAsync()
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu)
			return true;
		if (Current is not { } activity)
			return false;
		if (activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) == Permission.Granted)
			return true;

		// The setup wizard can receive the finish click more than once while the system
		// permission dialog is opening. Reuse the pending request so every waiter settles.
		if (activity._notificationPermissionRequest is not { } completion)
		{
			completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			activity._notificationPermissionRequest = completion;
			ActivityCompat.RequestPermissions(
				activity,
				[global::Android.Manifest.Permission.PostNotifications],
				NotificationPermissionRequestCode);
		}
		return await completion.Task;
	}

	public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
	{
		base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
		if (requestCode != NotificationPermissionRequestCode ||
			_notificationPermissionRequest is not { } completion)
			return;
		_notificationPermissionRequest = null;
		completion.TrySetResult(
			grantResults.Length > 0 &&
			grantResults.All(x => x == Permission.Granted));
	}

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] MainActivity.OnCreate entered");
		Current = this;
		base.OnCreate(savedInstanceState);
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] MainActivity base.OnCreate completed");
		BackRequested += OnBackRequested;
		AndroidNotificationProvider.ScheduleChannelSetup(this);
		_pendingSeriesKey = savedInstanceState?.GetString(PendingSeriesKeyState);
		_pendingOpenVersion = savedInstanceState?.GetBoolean(PendingOpenVersionState) == true;
		HandleAppIntent(Intent, false);
		// Start the foreground service while the activity is definitely in the
		// foreground. The service can protect the process while the shared engine
		// is still warming up.
		EnsureMonitoringServiceStarted();
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{AndroidApp.StartupElapsedMilliseconds} ms] MainActivity.OnCreate completed");
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
		if (intent != null)
			Intent = intent;
		HandleAppIntent(intent, true);
	}

	protected override void OnResume()
	{
		base.OnResume();
		_isInForeground = true;
		RefreshNotificationState();
		EnsureMonitoringStatusPolling();
		if (App.IsMobileShellReady)
		{
			EnsureMonitoringServiceStarted();
			Dispatcher.UIThread.Post(
				() => App.MobileViewModel?.Version.StartAutomaticUpdateCheck(),
				DispatcherPriority.Background);
			Dispatcher.UIThread.Post(
				() => App.MobileViewModel?.Version.OnAppResumed(),
				DispatcherPriority.Background);
		}
	}

	public override void OnWindowFocusChanged(bool hasFocus)
	{
		base.OnWindowFocusChanged(hasFocus);
		if (hasFocus && App.IsMobileShellReady)
		{
			RefreshNotificationState();
			EnsureMonitoringServiceStarted();
		}
		else if (hasFocus)
			App.RequestMobileInitialization();
	}

	private void RefreshNotificationState()
		=> App.MobileViewModel?.RefreshMonitoringStatus();

	public void RequestForeground(string? seriesKey, string title)
	{
		if (_isInForeground)
		{
			BringToFront();
			return;
		}

		// Android 10+ blocks arbitrary background Activity launches. A notification
		// preserves the workflow intent without fighting the OS restriction.
		AndroidNotificationProvider.SendActivationNotification(
			global::Android.App.Application.Context,
			seriesKey,
			title);
	}

	protected override void OnDestroy()
	{
		_monitoringStatusTimer?.Stop();
		_monitoringStatusTimer = null;
		CompletePendingNotificationPermissionRequest(false);
		SaveState();
		if (Current == this)
			Current = null;
		base.OnDestroy();
	}

	protected override void OnPause()
	{
		_isInForeground = false;
		SaveState();
		base.OnPause();
	}

	protected override void OnSaveInstanceState(Bundle outState)
	{
		if (!string.IsNullOrWhiteSpace(_pendingSeriesKey))
			outState.PutString(PendingSeriesKeyState, _pendingSeriesKey);
		outState.PutBoolean(PendingOpenVersionState, _pendingOpenVersion);
		base.OnSaveInstanceState(outState);
	}

	private void OnBackRequested(object? sender, Avalonia.Android.AndroidBackRequestedEventArgs e)
	{
		var viewModel = App.MobileViewModel;
		if (viewModel?.HandleBackNavigation() == true)
			e.Handled = true;
	}

	public void EnsureMonitoringServiceStarted()
	{
		if (!MonitoringForegroundService.BackgroundMonitoringEnabled)
		{
			_monitoringServiceStarted = false;
			_monitoringServiceStartFailed = false;
			return;
		}
		if (MonitoringForegroundService.IsServiceRunning)
		{
			_monitoringServiceStarted = true;
			_monitoringServiceStartFailed = false;
			return;
		}
		if (MonitoringForegroundService.IsStarting)
			return;
		_monitoringServiceStarted = true;
		StartMonitoringService();
	}

	public bool RestartMonitoringService()
	{
		MonitoringForegroundService.SetBackgroundMonitoringEnabled(true);
		_monitoringServiceStartFailed = false;
		try
		{
			StopService(new Intent(this, typeof(MonitoringForegroundService)));
		}
		catch (Java.Lang.Exception)
		{
			// The service may already have been stopped by the OS.
		}
		MonitoringForegroundService.ResetForRestart();
		_monitoringServiceStarted = false;
		EnsureMonitoringServiceStarted();
		return _monitoringServiceStarted;
	}

	public static bool BackgroundMonitoringStartFailed
		=> Current?._monitoringServiceStartFailed == true;

	public bool StartMonitoring()
		=> RestartMonitoringService();

	public bool StopMonitoringService()
	{
		MonitoringForegroundService.SetBackgroundMonitoringEnabled(false);
		_monitoringServiceStarted = false;
		_monitoringServiceStartFailed = false;
		try
		{
			return StopService(new Intent(this, typeof(MonitoringForegroundService)));
		}
		catch (Java.Lang.Exception)
		{
			// The system may already have stopped the service.
			return false;
		}
	}

	public void ApplyPendingNotificationTarget()
	{
		if (App.MobileViewModel == null)
			return;
		if (!string.IsNullOrWhiteSpace(_pendingSeriesKey))
		{
			var seriesKey = _pendingSeriesKey;
			_pendingSeriesKey = null;
			App.MobileViewModel.SelectSeriesByKey(seriesKey);
		}
		if (_pendingOpenVersion)
		{
			_pendingOpenVersion = false;
			App.MobileViewModel.OpenVersion();
		}
	}

	public void EnsureMonitoringStatusPolling()
	{
		if (_monitoringStatusTimer != null)
			return;
		_monitoringStatusTimer = new Avalonia.Threading.DispatcherTimer(
			TimeSpan.FromSeconds(3),
			Avalonia.Threading.DispatcherPriority.Background,
			(_, _) => App.MobileViewModel?.RefreshMonitoringStatus());
		_monitoringStatusTimer.Start();
	}

	private void HandleAppIntent(Intent? intent, bool fromNewIntent)
	{
		var seriesKey = intent?.GetStringExtra(NotificationSeriesKeyExtra);
		if (!string.IsNullOrWhiteSpace(seriesKey))
		{
			_pendingSeriesKey = seriesKey;
			if (fromNewIntent || App.IsMobileShellReady)
				App.MobileViewModel?.SelectSeriesByKey(seriesKey);
			if ((fromNewIntent || App.IsMobileShellReady) && App.MobileViewModel != null)
				_pendingSeriesKey = null;
		}

		if (intent?.GetBooleanExtra(NotificationOpenVersionExtra, false) == true)
		{
			_pendingOpenVersion = true;
			if (fromNewIntent || App.IsMobileShellReady)
				App.MobileViewModel?.OpenVersion();
			if ((fromNewIntent || App.IsMobileShellReady) && App.MobileViewModel != null)
				_pendingOpenVersion = false;
		}
	}

	private void StartMonitoringService()
	{
		try
		{
			var intent = new Intent(this, typeof(MonitoringForegroundService));
			MonitoringForegroundService.MarkStarting();
			if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
				StartForegroundService(intent);
			else
				StartService(intent);
		}
		catch (ForegroundServiceStartNotAllowedException)
		{
			// The OS can reject background starts; a foreground resume will retry.
			_monitoringServiceStarted = false;
			_monitoringServiceStartFailed = true;
			MonitoringForegroundService.ResetStarting();
			RefreshNotificationState();
		}
		catch (Java.Lang.SecurityException)
		{
			// Missing service permissions are handled by system policy.
			_monitoringServiceStarted = false;
			_monitoringServiceStartFailed = true;
			MonitoringForegroundService.ResetStarting();
			RefreshNotificationState();
		}
	}

	private void CompletePendingNotificationPermissionRequest(bool granted)
	{
		var completion = _notificationPermissionRequest;
		_notificationPermissionRequest = null;
		completion?.TrySetResult(granted);
	}

	private void SaveState()
	{
		try
		{
			var config = ServiceLocator.Current.GetService(typeof(KyoshinEewViewerConfiguration)) as KyoshinEewViewerConfiguration;
			if (config == null)
				return;
			var viewModel = App.MobileViewModel;
			if (viewModel?.SelectedSeries?.Series.Meta.Key is { } selectedSeries)
				config.SelectedTabName = selectedSeries;
			ConfigurationLoader.Save(config);
		}
		catch
		{
			// Configuration persistence must not prevent the activity from pausing.
		}
	}

	public static void OpenNotificationSettings()
	{
		if (Current is not { } activity || activity.PackageName is not { } packageName)
			return;

		if (Build.VERSION.SdkInt < BuildVersionCodes.O)
		{
			using var legacyFallbackIntent = new Intent(
				global::Android.Provider.Settings.ActionApplicationDetailsSettings,
				global::Android.Net.Uri.Parse($"package:{packageName}"));
			activity.StartActivity(legacyFallbackIntent);
			return;
		}

		try
		{
			using var intent = new Intent(global::Android.Provider.Settings.ActionAppNotificationSettings);
			intent.PutExtra(global::Android.Provider.Settings.ExtraAppPackage, packageName);
			activity.StartActivity(intent);
		}
		catch (global::Android.Content.ActivityNotFoundException)
		{
			using var fallbackIntent = new Intent(
				global::Android.Provider.Settings.ActionApplicationDetailsSettings,
				global::Android.Net.Uri.Parse($"package:{packageName}"));
			activity.StartActivity(fallbackIntent);
		}
	}

	public static void CopyTextToClipboard(string label, string text)
	{
		if (Current is not { } activity || activity.GetSystemService(ClipboardService) is not ClipboardManager clipboard)
			return;
		clipboard.PrimaryClip = ClipData.NewPlainText(label, text);
	}

	public static void ShareFile(
		string filePath,
		string mimeType,
		string subject,
		string text)
	{
		if (Current is not { } activity || activity.CacheDir?.AbsolutePath is not { } cachePath)
			throw new InvalidOperationException("The Android activity is not available.");
		if (!File.Exists(filePath))
			throw new FileNotFoundException("The file to share does not exist.", filePath);

		var shareDirectory = Path.Combine(cachePath, "share");
		Directory.CreateDirectory(shareDirectory);
		var sharedPath = Path.Combine(shareDirectory, Path.GetFileName(filePath));
		if (!string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(sharedPath), StringComparison.OrdinalIgnoreCase))
			File.Copy(filePath, sharedPath, overwrite: true);

		var authority = $"{activity.PackageName}.fileprovider";
		var uri = FileProvider.GetUriForFile(activity, authority, new Java.IO.File(sharedPath));
		using var sendIntent = new Intent(Intent.ActionSend);
		sendIntent.SetType(mimeType);
		sendIntent.PutExtra(Intent.ExtraStream, uri);
		sendIntent.PutExtra(Intent.ExtraSubject, subject);
		sendIntent.PutExtra(Intent.ExtraText, text);
		sendIntent.AddFlags(ActivityFlags.GrantReadUriPermission);
		using var chooser = Intent.CreateChooser(
			sendIntent,
			KyoshinEewViewer.Localization.LocalizedExtension.Get("MobileFeedbackShareTitle"));
		activity.StartActivity(chooser);
	}

	public static string GetApkUpdateDirectory()
	{
		if (Current?.FilesDir?.AbsolutePath is not { } filesPath)
			throw new InvalidOperationException("The Android activity is not available.");
		var updateDirectory = Path.Combine(filesPath, "updates");
		Directory.CreateDirectory(updateDirectory);
		return updateDirectory;
	}

	public static ApkInstallResult InstallApk(string filePath, string mimeType)
	{
		if (Current is not { } activity || activity.PackageName is not { } packageName)
			return ApkInstallResult.ActivityUnavailable;
		if (!File.Exists(filePath))
			return ApkInstallResult.FileMissing;

		try
		{
			if (Build.VERSION.SdkInt >= BuildVersionCodes.O &&
				activity.PackageManager?.CanRequestPackageInstalls() == false)
			{
				OpenUnknownSourcesSettings(activity, packageName);
				return ApkInstallResult.PermissionRequired;
			}

			var authority = $"{packageName}.fileprovider";
			var uri = FileProvider.GetUriForFile(activity, authority, new Java.IO.File(filePath));
			using var intent = new Intent(Intent.ActionView);
			intent.SetDataAndType(uri, mimeType);
			intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
			activity.StartActivity(intent);
			return ApkInstallResult.Started;
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Error("KEViUpdate", $"Could not launch the APK installer: {ex}");
			return ApkInstallResult.Failed;
		}
	}

	private static void OpenUnknownSourcesSettings(Activity activity, string packageName)
	{
		try
		{
			using var intent = new Intent(
				global::Android.Provider.Settings.ActionManageUnknownAppSources,
				global::Android.Net.Uri.Parse($"package:{packageName}"));
			intent.AddFlags(ActivityFlags.NewTask);
			activity.StartActivity(intent);
		}
		catch (ActivityNotFoundException)
		{
			using var fallback = new Intent(
				global::Android.Provider.Settings.ActionApplicationDetailsSettings,
				global::Android.Net.Uri.Parse($"package:{packageName}"));
			fallback.AddFlags(ActivityFlags.NewTask);
			activity.StartActivity(fallback);
		}
	}

	public static void OpenBatteryOptimizationSettings()
	{
		if (Current is not { } activity)
			return;
		var intent = new Intent(global::Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings);
		intent.AddFlags(ActivityFlags.NewTask);
		try
		{
			activity.StartActivity(intent);
		}
		catch (ActivityNotFoundException)
		{
			using var fallback = new Intent(
				global::Android.Provider.Settings.ActionApplicationDetailsSettings,
				global::Android.Net.Uri.Parse($"package:{activity.PackageName}"));
			activity.StartActivity(fallback);
		}
	}

	public static void OpenDndAccessSettings()
	{
		if (Current is not { } activity)
			return;
		var intent = new Intent(global::Android.Provider.Settings.ActionNotificationPolicyAccessSettings);
		intent.AddFlags(ActivityFlags.NewTask);
		try
		{
			activity.StartActivity(intent);
		}
		catch (ActivityNotFoundException)
		{
			using var fallback = new Intent(
				global::Android.Provider.Settings.ActionApplicationDetailsSettings,
				global::Android.Net.Uri.Parse($"package:{activity.PackageName}"));
			activity.StartActivity(fallback);
		}
	}

	public static bool RestartOnBootEnabled
		=> global::Android.App.Application.Context.GetSharedPreferences("kevi", FileCreationMode.Private)?
			.GetBoolean(RestartOnBootEnabledKey, true) ?? true;

	public static void SetRestartOnBoot(bool enabled)
	{
		if (global::Android.App.Application.Context.GetSharedPreferences("kevi", FileCreationMode.Private) is { } preferences)
			preferences.Edit()?.PutBoolean(RestartOnBootEnabledKey, enabled)?.Apply();
	}

	public bool RestartApplication()
	{
		if (PackageName is not { } packageName)
			return false;
		var launchIntent = PackageManager?.GetLaunchIntentForPackage(packageName);
		if (launchIntent == null)
			return false;

		launchIntent.AddFlags(ActivityFlags.ClearTask | ActivityFlags.NewTask);
		var restartPendingIntent = PendingIntent.GetActivity(
			this,
			0,
			launchIntent,
			PendingIntentFlags.CancelCurrent | PendingIntentFlags.Immutable);
		var alarmManager = (AlarmManager?)GetSystemService(AlarmService);
		if (alarmManager == null || restartPendingIntent == null)
			return false;

		try
		{
			alarmManager.Set(
				AlarmType.RtcWakeup,
				Java.Lang.JavaSystem.CurrentTimeMillis() + 500,
				restartPendingIntent);
		}
		catch (Java.Lang.SecurityException)
		{
			restartPendingIntent.Cancel();
			return false;
		}

		StrongReferenceMessenger.Default.Send(new ApplicationClosing());
		MonitoringForegroundService.SetEngineRunning(false);
		FinishAffinity();
		Java.Lang.JavaSystem.Exit(0);
		return true;
	}
}

public enum ApkInstallResult
{
	Started,
	PermissionRequired,
	FileMissing,
	ActivityUnavailable,
	Failed,
}
