using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Services;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Android.Services;
using Android.Content;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xamarin.Android.Net;

namespace KyoshinEewViewer.Android.ViewModels;

public partial class MobileVersionViewModel : ObservableObject
{
	private const string ReleasesApiUrl = "https://api.github.com/repos/Aigooz/KyoshinEewViewerIngen/releases?per_page=20";
	private const string LastNotifiedReleaseKey = "last-notified-android-release";
	private const string PendingInstallPathKey = "pending-android-update-path";
	private const string PendingInstallReleaseKey = "pending-android-update-release";
	private const string PendingInstallAssetNameKey = "pending-android-update-asset";
	private const string PendingInstallDigestKey = "pending-android-update-digest";
	private const string UpdateMimeType = "application/vnd.android.package-archive";
	private static readonly long AutomaticCheckIntervalSeconds = (long)TimeSpan.FromHours(1).TotalSeconds;
	public const string ReleasesUrl = "https://github.com/Aigooz/KyoshinEewViewerIngen/releases";
	public const string FallbackUrl = "https://ingen084.net/";
	private readonly HttpClient _client = new(new AndroidMessageHandler {
		ConnectTimeout = TimeSpan.FromSeconds(20),
		ReadTimeout = TimeSpan.FromSeconds(30),
		AllowAutoRedirect = true,
		UseProxy = true,
	}) {
		Timeout = Timeout.InfiniteTimeSpan,
	};
	private readonly SemaphoreSlim _checkLock = new(1, 1);
	private long _lastAutomaticCheckUnixTime;
	private UpdateCandidate? _availableUpdate;
	private IReadOnlyList<GitHubReleaseDownloadSource>? _resolvedDownloadSources;
	private string? _downloadedApkPath;
	private string? _downloadedAssetName;
	private string? _downloadedAssetDigest;
	private string? _lastStatusResourceKey;
	private object?[] _lastStatusArguments = [];
	private CancellationTokenSource? _downloadCancellation;
	// Track releases already surfaced through the in-app dialog so the automatic
	// check does not re-open the popup for the same release within a session.
	private readonly HashSet<string> _promptedUpdateReleases = new(StringComparer.OrdinalIgnoreCase);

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
	public partial bool CanDownloadUpdate { get; set; }

	[ObservableProperty]
	public partial string? AvailableReleaseTag { get; set; }

	[ObservableProperty]
	public partial string? AvailableAssetName { get; set; }

	[ObservableProperty]
	public partial bool IsUpdateReady { get; set; }

	[ObservableProperty]
	public partial bool CanInstallUpdate { get; set; }

	[ObservableProperty]
	public partial string? ReadyReleaseTag { get; set; }

	[ObservableProperty]
	public partial bool IsUpdatePromptVisible { get; set; }

	public string UpdatePromptMessage
		=> AvailableReleaseTag is { Length: > 0 } tag
			? string.Format(LocalizedExtension.Get("MobileVersionAvailable"), tag)
			: LocalizedExtension.Get("UpdateAvailable");
	partial void OnAvailableReleaseTagChanged(string? value)
		=> OnPropertyChanged(nameof(UpdatePromptMessage));

	public IAsyncRelayCommand CheckForUpdatesCommand { get; }
	public IAsyncRelayCommand DownloadUpdateCommand { get; }
	public IRelayCommand CancelDownloadCommand { get; }
	public IRelayCommand InstallUpdateCommand { get; }
	public IRelayCommand OpenReleasesCommand { get; }
	public IRelayCommand CopyVersionCommand { get; }

	public MobileVersionViewModel()
	{
		_client.DefaultRequestHeaders.TryAddWithoutValidation(
			"User-Agent",
			$"KEVi-Android/{AppVersion}");
		CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(automatic: false));
		DownloadUpdateCommand = new AsyncRelayCommand(DownloadUpdateAsync);
		CancelDownloadCommand = new RelayCommand(CancelDownload);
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
		RestorePendingInstall();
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

