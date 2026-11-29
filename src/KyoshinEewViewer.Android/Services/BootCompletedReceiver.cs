using Android.App;
using Android.Content;
using KyoshinEewViewer.Localization;
using System;

namespace KyoshinEewViewer.Android.Services;

[BroadcastReceiver(
	Enabled = true,
	Exported = true,
	DirectBootAware = false)]
[IntentFilter([
	Intent.ActionBootCompleted,
	Intent.ActionMyPackageReplaced
])]
public sealed class BootCompletedReceiver : BroadcastReceiver
{
	public override void OnReceive(Context? context, Intent? intent)
	{
		if (context == null ||
			intent?.Action is not (Intent.ActionBootCompleted or Intent.ActionMyPackageReplaced))
			return;
		var preferences = context.GetSharedPreferences("kevi", FileCreationMode.Private);
		if (preferences?.GetBoolean("restart-on-boot-enabled", true) != true ||
			preferences?.GetBoolean("background-monitoring-enabled", true) != true)
			return;

		try
		{
			MonitoringForegroundService.Restart(context);
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Warn(
				"KEViMonitoring",
				$"Monitoring service could not be started after boot: {ex.Message}");
			AndroidNotificationProvider.SendRecoveryNotification(
				context,
				LocalizedExtension.Get("MobileBootRecoveryNotificationTitle"),
				LocalizedExtension.Get("MobileBootRecoveryNotificationMessage"));
		}
	}
}
