using Avalonia.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using Sentry;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Updater;

public partial class MainWindow : Window
{
	private HttpClient Client { get; } = new();
	private const string GithubReleasesUrl = "https://api.github.com/repos/ingen084/KyoshinEewViewerIngen/releases";
	private string UpdateDirectory { get; set; } = "../";
	private const string SettingsFileName = "config.json";

	// RIDとファイルを紐付ける
	private static Dictionary<string, string> RiMap { get; } = new()
	{
		{ "win-x64", "KyoshinEewViewer-windows-x64.zip" },
		{ "win-arm64", "KyoshinEewViewer-windows-arm64.zip" },
		{ "win10-x64", "KyoshinEewViewer-windows-x64.zip" },
		{ "linux-x64", "KyoshinEewViewer-ubuntu-x64.zip" },
		{ "linux-arm64", "KyoshinEewViewer-ubuntu-arm64.zip" },
		{ "ubuntu-x64", "KyoshinEewViewer-ubuntu-x64.zip" },
		{ "ubuntu-arm64", "KyoshinEewViewer-ubuntu-arm64.zip" },
	};

	public MainWindow()
	{
		InitializeComponent();

		Client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "KEViUpdater;" + Utils.Version);
		CloseButton.Content = UpdaterStrings.Get("Close");
		CloseButton.Tapped += (s, e) => Close();
		DoUpdate();
	}

	private async void DoUpdate()
	{
		Progress.Value = 0;
		Progress.IsIndeterminate = true;
		ProgressText.Text = "";

		if (Design.IsDesignMode)
			return;

		// 引数で指定されていたら上書きする
		UpdateDirectory = Program.OverrideKevPath ?? UpdateDirectory;

		IDisposable? sentry = null;
		try
		{
			while (Process.GetProcessesByName("KyoshinEewViewer").Length != 0)
			{
				CloseButton.IsEnabled = true;
				InfoText.Text = "KyoshinEewViewer のプロセスが終了するのを待っています";
				await Task.Delay(1000);
			}
			CloseButton.IsEnabled = false;
			InfoText.Text = UpdaterStrings.Get("GettingUpdates");

			// アプリによる保存を待ってから
			await Task.Delay(1000);
			if (!File.Exists(Path.Combine("../", SettingsFileName)))
				throw new Exception(UpdaterStrings.Get("ApplicationNotFound"));
			if (JsonSerializer.Deserialize<KyoshinEewViewerConfiguration>(File.ReadAllText(Path.Combine("../", SettingsFileName))) is not { } config)
				throw new Exception(UpdaterStrings.Get("ConfigurationReadFailed"));

			// 現在のバージョンを取得（suffix対応）
			var currentVersionString = config.SavedVersionWithSuffix ?? Utils.InternalVersion;
			var (currentVersion, currentSuffix) = Utils.ParseVersionString(currentVersionString);

			// 取得してでかい順に並べる
			var version = (await GitHubRelease.GetReleasesAsync(Client, GithubReleasesUrl))
				// ドラフトリリースではなく、現在のバージョンより新しく、不安定版が有効
				.Where(r =>
				{
					if (r.Draft) return false;
					if (!config.Update.UsePreReleaseBuild && r.Prerelease) return false;
					
					var (releaseVersion, releaseSuffix) = Utils.ParseVersionString(r.TagName);
					
					// バージョン比較: より新しいか同じバージョンで新しいsuffixか
					var isNewerVersion = releaseVersion > currentVersion || 
					                    (releaseVersion == currentVersion && Utils.IsNewerSuffix(currentSuffix, releaseSuffix));
					                    
					if (!isNewerVersion) return false;
					
					// 不安定版フィルター
					return config.Update.UseUnstableBuild || releaseVersion.Build == 0;
				})
				.OrderByDescending(r =>
				{
					var (v, suffix) = Utils.ParseVersionString(r.TagName);
					return (v, Utils.GetSuffixPriority(suffix));
				})
				.FirstOrDefault();

			if (string.IsNullOrWhiteSpace(version?.Url))
			{
				InfoText.Text = UpdaterStrings.Get("NoUpdates");
				Progress.IsIndeterminate = false;
				CloseButton.IsEnabled = true;
				return;
			}

			// エラー情報の収集が有効な場合だけSentryを初期化する
			if (config.Update.SendCrashReport)
			{
				sentry = SentrySdk.Init(o =>
				{
					o.Dsn = "https://5bb942b42f6f4c63ab50a1d429ff69bf@sentry.ingen084.net/3";
					o.AutoSessionTracking = true;
				});
				SentrySdk.ConfigureScope(s =>
				{
					s.Release = Core.Utils.Version;
					s.User = new SentryUser {
						IpAddress = "{{auto}}",
					};
				});
			}

			InfoText.Text = string.Format(UpdaterStrings.Get("UpdatingVersion"), version.TagName);

			var ri = RuntimeInformation.RuntimeIdentifier;
			if (!RiMap.TryGetValue(ri, out var value))
			{
				InfoText.Text = UpdaterStrings.Get("UnsupportedPlatform");
				Progress.IsIndeterminate = false;
				CloseButton.IsEnabled = true;
				return;
			}
			var asset = version.Assets.FirstOrDefault(a => a.Name == value);
			if (asset is null)
			{
				InfoText.Text = UpdaterStrings.Get("ReleaseFileNotFound");
				Progress.IsIndeterminate = false;
				CloseButton.IsEnabled = true;
				return;
			}

			InfoText.Text = string.Format(UpdaterStrings.Get("DownloadingVersion"), version.TagName);
			Progress.IsIndeterminate = false;

			var tmpFileName = Path.GetTempFileName();
			// ダウンロード開始
			await using (var fileStream = File.OpenWrite(tmpFileName))
			{
				using var response = await Client.GetAsync(asset.BrowserDownloadUrl, HttpCompletionOption.ResponseHeadersRead);
				Progress.Maximum = 100;
				var contentLength = response.Content.Headers.ContentLength ?? throw new Exception(UpdaterStrings.Get("DownloadSizeUnavailable"));

				await using var inputStream = await response.Content.ReadAsStreamAsync();

				var total = 0;
				var buffer = new byte[1024];
				while (true)
				{
					var readed = await inputStream.ReadAsync(buffer);
					if (readed == 0)
						break;

					total += readed;
					Progress.Value = (double)total / contentLength * 100;
					ProgressText.Text = string.Format(UpdaterStrings.Get("DownloadProgress"), total / 1024, contentLength / 1024);

					await fileStream.WriteAsync(buffer.AsMemory(0, readed));
				}
			}

			InfoText.Text = UpdaterStrings.Get("ExtractingFiles");
			Progress.IsIndeterminate = true;
			ProgressText.Text = "";

			await Task.Run(() => ZipFile.ExtractToDirectory(tmpFileName, UpdateDirectory, true));
			File.Delete(tmpFileName);
#if LINUX
			new Mono.Unix.UnixFileInfo(Path.Combine(UpdateDirectory, "KyoshinEewViewer")).FileAccessPermissions |=
					Mono.Unix.FileAccessPermissions.UserExecute | Mono.Unix.FileAccessPermissions.GroupExecute | Mono.Unix.FileAccessPermissions.OtherExecute;
#endif

			InfoText.Text = UpdaterStrings.Get("UpdateComplete");
			Progress.IsIndeterminate = false;

			await Task.Delay(100);

			await Task.Run(() => Process.Start(new ProcessStartInfo(Path.Combine(UpdateDirectory, "KyoshinEewViewer")) { WorkingDirectory = UpdateDirectory }));

			await Task.Delay(2000);

			Close();
		}
		catch (Exception ex)
		{
			SentrySdk.CaptureException(ex);
			InfoText.Text = UpdaterStrings.Get("UpdateFailed");
			ProgressText.Text = ex.Message;
			Progress.IsIndeterminate = false;
			CloseButton.IsEnabled = true;
		}
		finally
		{
			sentry?.Dispose();
		}
	}

}
