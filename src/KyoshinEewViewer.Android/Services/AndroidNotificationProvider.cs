using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Notification;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;

namespace KyoshinEewViewer.Android.Services;

public sealed class AndroidNotificationProvider(ILogger<AndroidNotificationProvider> logger) : NotificationProvider
{
	public const string NormalChannelId = "kevi-alerts";
	public const string CriticalChannelId = "kevi-critical-alerts";
	public const string MonitoringChannelId = "kevi-monitoring";
	public const string UpdateChannelId = "kevi-updates";
	private static int _nextNotificationId = 2000;
	private static int _channelSetupStarted;
	private static int _channelsReady;

	public static void ScheduleChannelSetup(Context context)
	{
		if (Interlocked.Exchange(ref _channelSetupStarted, 1) != 0)
			return;

		var applicationContext = context.ApplicationContext ?? context;
		ThreadPool.QueueUserWorkItem(_ =>
		{
			try
			{
				EnsureChannels(applicationContext);
				Volatile.Write(ref _channelsReady, 1);
			}
			catch (Exception)
			{
				Volatile.Write(ref _channelSetupStarted, 0);
			}
		});
	}

	public static void EnsureChannels(Context context)
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.O)
			return;

		var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
		if (manager == null)
			return;

		var normal = new NotificationChannel(
			NormalChannelId,
			LocalizedExtension.Get("MobileNotificationNormalChannelName"),
			NotificationImportance.High)
		{
			Description = LocalizedExtension.Get("MobileNotificationNormalChannelDescription"),
		};
		normal.EnableVibration(true);

		var critical = new NotificationChannel(
			CriticalChannelId,
			LocalizedExtension.Get("MobileNotificationCriticalChannelName"),
			NotificationImportance.Max)
		{
			Description = LocalizedExtension.Get("MobileNotificationCriticalChannelDescription"),
		};
		critical.EnableVibration(true);
		if (Build.VERSION.SdkInt >= BuildVersionCodes.M &&
			manager.IsNotificationPolicyAccessGranted)
			critical.SetBypassDnd(true);
		critical.LockscreenVisibility = NotificationVisibility.Public;

		var monitoring = new NotificationChannel(
			MonitoringChannelId,
			LocalizedExtension.Get("MobileNotificationMonitoringChannelName"),
			NotificationImportance.Low)
		{
			Description = LocalizedExtension.Get("MobileNotificationMonitoringChannelDescription"),
		};

		var updates = new NotificationChannel(
			UpdateChannelId,
			LocalizedExtension.Get("MobileVersionUpdateChannelName"),
			NotificationImportance.Default)
		{
			Description = LocalizedExtension.Get("MobileVersionUpdateChannelDescription"),
		};

		manager.CreateNotificationChannel(normal);
		manager.CreateNotificationChannel(critical);
		manager.CreateNotificationChannel(monitoring);
		manager.CreateNotificationChannel(updates);
		Volatile.Write(ref _channelsReady, 1);
	}

	public static bool IsChannelEnabled(Context context, string channelId)
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.O)
			return true;

		if (Volatile.Read(ref _channelsReady) == 0)
			EnsureChannels(context);
		var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
		var channel = manager?.GetNotificationChannel(channelId);
		return channel != null && channel.Importance != NotificationImportance.None;
	}

	public static bool AreAlertChannelsEnabled(Context context)
		=> IsChannelEnabled(context, NormalChannelId) &&
			IsChannelEnabled(context, CriticalChannelId);

	public override void SendNotice(NotificationRequest request)
	{
		try
		{
			var context = Application.Context;
			EnsureChannels(context);
			var manager = NotificationManagerCompat.From(context);
			if (manager == null || !manager.AreNotificationsEnabled())
			{
				logger.LogInformation("Android notification permission or app notification switch is disabled");
				return;
			}
			var channelId = request.Urgency == NotificationUrgency.Critical
				? CriticalChannelId
				: NormalChannelId;
			if (!IsChannelEnabled(context, channelId))
			{
				var fallbackChannelId = channelId == CriticalChannelId ? NormalChannelId : CriticalChannelId;
				if (!IsChannelEnabled(context, fallbackChannelId))
				{
					logger.LogWarning("All KEVi alert notification channels are disabled");
					return;
				}
				logger.LogWarning(
					"Notification channel {ChannelId} is disabled; falling back to {FallbackChannelId}",
					channelId,
					fallbackChannelId);
				channelId = fallbackChannelId;
			}
			var builder = new NotificationCompat.Builder(context, channelId);
			builder.SetSmallIcon(_Microsoft.Android.Resource.Designer.ResourceConstant.Drawable.ic_stat_kevi);
			builder.SetContentTitle(request.Title);
			builder.SetContentText(request.Message);
			builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(request.Message));
			builder.SetAutoCancel(true);
			builder.SetCategory(NotificationCompat.CategoryAlarm);
			builder.SetPriority(request.Urgency == NotificationUrgency.Critical
				? NotificationCompat.PriorityMax
				: NotificationCompat.PriorityHigh);
			builder.SetVisibility(NotificationCompat.VisibilityPublic);
			var notificationId = Interlocked.Increment(ref _nextNotificationId);
			if (BuildContentIntent(context, request.SeriesKey, notificationId) is { } contentIntent)
				builder.SetContentIntent(contentIntent);
			builder.SetSound(null);
			var notification = builder.Build();

			manager.Notify(notificationId, notification);
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Android notification delivery failed");
		}
	}

	public static void SendRecoveryNotification(Context context, string title, string message)
	{
		try
		{
			EnsureChannels(context);
			var manager = NotificationManagerCompat.From(context);
			if (manager == null || !manager.AreNotificationsEnabled() ||
				!AreAlertChannelsEnabled(context))
				return;

			var builder = new NotificationCompat.Builder(context, NormalChannelId);
			builder.SetSmallIcon(_Microsoft.Android.Resource.Designer.ResourceConstant.Drawable.ic_stat_kevi);
			builder.SetContentTitle(title);
			builder.SetContentText(message);
			builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(message));
			builder.SetAutoCancel(true);
			builder.SetCategory(NotificationCompat.CategoryStatus);
			builder.SetPriority(NotificationCompat.PriorityHigh);
			var notificationId = Interlocked.Increment(ref _nextNotificationId);
			if (BuildContentIntent(context, null, notificationId) is { } contentIntent)
				builder.SetContentIntent(contentIntent);
			builder.SetSound(null);
			builder.SetVibrate(null);
			manager.Notify(notificationId, builder.Build());
		}
		catch (Exception)
		{
			// A boot-time notification must never crash the receiving process.
		}
	}

	public static void SendActivationNotification(Context context, string? seriesKey, string title)
	{
		try
		{
			EnsureChannels(context);
			var manager = NotificationManagerCompat.From(context);
			if (manager == null || !manager.AreNotificationsEnabled() ||
				!AreAlertChannelsEnabled(context))
				return;

			var builder = new NotificationCompat.Builder(context, NormalChannelId);
			builder.SetSmallIcon(_Microsoft.Android.Resource.Designer.ResourceConstant.Drawable.ic_stat_kevi);
			builder.SetContentTitle(title);
			builder.SetContentText(LocalizedExtension.Get("MobileActivationNotificationDescription"));
			builder.SetAutoCancel(true);
			builder.SetCategory(NotificationCompat.CategoryStatus);
			builder.SetPriority(NotificationCompat.PriorityHigh);
			var notificationId = Interlocked.Increment(ref _nextNotificationId);
			if (BuildContentIntent(context, seriesKey, notificationId) is { } contentIntent)
				builder.SetContentIntent(contentIntent);
			builder.SetSound(null);
			builder.SetVibrate(null);
			manager.Notify(notificationId, builder.Build());
		}
		catch (Exception)
		{
			// A background activation fallback must never crash the monitoring process.
		}
	}

	public static void SendUpdateAvailableNotification(Context context, string releaseTag)
	{
		try
		{
			EnsureChannels(context);
			var manager = NotificationManagerCompat.From(context);
			if (manager == null || !manager.AreNotificationsEnabled() ||
				!IsChannelEnabled(context, UpdateChannelId))
				return;

			var builder = new NotificationCompat.Builder(context, UpdateChannelId);
			builder.SetSmallIcon(_Microsoft.Android.Resource.Designer.ResourceConstant.Drawable.ic_stat_kevi);
			builder.SetContentTitle(LocalizedExtension.Get("MobileVersionUpdateNotificationTitle"));
			builder.SetContentText(string.Format(
				LocalizedExtension.Get("MobileVersionUpdateNotificationMessage"),
				releaseTag));
			builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(
				string.Format(
					LocalizedExtension.Get("MobileVersionUpdateNotificationMessage"),
					releaseTag)));
			builder.SetAutoCancel(true);
			builder.SetCategory(NotificationCompat.CategoryStatus);
			builder.SetPriority(NotificationCompat.PriorityDefault);
			var notificationId = Interlocked.Increment(ref _nextNotificationId);
			if (BuildContentIntent(context, null, notificationId, openVersion: true) is { } contentIntent)
				builder.SetContentIntent(contentIntent);
			builder.SetSound(null);
			builder.SetVibrate(null);
			manager.Notify(notificationId, builder.Build());
		}
		catch (Exception)
		{
			// Update notifications are best-effort and must not affect monitoring.
		}
	}

	private static PendingIntent? BuildContentIntent(
		Context context,
		string? seriesKey,
		int requestCode,
		bool openVersion = false)
	{
		if (context.PackageName is not { } packageName)
			return null;
		var launchIntent = context.PackageManager?.GetLaunchIntentForPackage(packageName);
		if (launchIntent == null)
			return null;
		if (!string.IsNullOrWhiteSpace(seriesKey))
			launchIntent.PutExtra(MainActivity.NotificationSeriesKeyExtra, seriesKey);
		if (openVersion)
			launchIntent.PutExtra(MainActivity.NotificationOpenVersionExtra, true);
		launchIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
		return PendingIntent.GetActivity(
			context,
			requestCode,
			launchIntent,
			PendingIntentFlags.CancelCurrent | PendingIntentFlags.Immutable);
	}

	public override void Dispose() => GC.SuppressFinalize(this);
}