	public void OnAppResumed()
	{
		if (string.IsNullOrWhiteSpace(_downloadedApkPath))
			return;
		if (!File.Exists(_downloadedApkPath))
		{
			_downloadedApkPath = null;
			ReadyReleaseTag = null;
			IsUpdateReady = false;
			CanDownloadUpdate = _availableUpdate != null;
			CanInstallUpdate = false;
			DeletePendingInstallState();
			return;
		}

		IsUpdateReady = true;
		CanDownloadUpdate = false;
		CanInstallUpdate = true;
		if (IsDownloading)
			return;
		SetStatus("MobileVersionPendingInstall", ReadyReleaseTag ?? string.Empty);
	}

	private async Task CheckForUpdatesAsync(bool automatic)
	{
		if (!await _checkLock.WaitAsync(0))
			return;

		try
		{
			if (!automatic)
				SetStatus("MobileVersionChecking");
			else
				IsBusy = true;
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
			CanDownloadUpdate = latest != null && !IsUpdateReady && !IsDownloading;
			AvailableReleaseTag = latest?.Release.TagName;
			AvailableAssetName = latest?.Asset?.Name;
			if (latest == null)
			{
				IsUpdateReady = false;
				CanDownloadUpdate = false;
				CanInstallUpdate = false;
				IsUpdatePromptVisible = false;
				ReadyReleaseTag = null;
				_downloadedApkPath = null;
				_downloadedAssetName = null;
				_downloadedAssetDigest = null;
				DeletePendingInstallState();
				CleanupDownloadedUpdates();
				if (!automatic)
					SetStatus("MobileVersionLatest");
				return;
			}

			if (IsUpdateReady &&
				string.Equals(ReadyReleaseTag, latest.Release.TagName, StringComparison.OrdinalIgnoreCase))
			{
				if (string.Equals(
					_downloadedAssetName,
					latest.Asset?.Name,
					StringComparison.OrdinalIgnoreCase))
				{
					CanDownloadUpdate = false;
					CanInstallUpdate = true;
					SetStatus("MobileVersionPendingInstall", latest.Release.TagName);
					return;
				}

				_downloadedApkPath = null;
				_downloadedAssetName = null;
				_downloadedAssetDigest = null;
				ReadyReleaseTag = null;
				IsUpdateReady = false;
				CanInstallUpdate = false;
				DeletePendingInstallState();
				CleanupDownloadedUpdates();
			}
			else if (IsUpdateReady &&
				string.Equals(
					_downloadedAssetDigest,
					latest.Asset?.Digest,
					StringComparison.OrdinalIgnoreCase))
			{
				CanDownloadUpdate = false;
				CanInstallUpdate = true;
				SetStatus("MobileVersionPendingInstall", latest.Release.TagName);
				return;
			}
			else if (IsUpdateReady)
			{
				IsUpdateReady = false;
				CanInstallUpdate = false;
				_downloadedApkPath = null;
				_downloadedAssetName = null;
				_downloadedAssetDigest = null;
				DeletePendingInstallState();
				CleanupDownloadedUpdates();
			}
			CanDownloadUpdate = true;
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
			// 自動チェックで新しいリリースを見つけたら、アプリ内ダイアログでも通知する。
			// 同じリリースではセッション中に一度だけ表示する。
			if (automatic && _promptedUpdateReleases.Add(latest.Release.TagName))
				IsUpdatePromptVisible = true;
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Warn("KEViUpdate", $"Android update check failed: {ex.Message}");
			CanDownloadUpdate = _availableUpdate != null && !IsUpdateReady && !IsDownloading;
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
		CanDownloadUpdate = false;
		CanInstallUpdate = false;
		DownloadProgress = 0;
		DownloadProgressMax = 0;
		DownloadProgressText = string.Empty;
		IsDownloadIndeterminate = true;

		var downloadCancellation = new CancellationTokenSource();
		_downloadCancellation = downloadCancellation;
		var tempPath = Path.Combine(
			MainActivity.GetApkUpdateDirectory(),
			Path.GetFileName(candidate.Asset!.Name) + ".download");
		try
		{
			var updateDirectory = MainActivity.GetApkUpdateDirectory();
			Directory.CreateDirectory(updateDirectory);
			var fileName = Path.GetFileName(candidate.Asset!.Name);
			var targetPath = Path.Combine(updateDirectory, fileName);
			DeleteFileIfExists(tempPath);

			DownloadProgressMax = candidate.Asset.Size;
			IsDownloadIndeterminate = DownloadProgressMax <= 0;
			DownloadProgressText = string.Format(
				LocalizedExtension.Get("MobileVersionDownloadConnecting"),
				FormatByteCount(0),
				FormatByteCount(candidate.Asset.Size));
			SetStatus("MobileVersionDownloadConnectingStatus");
			_resolvedDownloadSources = await GitHubReleaseDownloadSourceResolver.ResolveAsync(
				_client,
				candidate.Asset,
				downloadCancellation.Token);
			global::Android.Util.Log.Info(
				"KEViUpdate",
				$"Android update sources ready: {string.Join(", ", _resolvedDownloadSources.Select(source => source.Name))}");
			SetStatus("MobileVersionDownloading", candidate.Release.TagName);
			await GitHubReleaseDownloader.DownloadAsync(
				_client,
				candidate.Asset,
				tempPath,
				new Progress<GitHubReleaseDownloadProgress>(value =>
				{
					DownloadProgress = value.BytesReceived;
					var sourceName = string.IsNullOrWhiteSpace(value.SourceName)
						? "GitHub"
						: value.SourceName;
					var receivedText = FormatByteCount(value.BytesReceived);
					DownloadProgressText = value.TotalBytes is { } total
						? string.Format(
							LocalizedExtension.Get("MobileVersionDownloadProgress"),
							receivedText,
							FormatByteCount(total),
							sourceName,
							value.ActiveSegments,
							value.ReconnectCount)
						: string.Format(
							LocalizedExtension.Get("MobileVersionDownloadProgressUnknown"),
							receivedText,
							sourceName,
							value.ActiveSegments,
							value.ReconnectCount);
				}),
				downloadCancellation.Token,
				_resolvedDownloadSources);

			var expectedHash = candidate.Asset.GetSha256Hash();
			if (!string.IsNullOrWhiteSpace(expectedHash))
			{
				SetStatus("MobileVersionVerifying");
				var actualHash = await ComputeSha256HashAsync(tempPath);
				if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException("Downloaded APK SHA-256 does not match the release asset.");
			}

			File.Move(tempPath, targetPath, overwrite: true);
			_downloadedApkPath = targetPath;
			_downloadedAssetName = candidate.Asset.Name;
			_downloadedAssetDigest = candidate.Asset.Digest;
			ReadyReleaseTag = candidate.Release.TagName;
			PersistPendingInstall();
			IsUpdateReady = true;
			CanDownloadUpdate = false;
			CanInstallUpdate = true;
			SetStatus("MobileVersionReadyToInstall", candidate.Release.TagName);
		}
		catch (OperationCanceledException) when (downloadCancellation.IsCancellationRequested)
		{
			CanDownloadUpdate = _availableUpdate != null;
			SetStatus("MobileVersionDownloadCancelled");
		}
		catch (Exception ex)
		{
			global::Android.Util.Log.Error("KEViUpdate", $"Android APK download failed: {ex}");
			_downloadedApkPath = null;
			_downloadedAssetName = null;
			_downloadedAssetDigest = null;
			ReadyReleaseTag = null;
			IsUpdateReady = false;
			CanDownloadUpdate = _availableUpdate != null;
			CanInstallUpdate = false;
			DeletePendingInstallState();
			SetStatus(
				"MobileVersionDownloadFailedDetail",
				ex.GetBaseException().Message);
		}
		finally
		{
			if (!IsUpdateReady)
				DeleteFileIfExists(tempPath);
			downloadCancellation.Dispose();
			_resolvedDownloadSources = null;
			if (ReferenceEquals(_downloadCancellation, downloadCancellation))
				_downloadCancellation = null;
			IsDownloading = false;
			IsBusy = false;
			IsDownloadIndeterminate = false;
		}
	}

	private void CancelDownload()
	{
		if (!IsDownloading || _downloadCancellation is not { } cancellation)
			return;
		cancellation.Cancel();
	}

	[RelayCommand]
	private void DismissUpdatePrompt()
	{
		IsUpdatePromptVisible = false;
		// 「後で」を選んだリリースは、このセッション中は自動ダイアログを出さない。
		if (AvailableReleaseTag is { Length: > 0 } tag)
			_promptedUpdateReleases.Add(tag);
	}

	private void InstallDownloadedUpdate()
	{
		if (!IsUpdateReady || string.IsNullOrWhiteSpace(_downloadedApkPath))
			return;

		IsUpdatePromptVisible = false;
		PersistPendingInstall();
		var result = MainActivity.InstallApk(_downloadedApkPath, UpdateMimeType);
		SetStatus(result switch
		{
			ApkInstallResult.Started => "MobileVersionInstallerOpened",
			ApkInstallResult.PermissionRequired => "MobileVersionInstallPermission",
			ApkInstallResult.FileMissing => "MobileVersionInstallFileMissing",
			_ => "MobileVersionInstallFailed",
		});
	}

	private void RestorePendingInstall()
	{
		var preferences = global::Android.App.Application.Context
			.GetSharedPreferences("kevi", FileCreationMode.Private);
		var path = preferences?.GetString(PendingInstallPathKey, null);
		var releaseTag = preferences?.GetString(PendingInstallReleaseKey, null);
		var assetName = preferences?.GetString(PendingInstallAssetNameKey, null);
		var digest = preferences?.GetString(PendingInstallDigestKey, null);
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			DeletePendingInstallState();
			return;
		}
		if (!string.IsNullOrWhiteSpace(releaseTag) &&
			ParseVersion(AppVersion) >= ParseVersion(releaseTag))
		{
			DeleteFileIfExists(path);
			DeletePendingInstallState();
			return;
		}

		_downloadedApkPath = path;
		_downloadedAssetName = assetName ?? Path.GetFileName(path);
		_downloadedAssetDigest = digest;
		ReadyReleaseTag = releaseTag;
		IsUpdateReady = true;
		CanDownloadUpdate = false;
		CanInstallUpdate = true;
		SetStatus("MobileVersionPendingInstall", releaseTag ?? string.Empty);
	}

