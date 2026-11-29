using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Localization;
using System;
using System.Reactive;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;

namespace KyoshinEewViewer.Series.KyoshinMonitor.SettingPages;

public partial class KyoshinMonitorReplaySettingPage : ObservableObject, ISettingPage
{
	public bool IsVisible => true;

	public string? Icon => null;

	public string Title => LocalizedExtension.Get("ReplayTitle");

	public Control DisplayControl => new KyoshinMonitorReplayPage() { DataContext = this };

	public ISettingPage[] SubPages => [];

	public bool IsDebug { get; }
#if DEBUG
		= true;
#endif
	// Android has no desktop settings window, so keep the safe replay-file import workflow
	// available there without exposing the rest of the debug-only desktop surfaces.
	public bool IsReplayFileImportVisible => IsDebug || OperatingSystem.IsAndroid();

	public KyoshinMonitorSeries Series { get; }
	public KyoshinEewViewerConfiguration Config { get; }
	private TimerService TimerService { get; }
	public ISubWindowsService? SubWindowService { get; }


	private int _timeshiftSeconds = 0;
	public int TimeshiftSeconds
	{
		get => _timeshiftSeconds;
		set {
			if (value > 10800)
				value = 10800;
			if (value < 0)
				value = 0;
			SetProperty(ref _timeshiftSeconds, value);
			UpdateTimeshiftString();
			TimeshiftedDateTime = TimerService.CurrentDisplayTime.AddSeconds(-TimeshiftSeconds);
		}
	}
	private string _timeshiftSecondsString = LocalizedExtension.Get("Realtime");

	public KyoshinMonitorReplaySettingPage(
		KyoshinEewViewerConfiguration config,
		KyoshinMonitorSeries series,
		TimerService timerService,
		ISubWindowsService? subWindowService)
	{
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		Series = series;
		Config = config;
		TimerService = timerService;
		SubWindowService = subWindowService;

		OffsetTimeshiftSeconds = new RelayCommand<string>(amountString =>
		{
			if (amountString != null)
				TimeshiftSeconds += int.Parse(amountString);
		});

		TimerService.DelayedTimerElapsed += t =>
		{
			TimeshiftedDateTime = t.AddSeconds(-TimeshiftSeconds);
		};
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(Title));
		UpdateTimeshiftString();
	}

	public string TimeshiftSecondsString
	{
		get => _timeshiftSecondsString;
		set => SetProperty(ref _timeshiftSecondsString, value);
	}
	private void UpdateTimeshiftString()
	{
		if (TimeshiftSeconds == 0)
		{
			TimeshiftSecondsString = LocalizedExtension.Get("Realtime");
			return;
		}

		var sb = new StringBuilder();
		var time = TimeSpan.FromSeconds(TimeshiftSeconds);
		if (time.TotalHours >= 1)
			sb.Append((int)time.TotalHours + LocalizedExtension.Get("TimeUnitHours"));
		if (time.Minutes > 0)
			sb.Append(time.Minutes + LocalizedExtension.Get("TimeUnitMinutes"));
		if (time.Seconds > 0)
			sb.Append(time.Seconds + LocalizedExtension.Get("TimeUnitSeconds"));
		sb.Append(LocalizedExtension.Get("TimeAgoSuffix"));

		TimeshiftSecondsString = sb.ToString();
	}

	[ObservableProperty]
	public partial DateTime TimeshiftedDateTime { get; set; }

	public IRelayCommand<string> OffsetTimeshiftSeconds { get; }

	public async Task OpenReplayFile()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl == null)
				return;
			var files = await KyoshinEewViewerApp.TopLevelControl.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
			{
				Title = LocalizedExtension.Get("ReplayFilePickerTitle"),
				FileTypeFilter = [FilePickerFileTypes.All],
				AllowMultiple = false,
			});
			if (files is not { Count: > 0 })
				return;

			if (files[0].TryGetLocalPath() is { } localPath)
			{
				await Series.ReplayFileInformationHost.LoadAsync(localPath);
				return;
			}

			// SAF-backed content:// files do not expose a filesystem path.
			await using var stream = await files[0].OpenReadAsync();
			await Series.ReplayFileInformationHost.LoadAsync(stream);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ReplayLoadFailedTitle"), ex.Message);
		}
	}

	private async Task ShowErrorDialog(string title, string message)
	{
		var dialog = new FAContentDialog
		{

			Title = title,
			Content = message,
			CloseButtonText = "OK"
		};

		if (SubWindowService?.SettingWindow is { } settingWindow)
			await dialog.ShowAsync(settingWindow);
		else
			await dialog.ShowAsync();
	}

	private async Task ShowInfoDialog(string title, string message)
	{
		var dialog = new FAContentDialog
		{
			Title = title,
			Content = message,
			CloseButtonText = "OK"
		};

		await dialog.ShowAsync();
	}
}
