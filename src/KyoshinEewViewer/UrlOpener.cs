using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Core;

namespace KyoshinEewViewer;

public static class UrlOpener
{
	private static Func<string, bool>? _platformHandler;

	/// <summary>
	/// プラットフォーム固有の URL オープナーを登録します。
	/// true を返した場合は既定のプロセス起動処理を行いません。
	/// </summary>
	public static void RegisterPlatformHandler(Func<string, bool> handler)
		=> _platformHandler = handler;

	public static void OpenUrl(string url)
	{
		try
		{
			if (_platformHandler?.Invoke(url) == true)
				return;

			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
			{
				url = url.Replace("&", "^&");
				Process.Start(new ProcessStartInfo("cmd", $"/c start {url}") { CreateNoWindow = true });
			}
			else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
				Process.Start("xdg-open", url);
			else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				Process.Start("open", url);
		}
		catch(Exception ex)
		{
			AppLog.Default.LogError(ex, "URLオープンに失敗しました");
		}
	}
}
