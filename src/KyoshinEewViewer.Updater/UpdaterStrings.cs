using System.Globalization;
using System.Resources;

namespace KyoshinEewViewer.Updater;

internal static class UpdaterStrings
{
	private static readonly ResourceManager ResourceManager = new("KyoshinEewViewer.Updater.Resources", typeof(UpdaterStrings).Assembly);
	private static CultureInfo Culture { get; set; } = new("ja-JP");

	public static void SetLanguage(string? language)
		=> Culture = language == "zh-Hans" ? new CultureInfo("zh-Hans") : new CultureInfo("ja-JP");

	public static string Get(string key)
		=> ResourceManager.GetString(key, Culture) ?? key;
}
