using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Services.Feedback;
using KyoshinEewViewer.ViewModels;
using KyoshinEewViewer.Views;
using KyoshinEewViewer.Views.SettingPages;
using System;
using System.Collections.ObjectModel;

namespace KyoshinEewViewer.Android.ViewModels;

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

	[ObservableProperty]
	public partial MobileSettingEntry? SelectedEntry { get; set; }

	[ObservableProperty]
	public partial Control? SelectedControl { get; set; }

	[ObservableProperty]
	public partial string PageTitle { get; set; } = LocalizedExtension.Get("SettingsTitle");

	public bool IsPageOpen => SelectedEntry != null;

	public MobileSettingsViewModel(SettingWindowViewModel source)
	{
		Source = source;
		BuildEntries();
		PageTitle = LocalizedExtension.Get("SettingsTitle");
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	partial void OnSelectedEntryChanged(MobileSettingEntry? value)
	{
		if (value != null)
		{
			Source.SelectedSettingPage = value.Page;
			value.DisplayControl.DataContext = Source;
			SelectedControl = value.DisplayControl;
			PageTitle = value.Title;
		}
		else
		{
			SelectedControl = null;
			PageTitle = LocalizedExtension.Get("SettingsTitle");
		}
		OnPropertyChanged(nameof(IsPageOpen));
	}

	public void BackToList()
		=> SelectedEntry = null;

	private void BuildEntries()
	{
		foreach (var page in Source.SettingPages)
			AddPage(page, 0);
	}

	private void AddPage(ISettingPage page, int level)
	{
		if (page is BasicSettingPage<UpdatePage> or BasicSettingPage<MultiWindowPage> or BasicSettingPage<DebugMenuPage> ||
			page is FeedbackSettingPage)
			return;

		if (page.IsVisible)
			Entries.Add(new MobileSettingEntry(page, level));

		foreach (var child in page.SubPages)
			AddPage(child, level + 1);
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		if (SelectedEntry != null)
			PageTitle = SelectedEntry.Title;
		else
			PageTitle = LocalizedExtension.Get("SettingsTitle");
	}
}
