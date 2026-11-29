using Android.App;
using Android.Content;
using KyoshinEewViewer;
using KyoshinEewViewer.Core;
using Microsoft.Extensions.Logging;
using System;

namespace KyoshinEewViewer.Android.Services;

public static class AndroidUrlOpener
{
	public static void Register()
	{
		UrlOpener.RegisterPlatformHandler(url =>
		{
			if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
				(!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
				 !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
				return false;

			var context = MainActivity.Current ?? Application.Context;
			var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri.AbsoluteUri));
			intent.AddFlags(ActivityFlags.NewTask);
			try
			{
				context.StartActivity(intent);
				return true;
			}
			catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
			{
				if (ServiceLocator.Current.GetService(typeof(ILogger)) is ILogger logger)
					logger.LogWarning(ex, "No Android activity can open URL {Url}", url);
				return false;
			}
		});
	}
}
