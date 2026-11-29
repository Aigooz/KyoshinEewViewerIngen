using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Android.Services;
using Microsoft.Extensions.Logging;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.ViewModels;

public partial class MobileVersionViewModel : ObservableObject
{
	private const string ReleasesApiUrl = "https://api.github.com/repos/Aigooz/KyoshinEewViewerIngen/releases?per_page=20";
	private const string LastNotifiedReleaseKey = "last-notified-android-release";
	private const string UpdateMimeType = "application/vnd.android.package-archive";
	private static readonly long AutomaticCheckIntervalSeconds = (long)TimeSpan.FromHours(1).TotalSeconds;
	public const string ReleasesUrl = "https://github.com/Aigooz/KyoshinEewViewerIngen/releases";
	public const string FallbackUrl = "https://ingen084.net/";
	private readonly HttpClient _client = new() { Timeout = Timeout.InfiniteTimeSpan };
	private readonly SemaphoreSlim _checkLock = new(1, 1);
	private long _lastAutomaticCheckUnixTime;
	private UpdateCandidate? _availableUpdate;
	private string? _downloadedApkPath;
	private string? _lastStatusResourceKey;
	private object?[] _lastStatusArguments = [];

	public string AppVersion => MainActivity.AppVersionText;
	public string AndroidVersion => MainActivity.AndroidVersionText;
	public string AndroidDevice => MainActivity.AndroidDeviceText;
	public string ReleasesUrlText => ReleasesUrl;
	public string UpdateDescription => LocalizedExtension.Get("MobileVersionUpdateDescription");
	public string InstallationDescription => LocalizedExtension.Get("MobileVersionInstallationDescription");
	public string CurrentApkArchitecture => MainActivity.RequiredApkRuntime;

	[ObservableProperty]
	public partial string? CheckStatus { get; set; }

	[ObservableProperty]
	public partial bool IsBusy { get; set; }

	[ObservableProperty]
	public partial bool IsDownloading { get; set; }

	[ObservableProperty]
	public partial bool IsDownloadIndeterminate { get; set; }

	[ObservableProperty]
	public partial double DownloadProgress { get; set; }

	[ObservableProperty]
	public partial double DownloadProgressMax { get; set; }

	[ObservableProperty]
	public partial string DownloadProgressText { get; set; } = string.Empty;

	[ObservableProperty]
	public partial bool HasAvailableUpdate { get; set; }

	[ObservableProperty]
	public partial string? AvailableReleaseTag { get; set; }

	[ObservableProperty]
	public partial string? AvailableAssetName { get; set; }

	[ObservableProperty]
	public partial bool IsUpdateReady { get; set; }

	[ObservableProperty]
	public partial string? ReadyReleaseTag { get; set; }

	public IAsyncRelayCommand CheckForUpdatesCommand { get; }
	public IAsyncRelayCommand DownloadUpdateCommand { get; }
	public IRelayCommand InstallUpdateCommand { get; }
	public IRelayCommand OpenReleasesCommand { get; }
	public IRelayCommand CopyVersionCommand { get; }

