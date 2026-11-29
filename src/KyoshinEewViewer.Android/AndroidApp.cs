using System;
using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using KyoshinEewViewer.Core;
using System.Diagnostics;
using System.IO;

namespace KyoshinEewViewer.Android;

[Application]
public class AndroidApp : AvaloniaAndroidApplication<App>
{
	private static readonly Stopwatch StartupStopwatch = Stopwatch.StartNew();

	internal static long StartupElapsedMilliseconds => StartupStopwatch.ElapsedMilliseconds;

	protected AndroidApp(IntPtr javaReference, JniHandleOwnership transfer)
		: base(javaReference, transfer)
	{
	}

	public override void OnCreate()
	{
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{StartupElapsedMilliseconds} ms] Android application OnCreate entered");
		// Configuration loading can happen before the Activity starts; establish the app-private path first.
		PlatformDirectories.SetApplicationDataPath(
			Path.Combine(
				NoBackupFilesDir?.AbsolutePath ?? FilesDir?.AbsolutePath ?? CacheDir?.AbsolutePath ?? AppContext.BaseDirectory,
				"KyoshinEewViewer"));
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{StartupElapsedMilliseconds} ms] Android application data path ready");
		base.OnCreate();
		global::Android.Util.Log.Info(
			"KEViStartup",
			$"[{StartupElapsedMilliseconds} ms] Android application OnCreate completed");
	}

	protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
	{
		return base.CustomizeAppBuilder(builder)
			.UseKeviFonts();
	}
}
