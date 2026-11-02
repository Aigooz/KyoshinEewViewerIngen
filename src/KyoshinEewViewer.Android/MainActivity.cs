using Android.App;
using Android.Content.PM;
using Android.Content;
using Avalonia.Android;

namespace KyoshinEewViewer.Android;

[Activity(
    Label = "KyoshinEewViewer.Android",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
	ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
	public static MainActivity? Current { get; private set; }

	protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
	{
		Current = this;
		base.OnCreate(savedInstanceState);
	}

	protected override void OnDestroy()
	{
		if (Current == this)
			Current = null;
		base.OnDestroy();
	}

	public bool RestartApplication()
	{
		var launchIntent = PackageManager?.GetLaunchIntentForPackage(PackageName);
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

		FinishAffinity();
		Java.Lang.JavaSystem.Exit(0);
		return true;
	}
}