	public MobileVersionViewModel()
	{
		CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(automatic: false));
		DownloadUpdateCommand = new AsyncRelayCommand(DownloadUpdateAsync);
		InstallUpdateCommand = new RelayCommand(InstallDownloadedUpdate);
		OpenReleasesCommand = new RelayCommand(() => UrlOpener.OpenUrl(ReleasesUrl));
		CopyVersionCommand = new RelayCommand(() =>
		{
			MainActivity.CopyTextToClipboard(
				"KEVi version",
				$"KEVi Android {AppVersion}\n{AndroidVersion}\n{AndroidDevice}");
			SetStatus("MobileVersionCopied");
		});
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	public void StartAutomaticUpdateCheck()
	{
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(StartAutomaticUpdateCheck, DispatcherPriority.Background);
			return;
		}
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var lastCheck = Interlocked.Read(ref _lastAutomaticCheckUnixTime);
		if (now - lastCheck < AutomaticCheckIntervalSeconds)
			return;
		if (Interlocked.CompareExchange(ref _lastAutomaticCheckUnixTime, now, lastCheck) != lastCheck)
			return;
		_ = CheckForUpdatesAsync(automatic: true);
	}

	private async Task CheckForUpdatesAsync(bool automatic)
	{
		if (!await _checkLock.WaitAsync(0))
			return;

		try
		{
			IsBusy = true;
			if (!automatic)
				SetStatus("MobileVersionChecking");

			_client.DefaultRequestHeaders.TryAddWithoutValidation(
				"User-Agent",
				$"KEVi-Android/{AppVersion}");
			var currentVersion = ParseVersion(AppVersion);
			var assetSuffix = $"-android-{MainActivity.RequiredApkRuntime}.apk";
			var releases = await GitHubRelease.GetReleasesAsync(_client, ReleasesApiUrl);
			var latest = (releases ?? [])
				.Where(release => !release.Draft && !release.Prerelease)
				.Select(release => new UpdateCandidate(
					release,
					ParseVersion(release.TagName),
					release.Assets?
						.Where(asset => asset.State is null or "uploaded")
						.FirstOrDefault(asset =>
							asset.Name.EndsWith(assetSuffix, StringComparison.OrdinalIgnoreCase))))
				.Where(candidate => candidate.Asset != null && candidate.Version > currentVersion)
				.OrderByDescending(candidate => candidate.Version)
				.ThenByDescending(candidate => candidate.Release.CreatedAt)
				.FirstOrDefault();

			_availableUpdate = latest;
			HasAvailableUpdate = latest != null;
			AvailableReleaseTag = latest?.Release.TagName;
			AvailableAssetName = latest?.Asset?.Name;
			if (latest == null)
			{
				IsUpdateReady = false;
				ReadyReleaseTag = null;
				_downloadedApkPath = null;
				CleanupDownloadedUpdates();
				if (!automatic)
					SetStatus("MobileVersionLatest");
				return;
			}

			SetStatus("MobileVersionAvailable", latest.Release.TagName);
			if (!string.Equals(
				CurrentReleaseTag,
				latest.Release.TagName,
				StringComparison.OrdinalIgnoreCase))
			{
				AndroidNotificationProvider.SendUpdateAvailableNotification(
					global::Android.App.Application.Context,
					latest.Release.TagName);
				SetLastNotifiedRelease(latest.Release.TagName);
			}
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Warn("KEViUpdate", $"Android update check failed: {ex.Message}");
			if (!automatic)
				SetStatus("MobileVersionCheckFailed");
		}
		finally
		{
			IsBusy = false;
			_checkLock.Release();
		}
	}

	private async Task DownloadUpdateAsync()
	{
		if (_availableUpdate is not { } candidate || IsBusy || IsDownloading)
			return;

		IsBusy = true;
		IsDownloading = true;
		IsUpdateReady = false;
		DownloadProgress = 0;
		DownloadProgressMax = 0;
		DownloadProgressText = string.Empty;
		IsDownloadIndeterminate = true;
		SetStatus("MobileVersionDownloading", candidate.Release.TagName);

		string? tempPath = null;
		try
		{
			var updateDirectory = MainActivity.GetApkUpdateDirectory();
			Directory.CreateDirectory(updateDirectory);
			var fileName = Path.GetFileName(candidate.Asset!.Name);
			var targetPath = Path.Combine(updateDirectory, fileName);
			tempPath = targetPath + ".download";
			DeleteFileIfExists(tempPath);

			using var response = await _client.SendAsync(
				new HttpRequestMessage(HttpMethod.Get, candidate.Asset.BrowserDownloadUrl),
				HttpCompletionOption.ResponseHeadersRead);
			response.EnsureSuccessStatusCode();

			var contentLength = response.Content.Headers.ContentLength;
			DownloadProgressMax = contentLength is > 0 ? contentLength.Value : 0;
			IsDownloadIndeterminate = DownloadProgressMax <= 0;
			await using (var source = await response.Content.ReadAsStreamAsync())
			await using (var destination = new FileStream(
				tempPath,
				FileMode.Create,
				FileAccess.Write,
				FileShare.None,
				81920,
				FileOptions.Asynchronous | FileOptions.SequentialScan))
			{
				var buffer = new byte[81920];
				long downloaded = 0;
				int read;
				while ((read = await source.ReadAsync(buffer)) > 0)
				{
					await destination.WriteAsync(buffer.AsMemory(0, read));
					downloaded += read;
					DownloadProgress = downloaded;
					DownloadProgressText = contentLength is > 0
						? string.Format(
							CultureInfo.CurrentCulture,
							"{0:0.0} / {1:0.0} MB",
							downloaded / 1024d / 1024d,
							contentLength.Value / 1024d / 1024d)
						: string.Format(
							CultureInfo.CurrentCulture,
							"{0:0.0} MB",
							downloaded / 1024d / 1024d);
				}
			}

			var expectedHash = candidate.Asset.GetSha256Hash();
			if (!string.IsNullOrWhiteSpace(expectedHash))
			{
				SetStatus("MobileVersionVerifying");
				var actualHash = await ComputeSha256HashAsync(tempPath);
				if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException("Downloaded APK SHA-256 does not match the release asset.");
			}

			File.Move(tempPath, targetPath, overwrite: true);
			tempPath = null;
			_downloadedApkPath = targetPath;
			ReadyReleaseTag = candidate.Release.TagName;
			IsUpdateReady = true;
			SetStatus("MobileVersionReadyToInstall", candidate.Release.TagName);
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Error("KEViUpdate", $"Android APK download failed: {ex}");
			SetStatus("MobileVersionDownloadFailed");
		}
		finally
		{
			if (tempPath != null)
				DeleteFileIfExists(tempPath);
			IsDownloading = false;
			IsBusy = false;
			IsDownloadIndeterminate = false;
		}
	}

	private void InstallDownloadedUpdate()
	{
		if (!IsUpdateReady || string.IsNullOrWhiteSpace(_downloadedApkPath))
			return;

		var result = MainActivity.InstallApk(_downloadedApkPath, UpdateMimeType);
		SetStatus(result switch
		{
			ApkInstallResult.Started => "MobileVersionInstallerOpened",
			ApkInstallResult.PermissionRequired => "MobileVersionInstallPermission",
			ApkInstallResult.FileMissing => "MobileVersionInstallFileMissing",
			_ => "MobileVersionInstallFailed",
		});
	}

	private void SetStatus(string resourceKey, params object?[] arguments)
	{
		_lastStatusResourceKey = resourceKey;
		_lastStatusArguments = arguments;
		CheckStatus = arguments.Length == 0
			? LocalizedExtension.Get(resourceKey)
			: string.Format(LocalizedExtension.Get(resourceKey), arguments);
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(UpdateDescription));
		OnPropertyChanged(nameof(InstallationDescription));
		if (_lastStatusResourceKey is { } resourceKey && CheckStatus is not null)
			SetStatus(resourceKey, _lastStatusArguments);
	}

	private static Version ParseVersion(string value)
	{
		var normalized = value.Trim();
		if (normalized.StartsWith('v') || normalized.StartsWith('V'))
			normalized = normalized[1..];
		var (version, _) = Utils.ParseVersionString(normalized);
		return version;
	}

	private static async Task<string> ComputeSha256HashAsync(string filePath)
	{
		await using var stream = File.OpenRead(filePath);
		return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
	}

	private static void DeleteFileIfExists(string path)
	{
		try
		{
			if (File.Exists(path))
				File.Delete(path);
		}
		catch (IOException)
		{
			// A stale download is harmless; the next attempt can replace it.
		}
	}

	private static void CleanupDownloadedUpdates()
	{
		try
		{
			var directory = MainActivity.GetApkUpdateDirectory();
			if (!Directory.Exists(directory))
				return;
			foreach (var file in Directory.EnumerateFiles(directory, "*.apk"))
				DeleteFileIfExists(file);
			foreach (var file in Directory.EnumerateFiles(directory, "*.download"))
				DeleteFileIfExists(file);
		}
		catch (Exception)
		{
			// Cache cleanup must not make a successful version check fail.
		}
	}

	private static string? CurrentReleaseTag
		=> global::Android.App.Application.Context
			.GetSharedPreferences("kevi", global::Android.Content.FileCreationMode.Private)?
			.GetString(LastNotifiedReleaseKey, null);

	private static void SetLastNotifiedRelease(string releaseTag)
	{
		var preferences = global::Android.App.Application.Context
			.GetSharedPreferences("kevi", global::Android.Content.FileCreationMode.Private);
		preferences?.Edit()?.PutString(LastNotifiedReleaseKey, releaseTag)?.Apply();
	}

	private sealed record UpdateCandidate(
		GitHubRelease Release,
		Version Version,
		GitHubReleaseAsset? Asset);
}
