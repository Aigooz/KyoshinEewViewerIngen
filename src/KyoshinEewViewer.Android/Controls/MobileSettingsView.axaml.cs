using Avalonia.Controls;
using Avalonia.Interactivity;
using KyoshinEewViewer.Android.ViewModels;
using KyoshinEewViewer.Services;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileSettingsView : UserControl
{
	public MobileSettingsView()
		=> InitializeComponent();

	private MobileMainViewModel? ViewModel => DataContext as MobileMainViewModel;

	private void Back_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.Settings?.Back();

	private void Close_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.CloseSettings();

	private void OpenNotificationPage_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.Settings?.OpenPage(MobileSettingsPageKind.Notifications);

	private void OpenAdvancedEntry_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Button { DataContext: MobileSettingEntry entry } &&
			ViewModel?.Settings is { } settings)
			settings.OpenAdvancedEntry(entry);
	}

	private void OpenNotificationSettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenNotificationSettings();

	private void OpenBatterySettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenBatteryOptimizationSettings();

	private void OpenDndSettings_Click(object? sender, RoutedEventArgs e)
		=> MainActivity.OpenDndAccessSettings();

	private void EditWindowTheme_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.OpenWindowThemeEditor();

	private void EditIntensityTheme_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.OpenIntensityThemeEditor();

	private void OpenSoundFile_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Button { DataContext: Sound sound } &&
			ViewModel?.Settings?.Source is { } source)
			source.OpenSoundFile.Execute(sound.Config);
	}

	private void OpenFeedback_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.OpenFeedback();

	private void OpenVersion_Click(object? sender, RoutedEventArgs e)
		=> ViewModel?.OpenVersion();

	private void VoicevoxSpeaker_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (sender is ComboBox { SelectedItem: { } speaker } &&
			ViewModel?.Settings?.Source is { } source)
			source.UpdateVoicevoxSpeaker(speaker);
	}
}
