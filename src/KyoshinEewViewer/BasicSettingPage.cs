using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;

namespace KyoshinEewViewer;
public partial class BasicSettingPage<T> : ObservableObject, ISettingPage where T : Control, new()
{
	private readonly string? _icon;
	private readonly string _title = string.Empty;
	private readonly LocalizedValue? _localizedTitle;
	private readonly ISettingPage[] _subPages;

	public BasicSettingPage(string? icon, string title, ISettingPage[] subPages)
	{
		_icon = icon;
		_title = title;
		_subPages = subPages;
	}

	public BasicSettingPage(string? icon, LocalizedValue title, ISettingPage[] subPages)
	{
		_icon = icon;
		_localizedTitle = title;
		_subPages = subPages;
		title.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Title));
	}

	[ObservableProperty]
	public partial bool IsVisible { get; set; } = true;

	public string? Icon => _icon;
	public string Title => _localizedTitle?.Value ?? _title;
	public Control DisplayControl => new T();

	public ISettingPage[] SubPages => _subPages;
}

public partial class BasicSettingPage : ObservableObject, ISettingPage
{
	private readonly string? _icon;
	private readonly string _title = string.Empty;
	private readonly LocalizedValue? _localizedTitle;
	private readonly ISettingPage[] _subPages;

	public BasicSettingPage(string? icon, string title, ISettingPage[] subPages)
	{
		_icon = icon;
		_title = title;
		_subPages = subPages;
	}

	public BasicSettingPage(string? icon, LocalizedValue title, ISettingPage[] subPages)
	{
		_icon = icon;
		_localizedTitle = title;
		_subPages = subPages;
		title.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Title));
	}

	[ObservableProperty]
	public partial bool IsVisible { get; set; } = true;

	public string? Icon => _icon;
	public string Title => _localizedTitle?.Value ?? _title;
	public Control DisplayControl => new Panel();

	public ISettingPage[] SubPages => _subPages;
}
