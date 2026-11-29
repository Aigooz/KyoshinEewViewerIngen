using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.Qzss;
using KyoshinEewViewer.Series.Radar;
using KyoshinEewViewer.Series.Tsunami;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KyoshinEewViewer.Android.ViewModels;

public sealed partial class MobileSetupWizardViewModel : ObservableObject
{
	public event Action? CompletionRequested;

	public sealed class WizardThemeOption
	{
		public required ThemeSelector.WindowTheme Theme { get; init; }
		public required string Name { get; init; }
	}

	public sealed class WizardIntensityThemeOption
	{
		public required ThemeSelector.IntensityTheme Theme { get; init; }
		public required string Name { get; init; }
	}

	private readonly KyoshinEewViewerConfiguration _config;
	private readonly bool _showThemeStep;
	private readonly Dictionary<string, bool> _initialSeriesState;

	public IReadOnlyList<WizardThemeOption> WindowThemes { get; }
	public IReadOnlyList<WizardIntensityThemeOption> IntensityThemes { get; }

	[ObservableProperty]
	public partial int StepIndex { get; set; }

	[ObservableProperty]
	public partial WizardThemeOption? SelectedWindowTheme { get; set; }

	[ObservableProperty]
	public partial WizardIntensityThemeOption? SelectedIntensityTheme { get; set; }

	public int StepCount => _showThemeStep ? 4 : 3;
	public string StepText => $"{GetDisplayedStepIndex() + 1} / {StepCount}";
	public string Title => LocalizedExtension.Get(StepIndex switch
	{
		0 => "MobileWizardWelcomeTitle",
		1 => "MobileWizardSeriesTitle",
		2 when _showThemeStep => "MobileWizardThemeTitle",
		_ => "MobileWizardReadyTitle",
	});
	public bool IsWelcomeStep => StepIndex == 0;
	public bool IsSeriesStep => StepIndex == 1;
	public bool IsThemeStep => _showThemeStep && StepIndex == 2;
	public bool IsReadyStep => _showThemeStep ? StepIndex == 3 : StepIndex == 2;
	public bool CanGoBack => StepIndex > 0;
	public bool IsLastStep => IsReadyStep;
	public string PrimaryButtonText => LocalizedExtension.Get(IsLastStep ? "MobileWizardStart" : "MobileWizardNext");

	public bool IsKyoshinMonitorEnabled
	{
		get => GetSeriesEnabled(KyoshinMonitorSeries.MetaData);
		set => SetSeriesEnabled(KyoshinMonitorSeries.MetaData.Key, value);
	}
	public bool IsEarthquakeEnabled
	{
		get => GetSeriesEnabled(EarthquakeSeries.MetaData);
		set => SetSeriesEnabled(EarthquakeSeries.MetaData.Key, value);
	}
	public bool IsTsunamiEnabled
	{
		get => GetSeriesEnabled(TsunamiSeries.MetaData);
		set => SetSeriesEnabled(TsunamiSeries.MetaData.Key, value);
	}
	public bool IsQzssEnabled
	{
		get => GetSeriesEnabled(QzssSeries.MetaData);
		set => SetSeriesEnabled(QzssSeries.MetaData.Key, value);
	}
	public bool IsRadarEnabled
	{
		get => GetSeriesEnabled(RadarSeries.MetaData);
		set => SetSeriesEnabled(RadarSeries.MetaData.Key, value);
	}

	public MobileSetupWizardViewModel(KyoshinEewViewerConfiguration config, bool showThemeStep = true)
	{
		_config = config;
		_showThemeStep = showThemeStep;
		WindowThemes = KyoshinEewViewerApp.Selector?.WindowThemes?
			.Select(x => new WizardThemeOption { Theme = x, Name = x.Meta.DisplayName })
			.ToList() ?? [];
		IntensityThemes = KyoshinEewViewerApp.Selector?.IntensityThemes?
			.Select(x => new WizardIntensityThemeOption { Theme = x, Name = x.Meta.DisplayName })
			.ToList() ?? [];
		SelectedWindowTheme = WindowThemes.FirstOrDefault(x => x.Theme.Meta == config.Theme.WindowTheme) ?? WindowThemes.FirstOrDefault();
		SelectedIntensityTheme = IntensityThemes.FirstOrDefault(x => x.Theme.Meta == config.Theme.IntensityTheme) ?? IntensityThemes.FirstOrDefault();
		_initialSeriesState = new Dictionary<string, bool>(StringComparer.Ordinal)
		{
			[KyoshinMonitorSeries.MetaData.Key] = IsKyoshinMonitorEnabled,
			[EarthquakeSeries.MetaData.Key] = IsEarthquakeEnabled,
			[TsunamiSeries.MetaData.Key] = IsTsunamiEnabled,
			[RadarSeries.MetaData.Key] = IsRadarEnabled,
			[QzssSeries.MetaData.Key] = IsQzssEnabled,
		};
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	partial void OnStepIndexChanged(int value)
	{
		OnPropertyChanged(nameof(StepText));
		OnPropertyChanged(nameof(Title));
		OnPropertyChanged(nameof(IsWelcomeStep));
		OnPropertyChanged(nameof(IsSeriesStep));
		OnPropertyChanged(nameof(IsThemeStep));
		OnPropertyChanged(nameof(IsReadyStep));
		OnPropertyChanged(nameof(CanGoBack));
		OnPropertyChanged(nameof(IsLastStep));
		OnPropertyChanged(nameof(PrimaryButtonText));
	}

	partial void OnSelectedWindowThemeChanged(WizardThemeOption? value)
	{
		if (value == null || KyoshinEewViewerApp.Selector == null)
			return;
		KyoshinEewViewerApp.Selector.SelectedWindowTheme = value.Theme;
		_config.Theme.WindowTheme = value.Theme.Meta;
	}

	partial void OnSelectedIntensityThemeChanged(WizardIntensityThemeOption? value)
	{
		if (value == null || KyoshinEewViewerApp.Selector == null)
			return;
		KyoshinEewViewerApp.Selector.SelectedIntensityTheme = value.Theme;
		_config.Theme.IntensityTheme = value.Theme.Meta;
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(Title));
		OnPropertyChanged(nameof(PrimaryButtonText));
	}

	public void MoveNext()
	{
		if (IsSeriesStep && !_showThemeStep)
			StepIndex = 2;
		else if (!IsLastStep)
			StepIndex++;
	}

	[RelayCommand]
	public void MoveBack()
	{
		if (CanGoBack && IsReadyStep && !_showThemeStep)
			StepIndex = 1;
		else if (CanGoBack)
			StepIndex--;
	}

	private int GetDisplayedStepIndex()
		=> StepIndex;

	public void RequestCompletion()
		=> CompletionRequested?.Invoke();

	public bool HasSeriesSelectionChanged
		=> IsKyoshinMonitorEnabled != _initialSeriesState[KyoshinMonitorSeries.MetaData.Key] ||
			IsEarthquakeEnabled != _initialSeriesState[EarthquakeSeries.MetaData.Key] ||
			IsTsunamiEnabled != _initialSeriesState[TsunamiSeries.MetaData.Key] ||
			IsRadarEnabled != _initialSeriesState[RadarSeries.MetaData.Key] ||
			IsQzssEnabled != _initialSeriesState[QzssSeries.MetaData.Key];

	private bool GetSeriesEnabled(SeriesMeta meta)
		=> _config.SeriesEnable.TryGetValue(meta.Key, out var enabled) ? enabled : meta.IsDefaultEnabled;

	private void SetSeriesEnabled(string key, bool enabled)
		=> _config.SeriesEnable[key] = enabled;
}
