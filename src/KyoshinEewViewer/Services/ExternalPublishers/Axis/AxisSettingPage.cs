using Avalonia.Controls;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using System;
using System.ComponentModel;
using KyoshinEewViewer.Series;

namespace KyoshinEewViewer.Services.ExternalPublishers.Axis;

public class AxisSettingPage : ISettingPage, INotifyPropertyChanged
{
	public bool IsVisible => true;

	public string? Icon => null;

	public string Title => LocalizedExtension.Get("AxisSettingTitle");

	public Control DisplayControl => new AxisPage() { DataContext = this };

	public ISettingPage[] SubPages => [];


	public KyoshinEewViewerConfiguration Config { get; }
	public AxisInformationProvider Client { get; }

	public AxisSettingPage(KyoshinEewViewerConfiguration config, AxisInformationProvider client)
	{
		Config = config;
		Client = client;
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	private void OnLanguageChanged(object? sender, EventArgs e)
		=> PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
}
