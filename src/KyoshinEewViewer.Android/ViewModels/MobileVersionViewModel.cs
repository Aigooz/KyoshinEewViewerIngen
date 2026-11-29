using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.ViewModels;

public partial class MobileVersionViewModel : ObservableObject
{
	private const string ReleasesApiUrl = "https://api.github.com/repos/ingen084/KyoshinEewViewerIngen/releases?per_page=20";
	public const string ReleasesUrl = "https://github.com/ingen084/KyoshinEewViewerIngen/releases";
	public const string FallbackUrl = "https://ingen084.net/";
	public string AppVersion => MainActivity.AppVersionText;
	public string AndroidVersion => MainActivity.AndroidVersionText;
	public string AndroidDevice => MainActivity.AndroidDeviceText;
	public string ReleasesUrlText => ReleasesUrl;
	public string UpdateDescription => LocalizedExtension.Get("MobileVersionUpdateDescription");
	public string InstallationDescription => LocalizedExtension.Get("MobileVersionInstallationDescription");

	[ObservableProperty]
	public partial string? CheckStatus { get; set; }

	[ObservableProperty]
	public partial bool IsBusy { get; set; }

	public IAsyncRelayCommand CheckForUpdatesCommand { get; }
	public IRelayCommand OpenReleasesCommand { get; }
	public IRelayCommand CopyVersionCommand { get; }

	public MobileVersionViewModel()
	{
		CheckForUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync);
		OpenReleasesCommand = new RelayCommand(() => UrlOpener.OpenUrl(ReleasesUrl));
		CopyVersionCommand = new RelayCommand(() =>
		{
			MainActivity.CopyTextToClipboard(
				"KEVi version",
				$"KEVi Android {AppVersion}\n{AndroidVersion}\n{AndroidDevice}");
			CheckStatus = LocalizedExtension.Get("MobileVersionCopied");
		});
	}

	private async Task CheckForUpdatesAsync()
	{
		IsBusy = true;
		CheckStatus = LocalizedExtension.Get("MobileVersionChecking");
		try
		{
			using var client = new HttpClient();
			client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"KEVi-Android/{AppVersion}");
			var (currentVersion, currentSuffix) = Utils.ParseVersionString(AppVersion);
			var releases = await GitHubRelease.GetReleasesAsync(client, ReleasesApiUrl);
			var candidates = (releases ?? [])
				.Where(x => !x.Draft && !x.Prerelease)
				.Select(x => (Release: x, Parsed: Utils.ParseVersionString(x.TagName)))
				.Where(x => x.Parsed.version > currentVersion ||
					(x.Parsed.version == currentVersion && Utils.IsNewerSuffix(currentSuffix, x.Parsed.suffix)))
				.OrderByDescending(x => x.Parsed.version)
				.ThenByDescending(x => Utils.GetSuffixPriority(x.Parsed.suffix))
				.ToArray();
			var latest = candidates.FirstOrDefault();
			CheckStatus = latest.Release is { } release
				? string.Format(LocalizedExtension.Get("MobileVersionAvailable"), release.TagName)
				: LocalizedExtension.Get("MobileVersionLatest");
		}
		catch (Exception)
		{
			CheckStatus = LocalizedExtension.Get("MobileVersionCheckFailed");
		}
		finally
		{
			IsBusy = false;
		}
	}
}
