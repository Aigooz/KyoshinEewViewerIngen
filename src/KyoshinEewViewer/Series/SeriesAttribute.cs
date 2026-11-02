using FluentAvalonia.UI.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Localization;
using System;

namespace KyoshinEewViewer.Series;

public class SeriesMeta : ObservableObject
{
	public Type Type { get; }

	/// <summary>
	/// 設定ファイルなどで使用するキー名
	/// </summary>
	public string Key { get; }

	/// <summary>
	/// 表示名
	/// </summary>
	public string Name { get; }

	public string LocalizedName => LocalizedExtension.Get($"Series_{Key}");
	public string LocalizedDetail => LocalizedExtension.Get($"SeriesDetail_{Key}");

	/// <summary>
	/// アイコン
	/// </summary>
	public FAIconSource Icon { get; }

	/// <summary>
	/// デフォルトで有効な状態にするか
	/// </summary>
	public bool IsDefaultEnabled { get; }

	/// <summary>
	/// 機能についての詳細
	/// </summary>
	public string Detail { get; }

	public SeriesMeta(Type type, string key, string name, FAIconSource icon, bool isDefaultEnabled, string detail = "")
	{
		Type = type;
		Key = key;
		Name = name;
		Icon = icon;
		IsDefaultEnabled = isDefaultEnabled;
		Detail = detail;
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(LocalizedName));
		OnPropertyChanged(nameof(LocalizedDetail));
	}
}
