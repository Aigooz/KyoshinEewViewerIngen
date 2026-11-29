using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using KyoshinEewViewer.Localization;
using System;
using System.Threading;

namespace KyoshinEewViewer.Android.Services;

[Service(
	Exported = false,
	ForegroundServiceType = ForegroundService.TypeDataSync | ForegroundService.TypeSpecialUse)]
[Property(
	PackageManager.PropertySpecialUseFgsSubtype,
	Value = "Continuous disaster monitoring for earthquakes, tsunami, radar and emergency warnings")]
public sealed class MonitoringForegroundService : Service
{
	private const int NotificationId = 1000;
	private const string BackgroundMonitoringEnabledKey = "background-monitoring-enabled";
	private PowerManager.WakeLock? _wakeLock;
	private Timer? _updateCheckTimer;
	private static bool _isRunning;
	private static bool _isStarting;
	private static bool _isEngineRunning;
	private static MonitoringForegroundService? _current;

	public static event EventHandler? RunningStateChanged;
	public static bool IsRunning => _isRunning && _isEngineRunning;
	public static bool IsServiceRunning => _isRunning;
	public static bool IsEngineRunning => _isEngineRunning;
	public static bool IsStarting => _isStarting;
	public static bool BackgroundMonitoringEnabled
		=> Application.Context.GetSharedPreferences("kevi", FileCreationMode.Private)?
			.GetBoolean(BackgroundMonitoringEnabledKey, true) ?? true;

	public static void SetBackgroundMonitoringEnabled(bool enabled)
	{
		Application.Context.GetSharedPreferences("kevi", FileCreationMode.Private)?
			.Edit()?.PutBoolean(BackgroundMonitoringEnabledKey, enabled)?.Apply();
		RunningStateChanged?.Invoke(null, EventArgs.Empty);
	}

	public override void OnCreate()
	{
		base.OnCreate();
		_current = this;
		AndroidNotificationProvider.EnsureChannels(this);
	}

	public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
	{
		var notification = BuildNotification();
		if (notification == null)
		{
			SetStarting(false);
			return StartCommandResult.NotSticky;
		}
		ServiceCompat.StartForeground(
			this,
			NotificationId,
			notification,
			GetForegroundServiceTypeValue());
		AcquireWakeLock();
		SetStarting(false);
		SetRunning(true);
		StartUpdateCheckTimer();
		return StartCommandResult.Sticky;
	}

	public override IBinder? OnBind(Intent? intent) => null;

	public override void OnTaskRemoved(Intent? rootIntent)
	{
		// Keep the monitoring process available after the activity is swiped away.
		base.OnTaskRemoved(rootIntent);
	}

	public override void OnDestroy()
	{
		if (ReferenceEquals(_current, this))
			_current = null;
		SetStarting(false);
		SetRunning(false);
		ReleaseWakeLock();
		_updateCheckTimer?.Dispose();
		_updateCheckTimer = null;
		if (Build.VERSION.SdkInt >= BuildVersionCodes.N)
			StopForeground(StopForegroundFlags.Remove);
		else
			StopForeground(true);
		base.OnDestroy();
	}

	public static void SetRunning(bool running)
	{
		if (_isRunning == running)
			return;
		_isRunning = running;
		RunningStateChanged?.Invoke(null, EventArgs.Empty);
	}

	public static void SetEngineRunning(bool running)
	{
		if (_isEngineRunning == running)
			return;
		_isEngineRunning = running;
		RefreshNotification();
		RunningStateChanged?.Invoke(null, EventArgs.Empty);
	}

	public static void MarkStarting()
	{
		if (_isStarting)
			return;
		_isStarting = true;
		RunningStateChanged?.Invoke(null, EventArgs.Empty);
	}

	public static void ResetStarting() => SetStarting(false);

	public static void ResetForRestart()
	{
		SetStarting(false);
		SetRunning(false);
	}

	public static void RefreshNotification()
		=> _current?.UpdateNotification();

	private static void SetStarting(bool starting)
	{
		if (_isStarting == starting)
			return;
		_isStarting = starting;
		RunningStateChanged?.Invoke(null, EventArgs.Empty);
	}

	public static bool NotificationDeliveryUnavailable
		=> !NotificationManagerCompat.From(Application.Context).AreNotificationsEnabled() ||
			!AndroidNotificationProvider.AreAlertChannelsEnabled(Application.Context);

	public static void Restart(Context context)
	{
		var intent = new Intent(context, typeof(MonitoringForegroundService));
		if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
			context.StartForegroundService(intent);
		else
			context.StartService(intent);
	}

	private static int GetForegroundServiceTypeValue()
	{
		// Special-use is only available from Android 14. Keeping data-sync alongside it
		// avoids the platform treating the runtime type as unsupported on newer releases.
		if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
			return (int)(ForegroundService.TypeDataSync | ForegroundService.TypeSpecialUse);
		return (int)ForegroundService.TypeDataSync;
	}

	private global::Android.App.Notification? BuildNotification()
	{
		var builder = new NotificationCompat.Builder(this, AndroidNotificationProvider.MonitoringChannelId);
		builder.SetSmallIcon(_Microsoft.Android.Resource.Designer.ResourceConstant.Drawable.ic_stat_kevi);
		builder.SetContentTitle(LocalizedExtension.Get(
			IsEngineRunning ? "MobileMonitoringRunning" : "MobileMonitoringNeedsApp"));
		builder.SetContentText(LocalizedExtension.Get(
			IsEngineRunning
				? "MobileBackgroundMonitoringDescription"
				: "MobileMonitoringNeedsAppDescription"));
		builder.SetOngoing(true);
		builder.SetOnlyAlertOnce(true);
		builder.SetCategory(NotificationCompat.CategoryService);
		builder.SetPriority(NotificationCompat.PriorityLow);
		if (BuildContentIntent() is { } contentIntent)
			builder.SetContentIntent(contentIntent);
		return builder.Build();
	}

	private void UpdateNotification()
	{
		if (!_isRunning)
			return;
		NotificationManagerCompat.From(this).Notify(NotificationId, BuildNotification());
	}

	private PendingIntent? BuildContentIntent()
	{
		if (PackageName is not { } packageName)
			return null;
		var launchIntent = PackageManager?.GetLaunchIntentForPackage(packageName);
		if (launchIntent == null)
			return null;
		launchIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
		return PendingIntent.GetActivity(
			this,
			0,
			launchIntent,
			PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
	}

	private void AcquireWakeLock()
	{
		if (_wakeLock?.IsHeld == true)
			return;

		var powerManager = (PowerManager?)GetSystemService(PowerService);
		if (powerManager == null)
			return;
		var wakeLock = powerManager.NewWakeLock(WakeLockFlags.Partial, "KEVi:Monitoring");
		if (wakeLock == null)
			return;
		wakeLock.SetReferenceCounted(false);
		wakeLock.Acquire();
		_wakeLock = wakeLock;
	}

	private void StartUpdateCheckTimer()
	{
		_updateCheckTimer ??= new Timer(
			_ => KyoshinEewViewer.Android.App.MobileViewModel?.Version.StartAutomaticUpdateCheck(),
			null,
			TimeSpan.FromSeconds(30),
			TimeSpan.FromHours(1));
	}

	private void ReleaseWakeLock()
	{
		var wakeLock = _wakeLock;
		try
		{
			if (wakeLock?.IsHeld == true)
				wakeLock.Release();
		}
		catch (Java.Lang.Exception)
		{
			// The system may already have released the lock while stopping the process.
		}
		finally
		{
			wakeLock?.Dispose();
			_wakeLock = null;
		}
	}
}
