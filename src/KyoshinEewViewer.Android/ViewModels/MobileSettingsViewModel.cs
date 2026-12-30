using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.Earthquake.SettingPages;
using KyoshinEewViewer.Series.KyoshinMonitor.SettingPages;
using KyoshinEewViewer.Series.Qzss.SettingPages;
using KyoshinEewViewer.Series.Radar;
using KyoshinEewViewer.Series.Tsunami.SettingPages;
using KyoshinEewViewer.Services.ExternalPublishers.Axis;
using KyoshinEewViewer.Services.Feedback;
using KyoshinEewViewer.Services.TelegramPublishers.Dmdata;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using KyoshinEewViewer.Views.SettingPages;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace KyoshinEewViewer.Android.ViewModels;

public enum MobileSettingsPageKind
{
	None,
	General,
	Features,
	Notifications,
	Sound,
	Map,
	KyoshinMonitor,
	Dmdata,
	Axis,
	Voicevox,
	Earthquake,
	Tsunami,
	Radar,
	ObservationPoints,
	Replay,
	Advanced,
}

public sealed partial class MobileSettingEntry : ObservableObject
{
	private Control? _displayControl;

	public ISettingPage Page { get; }
	public string Icon => Page.Icon ?? "\uf013";
	public string Title => Page.Title;
	public int Level { get; }
	public Thickness IndentMargin => new(Level * 14, 0, 0, 0);
	public Control DisplayControl => _displayControl ??= Page.DisplayControl;

	public MobileSettingEntry(ISettingPage page, int level)
	{
		Page = page;
		Level = level;
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
		=> OnPropertyChanged(nameof(Title));
}

public partial class MobileSettingsViewModel : ObservableObject
{
	public SettingWindowViewModel Source { get; }
	public ObservableCollection<MobileSettingEntry> Entries { get; } = [];
	public IReadOnlyList<SeriesViewModel> FeatureSeries { get; }
	public KyoshinEewViewerConfiguration Config => Source.Config;

	// Pages that ship their own view model. The native mobile pages bind directly
	// against these instances so account status, commands and statistics keep working.
	public DmdataSettingPage? DmdataPage { get; }
	public AxisSettingPage? AxisPage { get; }
	public KyoshinMonitorReplaySettingPage? ReplayPage { get; }
	private ObservationPointsDataPageViewModel? _observationPointsPage;
	public ObservationPointsDataPageViewModel? ObservationPointsPage
		=> _observationPointsPage ??= CreateObservationPointsPage();

	[ObservableProperty]
	public partial MobileSettingEntry? SelectedEntry { get; set; }

	[ObservableProperty]
	public partial Control? SelectedControl { get; set; }

	[ObservableProperty]
	public partial string PageTitle { get; set; } = LocalizedExtension.Get("MobileSettings");

	[ObservableProperty]
	public partial MobileSettingsPageKind CurrentPage { get; set; }

	[ObservableProperty]
	public partial string? MarkdownHeading { get; set; }

	[ObservableProperty]
	public partial string? MarkdownContent { get; set; }

	[ObservableProperty]
	public partial string? MarkdownSource { get; set; }

	public bool IsPageOpen => CurrentPage != MobileSettingsPageKind.None;
	public bool IsGeneralPage => CurrentPage == MobileSettingsPageKind.General;
	public bool IsFeaturesPage => CurrentPage == MobileSettingsPageKind.Features;
	public bool IsNotificationsPage => CurrentPage == MobileSettingsPageKind.Notifications;
	public bool IsSoundPage => CurrentPage == MobileSettingsPageKind.Sound;
	public bool IsMapPage => CurrentPage == MobileSettingsPageKind.Map;
	public bool IsKyoshinMonitorPage => CurrentPage == MobileSettingsPageKind.KyoshinMonitor;
	public bool IsDmdataPage => CurrentPage == MobileSettingsPageKind.Dmdata;
	public bool IsAxisPage => CurrentPage == MobileSettingsPageKind.Axis;
	public bool IsVoicevoxPage => CurrentPage == MobileSettingsPageKind.Voicevox;
	public bool IsEarthquakePage => CurrentPage == MobileSettingsPageKind.Earthquake;
	public bool IsTsunamiPage => CurrentPage == MobileSettingsPageKind.Tsunami;
	public bool IsRadarPage => CurrentPage == MobileSettingsPageKind.Radar;
	public bool IsObservationPointsPage => CurrentPage == MobileSettingsPageKind.ObservationPoints;
	public bool IsReplayPage => CurrentPage == MobileSettingsPageKind.Replay;
	public bool IsAdvancedPage => CurrentPage == MobileSettingsPageKind.Advanced;
	public bool IsMarkdownPage => MarkdownContent != null || MarkdownSource != null;
	public bool IsAdvancedListVisible =>
		CurrentPage == MobileSettingsPageKind.Advanced && SelectedEntry == null;
	public bool IsAdvancedControlVisible =>
		CurrentPage == MobileSettingsPageKind.Advanced && SelectedEntry != null && !IsMarkdownPage;
	public bool IsSettingsRoot => CurrentPage == MobileSettingsPageKind.None;
	public bool HasAdvancedEntries => Entries.Count > 0;