	private void PersistPendingInstall()
	{
		if (string.IsNullOrWhiteSpace(_downloadedApkPath))
			return;
		var preferences = global::Android.App.Application.Context
			.GetSharedPreferences("kevi", FileCreationMode.Private);
		preferences?.Edit()?
			.PutString(PendingInstallPathKey, _downloadedApkPath)?
			.PutString(PendingInstallReleaseKey, ReadyReleaseTag)?
			.PutString(PendingInstallAssetNameKey, _downloadedAssetName)?
			.PutString(PendingInstallDigestKey, _downloadedAssetDigest)?
			.Apply();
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
		OnPropertyChanged(nameof(UpdatePromptMessage));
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

	private static string FormatByteCount(long bytes)
	{
		if (bytes >= 1024 * 1024)
			return string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", bytes / 1024d / 1024d);
		if (bytes >= 1024)
			return string.Format(CultureInfo.CurrentCulture, "{0:0.0} KB", bytes / 1024d);
		return string.Format(CultureInfo.CurrentCulture, "{0} B", bytes);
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

	private static void DeletePendingInstallState()
	{
		var preferences = global::Android.App.Application.Context
			.GetSharedPreferences("kevi", FileCreationMode.Private);
		preferences?.Edit()?
			.Remove(PendingInstallPathKey)?
			.Remove(PendingInstallReleaseKey)?
			.Remove(PendingInstallAssetNameKey)?
			.Remove(PendingInstallDigestKey)?
			.Apply();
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