	public MobileSettingsViewModel(SettingWindowViewModel source)
	{
		Source = source;
		FeatureSeries = source.Series
			.Where(series => MobileMainViewModel.IsSupportedMobileSeries(series.Meta))
			.ToArray();
		DmdataPage = FindPage<DmdataSettingPage>(source.SettingPages);
		AxisPage = FindPage<AxisSettingPage>(source.SettingPages);
		ReplayPage = FindPage<KyoshinMonitorReplaySettingPage>(source.SettingPages);
		BuildEntries();
		PageTitle = LocalizedExtension.Get("MobileSettings");
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	partial void OnSelectedEntryChanged(MobileSettingEntry? value)
	{
		UpdateMarkdownPage(value);
		if (value != null)
		{
			if (CurrentPage != MobileSettingsPageKind.Advanced)
				CurrentPage = MobileSettingsPageKind.Advanced;
			// Pages with their own view model (DM-D.S.S/Axis/replay/observation points) must
			// keep their self-assigned DataContext instead of being rebound to the desktop VM.
			if (value.DisplayControl.DataContext is null)
				value.DisplayControl.DataContext = Source;
			SelectedControl = IsMarkdownPage ? null : value.DisplayControl;
			PageTitle = value.Title;
		}
		else
		{
			SelectedControl = null;
			if (CurrentPage == MobileSettingsPageKind.Advanced)
				PageTitle = GetPageTitle(MobileSettingsPageKind.Advanced);
			else if (CurrentPage == MobileSettingsPageKind.None)
				PageTitle = LocalizedExtension.Get("MobileSettings");
		}
		OnPropertyChanged(nameof(IsPageOpen));
		OnPropertyChanged(nameof(IsAdvancedListVisible));
		OnPropertyChanged(nameof(IsAdvancedControlVisible));
	}

	partial void OnCurrentPageChanged(MobileSettingsPageKind value)
	{
		foreach (var propertyName in new[]
		{
			nameof(IsPageOpen),
			nameof(IsGeneralPage),
			nameof(IsFeaturesPage),
			nameof(IsNotificationsPage),
			nameof(IsSoundPage),
			nameof(IsMapPage),
			nameof(IsKyoshinMonitorPage),
			nameof(IsDmdataPage),
			nameof(IsAxisPage),
			nameof(IsVoicevoxPage),
			nameof(IsEarthquakePage),
			nameof(IsTsunamiPage),
			nameof(IsRadarPage),
			nameof(IsObservationPointsPage),
			nameof(IsReplayPage),
			nameof(IsAdvancedPage),
			nameof(IsMarkdownPage),
			nameof(IsAdvancedListVisible),
			nameof(IsAdvancedControlVisible),
			nameof(IsSettingsRoot),
		})
			OnPropertyChanged(propertyName);
	}

	[RelayCommand]
	public void OpenPage(MobileSettingsPageKind page)
	{
		if (page == MobileSettingsPageKind.None)
			return;
		SelectedEntry = null;
		CurrentPage = page;
		PageTitle = GetPageTitle(page);
	}

	public void OpenAdvancedEntry(MobileSettingEntry entry)
	{
		// Settings with a native mobile page open as a first-class sub page instead of
		// embedding the desktop control inside a horizontally scrolling container.
		if (TryGetNativePageKind(entry.Page, out var kind))
		{
			SelectedEntry = null;
			CurrentPage = kind;
			PageTitle = entry.Title;
			return;
		}
		CurrentPage = MobileSettingsPageKind.Advanced;
		SelectedEntry = entry;
	}

	public void Back()
	{
		// Android settings are a single level deep: any sub page (native or markdown)
		// returns straight to the settings home list.
		BackToList();
	}

	public void BackToList()
	{
		SelectedEntry = null;
		CurrentPage = MobileSettingsPageKind.None;
		PageTitle = LocalizedExtension.Get("MobileSettings");
	}

	private void BuildEntries()
	{
		foreach (var page in Source.SettingPages)
			AddPage(page);
	}

	private void AddPage(ISettingPage page)
	{
		if (page is BasicSettingPage<UpdatePage> or BasicSettingPage<MultiWindowPage> ||
#if !DEBUG
			page is BasicSettingPage<DebugMenuPage> ||
#endif
			page is FeedbackSettingPage)
			return;

		if (page.SubPages.Length > 0)
		{
			foreach (var child in page.SubPages)
				AddPage(child);
			return;
		}
		if (!page.IsVisible || IsHandledByMobilePage(page) || IsDesktopOnlyPage(page))
			return;
		Entries.Add(new MobileSettingEntry(page, 0));
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		if (SelectedEntry != null)
		{
			UpdateMarkdownPage(SelectedEntry);
			PageTitle = SelectedEntry.Title;
		}
		else if (CurrentPage != MobileSettingsPageKind.None)
			PageTitle = GetPageTitle(CurrentPage);
		else
			PageTitle = LocalizedExtension.Get("MobileSettings");
	}

	private void UpdateMarkdownPage(MobileSettingEntry? entry)
	{
		var page = entry?.Page;
		MarkdownHeading = page switch
		{
			BasicSettingPage<AboutPage> => "KyoshinEewViewer for ingen",
			BasicSettingPage<LicencePage> => "LICENCE",
			_ => null,
		};
		MarkdownContent = page is BasicSettingPage<AboutPage>
			? LocalizedExtension.Get("AboutMarkdown")
			: null;
		MarkdownSource = page is BasicSettingPage<LicencePage>
			? "avares://KyoshinEewViewer/Assets/Licenses.md"
			: null;
		OnPropertyChanged(nameof(IsMarkdownPage));
		OnPropertyChanged(nameof(IsAdvancedControlVisible));
	}

	private static bool IsHandledByMobilePage(ISettingPage page)
		=> page is BasicSettingPage<GeneralPage>
			or BasicSettingPage<FeaturePage>
			or BasicSettingPage<NotifyPage>
			or BasicSettingPage<SoundPage>
			or BasicSettingPage<MapPage>
			or BasicSettingPage<KyoshinMonitorPage>
			or BasicSettingPage<KyoshinMonitorMapPage>
			or BasicSettingPage<KyoshinMonitorEewPage>;

	// Desktop-only power tools that do not translate to a touch-first phone UI.
	private static bool IsDesktopOnlyPage(ISettingPage page)
		=> page is BasicSettingPage<WorkflowPage> or QzssSettingPage;

	private static bool TryGetNativePageKind(ISettingPage page, out MobileSettingsPageKind kind)
	{
		switch (page)
		{
			case DmdataSettingPage:
				kind = MobileSettingsPageKind.Dmdata;
				return true;
			case AxisSettingPage:
				kind = MobileSettingsPageKind.Axis;
				return true;
			case KyoshinMonitorReplaySettingPage:
				kind = MobileSettingsPageKind.Replay;
				return true;
			case BasicSettingPage<VoicevoxPage>:
				kind = MobileSettingsPageKind.Voicevox;
				return true;
			case BasicSettingPage<EarthquakePage>:
				kind = MobileSettingsPageKind.Earthquake;
				return true;
			case BasicSettingPage<TsunamiPage>:
				kind = MobileSettingsPageKind.Tsunami;
				return true;
			case BasicSettingPage<RadarPage>:
				kind = MobileSettingsPageKind.Radar;
				return true;
			case BasicSettingPage<ObservationPointsDataPage>:
				kind = MobileSettingsPageKind.ObservationPoints;
				return true;
			default:
				kind = MobileSettingsPageKind.None;
				return false;
		}
	}

	private static T? FindPage<T>(IEnumerable<ISettingPage> pages) where T : class, ISettingPage
	{
		foreach (var page in pages)
		{
			if (page is T match)
				return match;
			if (page.SubPages.Length > 0 && FindPage<T>(page.SubPages) is { } nested)
				return nested;
		}
		return null;
	}

	private static ObservationPointsDataPageViewModel? CreateObservationPointsPage()
	{
		try
		{
			return new ObservationPointsDataPageViewModel();
		}
		catch
		{
			return null;
		}
	}

	private static string GetPageTitle(MobileSettingsPageKind page)
		=> page switch
		{
			MobileSettingsPageKind.General => LocalizedExtension.Get("SettingsGeneral"),
			MobileSettingsPageKind.Features => LocalizedExtension.Get("SettingsFeatures"),
			MobileSettingsPageKind.Notifications => LocalizedExtension.Get("SettingsNotifications"),
			MobileSettingsPageKind.Sound => LocalizedExtension.Get("SettingsSound"),
			MobileSettingsPageKind.Map => LocalizedExtension.Get("SettingsMap"),
			MobileSettingsPageKind.KyoshinMonitor => LocalizedExtension.Get("SettingPage_KyoshinMonitor"),
			MobileSettingsPageKind.Dmdata => "DM-D.S.S",
			MobileSettingsPageKind.Axis => LocalizedExtension.Get("AxisSettingTitle"),
			MobileSettingsPageKind.Voicevox => "VOICEVOX",
			MobileSettingsPageKind.Earthquake => LocalizedExtension.Get("SettingPage_Earthquake"),
			MobileSettingsPageKind.Tsunami => LocalizedExtension.Get("SettingPage_Tsunami"),
			MobileSettingsPageKind.Radar => LocalizedExtension.Get("SettingPage_Radar"),
			MobileSettingsPageKind.ObservationPoints => LocalizedExtension.Get("SettingPage_ObservationPoints"),
			MobileSettingsPageKind.Replay => LocalizedExtension.Get("ReplayTitle"),
			MobileSettingsPageKind.Advanced => LocalizedExtension.Get("MobileSettingsAdvanced"),
			_ => LocalizedExtension.Get("MobileSettings"),
		};
}
