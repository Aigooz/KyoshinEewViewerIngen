using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace KyoshinEewViewer.Android.ViewModels;

public enum MobileThemeFieldKind
{
	Text,
	Color,
	Toggle,
	Number,
}

public sealed partial class MobileThemeField : ObservableObject
{
	private readonly Action<string> _setText;
	private readonly Action<double> _setNumber;
	private readonly Action<bool> _setBoolean;
	private readonly Action _changed;
	private string _textValue;
	private double _numberValue;
	private bool _booleanValue;
	private Color? _colorValue;
	private bool _isColorValid = true;

	public string PropertyName { get; }
	public string DisplayName { get; }
	public string Group { get; }
	public MobileThemeFieldKind Kind { get; }
	public bool IsColor => Kind == MobileThemeFieldKind.Color;
	public bool IsToggle => Kind == MobileThemeFieldKind.Toggle;
	public bool IsNumber => Kind == MobileThemeFieldKind.Number;
	public bool IsText => Kind == MobileThemeFieldKind.Text;
	public bool ShowsColorValidation => IsColor && !IsColorValid;
	public IBrush? ColorPreview => _colorValue is { } color ? new SolidColorBrush(color) : null;
	public bool IsColorValid
	{
		get => _isColorValid;
		private set {
			if (_isColorValid == value)
				return;
			_isColorValid = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(ShowsColorValidation));
		}
	}

	public string SearchText { get; }

	public string TextValue
	{
		get => _textValue;
		set {
			if (_textValue == value)
				return;
			_textValue = value;
			OnPropertyChanged();
			if (Kind == MobileThemeFieldKind.Color)
			{
				if (!Color.TryParse(value, out var parsed))
				{
					IsColorValid = false;
					return;
				}

				IsColorValid = true;
				_colorValue = parsed;
				OnPropertyChanged(nameof(ColorValue));
				OnPropertyChanged(nameof(ColorPreview));
			}
			_setText(value);
			_changed();
		}
	}

	public Color? ColorValue
	{
		get => _colorValue;
		set {
			if (_colorValue == value)
				return;
			_colorValue = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(ColorPreview));
			if (value is { } color)
			{
				_textValue = "#" + color.ToUInt32().ToString("x8");
				IsColorValid = true;
			}
			OnPropertyChanged(nameof(TextValue));
			_setText(_textValue);
			_changed();
		}
	}

	public double NumberValue
	{
		get => _numberValue;
		set {
			if (Math.Abs(_numberValue - value) < 0.0001)
				return;
			_numberValue = value;
			OnPropertyChanged();
			_setNumber(value);
			_changed();
		}
	}

	public double NumberMinimum { get; }
	public double NumberMaximum { get; }
	public double NumberIncrement { get; }

	public bool BooleanValue
	{
		get => _booleanValue;
		set {
			if (_booleanValue == value)
				return;
			_booleanValue = value;
			OnPropertyChanged();
			_setBoolean(value);
			_changed();
		}
	}

	public MobileThemeField(
		string propertyName,
		string displayName,
		string group,
		MobileThemeFieldKind kind,
		Action<string> setText,
		Action<double> setNumber,
		Action<bool> setBoolean,
		Action changed,
		string initialText = "",
		double initialNumber = 0,
		bool initialBoolean = false,
		double numberMinimum = 0,
		double numberMaximum = 1,
		double numberIncrement = 0.01)
	{
		PropertyName = propertyName;
		DisplayName = displayName;
		Group = group;
		Kind = kind;
		_setText = setText;
		_setNumber = setNumber;
		_setBoolean = setBoolean;
		_changed = changed;
		_textValue = initialText;
		_numberValue = initialNumber;
		_booleanValue = initialBoolean;
		NumberMinimum = numberMinimum;
		NumberMaximum = numberMaximum;
		NumberIncrement = numberIncrement;
		if (kind == MobileThemeFieldKind.Color)
		{
			if (Color.TryParse(initialText, out var color))
				_colorValue = color;
			else
				_isColorValid = false;
		}
		SearchText = $"{propertyName} {displayName} {group}".ToLowerInvariant();
	}
}

public sealed partial class MobileThemeOption : ObservableObject
{
	public ThemeSelector.WindowTheme? WindowTheme { get; }
	public ThemeSelector.IntensityTheme? IntensityTheme { get; }
	public bool IsIntensity => IntensityTheme != null;
	public string Name => WindowTheme?.Theme.Name ?? IntensityTheme?.Theme.Name ?? "";
	public string Detail => WindowTheme?.Meta.DisplayName ?? IntensityTheme?.Meta.DisplayName ?? "";

	public MobileThemeOption(ThemeSelector.WindowTheme theme)
		=> WindowTheme = theme;

	public MobileThemeOption(ThemeSelector.IntensityTheme theme)
		=> IntensityTheme = theme;

	public override string ToString() => Name;
}

public sealed partial class MobileThemeEditorViewModel : ObservableObject
{
	private static readonly Dictionary<string, string> WindowResourceKeys = new()
	{
		[nameof(WindowTheme.Name)] = "ThemeName",
		[nameof(WindowTheme.TitleBackgroundColor)] = "ThemeTitleSidebarColor",
		[nameof(WindowTheme.IsDark)] = "ThemeDarkBase",
		[nameof(WindowTheme.OverseasLandColor)] = "ThemeOverseasLand",
		[nameof(WindowTheme.LandColor)] = "ThemeLand",
		[nameof(WindowTheme.LandStrokeColor)] = "ThemeCoastline",
		[nameof(WindowTheme.LandStrokeThickness)] = "ThemeCoastlineThickness",
		[nameof(WindowTheme.PrefStrokeColor)] = "ThemePrefectureBoundaryColor",
		[nameof(WindowTheme.PrefStrokeThickness)] = "ThemePrefectureBoundaryThickness",
		[nameof(WindowTheme.AreaStrokeColor)] = "ThemeAreaBoundaryColor",
		[nameof(WindowTheme.AreaStrokeThickness)] = "ThemeAreaBoundaryThickness",
		[nameof(WindowTheme.MainBackgroundColor)] = "ThemeMainBackground",
		[nameof(WindowTheme.ForegroundColor)] = "ThemeMainForeground",
		[nameof(WindowTheme.SubForegroundColor)] = "ThemeSubForeground",
		[nameof(WindowTheme.EmphasisForegroundColor)] = "ThemeEmphasisForeground",
		[nameof(WindowTheme.DockBackgroundColor)] = "ThemeBackground",
		[nameof(WindowTheme.DockTitleBackgroundColor)] = "ThemeHeaderBackground",
		[nameof(WindowTheme.DockWarningBackgroundColor)] = "ThemeWarningWidgetBackground",
		[nameof(WindowTheme.DockWarningTitleBackgroundColor)] = "ThemeWarningWidgetHeaderBackground",
		[nameof(WindowTheme.WarningForegroundColor)] = "ThemeWarningForeground",
		[nameof(WindowTheme.WarningSubForegroundColor)] = "ThemeWarningSubForeground",
		[nameof(WindowTheme.WarningBackgroundColor)] = "ThemeWarningBackground",
		[nameof(WindowTheme.TsunamiForecastColor)] = "ThemeTsunamiForecastBackground",
		[nameof(WindowTheme.TsunamiForecastForegroundColor)] = "ThemeTsunamiForecastForeground",
		[nameof(WindowTheme.TsunamiAdvisoryColor)] = "ThemeTsunamiAdvisoryBackground",
		[nameof(WindowTheme.TsunamiAdvisoryForegroundColor)] = "ThemeTsunamiAdvisoryForeground",
		[nameof(WindowTheme.TsunamiWarningColor)] = "ThemeTsunamiWarningBackground",
		[nameof(WindowTheme.TsunamiWarningForegroundColor)] = "ThemeTsunamiWarningForeground",
		[nameof(WindowTheme.TsunamiMajorWarningColor)] = "ThemeTsunamiMajorWarningBackground",
		[nameof(WindowTheme.TsunamiMajorWarningForegroundColor)] = "ThemeTsunamiMajorWarningForeground",
		[nameof(WindowTheme.EarthquakeHypocenterBorderColor)] = "ThemeHypocenterBorder",
		[nameof(WindowTheme.EarthquakeHypocenterColor)] = "ThemeHypocenterCenter",
		[nameof(WindowTheme.EewForecastHypocenterBorderColor)] = "ThemeHypocenterForecastBorder",
		[nameof(WindowTheme.EewForecastHypocenterColor)] = "ThemeHypocenterForecastCenter",
		[nameof(WindowTheme.EewWarningHypocenterBorderColor)] = "ThemeHypocenterWarningBorder",
		[nameof(WindowTheme.EewWarningHypocenterColor)] = "ThemeHypocenterWarningCenter",
		[nameof(WindowTheme.IsEewHypocenterBlinkAnimation)] = "ThemeHypocenterBlink",
		[nameof(WindowTheme.EewForecastPWaveColor)] = "ThemeWaveForecastP",
		[nameof(WindowTheme.EewForecastSWaveColor)] = "ThemeWaveForecastS",
		[nameof(WindowTheme.IsEewForecastSWaveGradient)] = "ThemeWaveForecastGradient",
		[nameof(WindowTheme.EewWarningPWaveColor)] = "ThemeWaveWarningP",
		[nameof(WindowTheme.EewWarningSWaveColor)] = "ThemeWaveWarningS",
		[nameof(WindowTheme.IsEewWarningSWaveGradient)] = "ThemeWaveWarningGradient",
		[nameof(WindowTheme.AshfallLight)] = "ThemeAshfallLightBackground",
		[nameof(WindowTheme.AshfallLightForeground)] = "ThemeAshfallLightForeground",
		[nameof(WindowTheme.AshfallModerate)] = "ThemeAshfallModerateBackground",
		[nameof(WindowTheme.AshfallModerateForeground)] = "ThemeAshfallModerateForeground",
		[nameof(WindowTheme.AshfallHeavy)] = "ThemeAshfallHeavyBackground",
		[nameof(WindowTheme.AshfallHeavyForeground)] = "ThemeAshfallHeavyForeground",
		[nameof(WindowTheme.SmallVolcanicBombFall)] = "ThemeSmallVolcanicBombBackground",
		[nameof(WindowTheme.SmallVolcanicBombFallForeground)] = "ThemeSmallVolcanicBombForeground",
		[nameof(WindowTheme.WeatherWarningLevel5Color)] = "ThemeAlertLevel5",
		[nameof(WindowTheme.WeatherWarningLevel4Color)] = "ThemeAlertLevel4",
		[nameof(WindowTheme.WeatherWarningLevel3Color)] = "ThemeAlertLevel3",
		[nameof(WindowTheme.WeatherWarningLevel2Color)] = "ThemeAlertLevel2",
		[nameof(WindowTheme.MarineWarningTyphoonColor)] = "ThemeMarineTyphoon",
		[nameof(WindowTheme.MarineWarningStormColor)] = "ThemeMarineStorm",
		[nameof(WindowTheme.MarineWarningGaleColor)] = "ThemeMarineGale",
		[nameof(WindowTheme.MarineWarningWindColor)] = "ThemeMarineWind",
	};

	private static readonly HashSet<string> WindowTextProperties =
	[
		nameof(WindowTheme.Name),
	];

	private static readonly HashSet<string> WindowBooleanProperties =
	[
		nameof(WindowTheme.IsDark),
		nameof(WindowTheme.IsEewHypocenterBlinkAnimation),
		nameof(WindowTheme.IsEewForecastSWaveGradient),
		nameof(WindowTheme.IsEewWarningSWaveGradient),
	];

	private static readonly HashSet<string> WindowNumberProperties =
	[
		nameof(WindowTheme.LandStrokeThickness),
		nameof(WindowTheme.PrefStrokeThickness),
		nameof(WindowTheme.AreaStrokeThickness),
	];

	private readonly ThemeSelector _selector;
	private readonly DispatcherTimer _previewTimer;
	private WindowTheme? _workingWindowTheme;
	private IntensityTheme? _workingIntensityTheme;
	private ThemeSelector.WindowTheme? _originalWindowTheme;
	private ThemeSelector.IntensityTheme? _originalIntensityTheme;
	private bool _isUpdatingSelection;
	private bool _isClosing;

	public ObservableCollection<MobileThemeField> Fields { get; } = [];
	public ObservableCollection<MobileThemeField> VisibleFields { get; } = [];
	public ObservableCollection<MobileThemeOption> WindowThemes { get; } = [];
	public ObservableCollection<MobileThemeOption> IntensityThemes { get; } = [];

	[ObservableProperty]
	public partial bool IsWindowTheme { get; set; }

	[ObservableProperty]
	public partial bool IsIntensityTheme { get; set; }

	[ObservableProperty]
	public partial MobileThemeOption? SelectedWindowTheme { get; set; }

	[ObservableProperty]
	public partial MobileThemeOption? SelectedIntensityTheme { get; set; }

	[ObservableProperty]
	public partial string SearchText { get; set; } = "";

	[ObservableProperty]
	public partial string EditorTitle { get; set; } = "";

	[ObservableProperty]
	public partial string EditorSubtitle { get; set; } = "";

	[ObservableProperty]
	public partial string? StatusMessage { get; set; }

	[ObservableProperty]
	public partial bool HasChanges { get; set; }

	[ObservableProperty]
	public partial bool IsSaving { get; set; }

	public IRelayCommand SaveCommand { get; }
	public IRelayCommand ResetCommand { get; }

	public MobileThemeEditorViewModel()
	{
		_selector = KyoshinEewViewerApp.Selector ?? throw new InvalidOperationException("Theme selector is not ready.");
		_previewTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
		{
			_previewTimer.Stop();
			ApplyPreview();
		});
		SaveCommand = new RelayCommand(Save, () => !IsSaving);
		ResetCommand = new RelayCommand(Reset);
		ReloadThemeOptions();
	}

	public void OpenWindowTheme(ThemeSelector.WindowTheme? theme)
	{
		theme ??= _selector.SelectedWindowTheme;
		if (theme == null)
			return;

		_isClosing = false;
		IsWindowTheme = true;
		IsIntensityTheme = false;
		_originalWindowTheme = theme;
		_originalIntensityTheme = null;
		_workingWindowTheme = theme.Theme.Clone();
		_workingIntensityTheme = null;
		EditorTitle = LocalizedExtension.Get("ThemeEditorTitle");
		EditorSubtitle = theme.Meta.DisplayName;
		StatusMessage = null;
		HasChanges = false;
		SearchText = "";
		BuildWindowFields(_workingWindowTheme);
		_isUpdatingSelection = true;
		SelectedWindowTheme = WindowThemes.FirstOrDefault(x => ReferenceEquals(x.WindowTheme, theme)) ??
			WindowThemes.FirstOrDefault(x => x.WindowTheme?.Meta == theme.Meta);
		_isUpdatingSelection = false;
		ApplyPreview();
	}

	public void OpenIntensityTheme(ThemeSelector.IntensityTheme? theme)
	{
		theme ??= _selector.SelectedIntensityTheme;
		if (theme == null)
			return;

		_isClosing = false;
		IsWindowTheme = false;
		IsIntensityTheme = true;
		_originalWindowTheme = null;
		_originalIntensityTheme = theme;
		_workingWindowTheme = null;
		_workingIntensityTheme = theme.Theme.Clone();
		EditorTitle = LocalizedExtension.Get("IntensityThemeTitleEditor");
		EditorSubtitle = theme.Meta.DisplayName;
		StatusMessage = null;
		HasChanges = false;
		SearchText = "";
		BuildIntensityFields(_workingIntensityTheme);
		_isUpdatingSelection = true;
		SelectedIntensityTheme = IntensityThemes.FirstOrDefault(x => ReferenceEquals(x.IntensityTheme, theme)) ??
			IntensityThemes.FirstOrDefault(x => x.IntensityTheme?.Meta == theme.Meta);
		_isUpdatingSelection = false;
		ApplyPreview();
	}

	public void Close()
	{
		if (_isClosing)
			return;
		_isClosing = true;
		_previewTimer.Stop();
		if (_originalWindowTheme != null)
			_selector.SelectedWindowTheme = _originalWindowTheme;
		if (_originalIntensityTheme != null)
			_selector.SelectedIntensityTheme = _originalIntensityTheme;
		Fields.Clear();
		VisibleFields.Clear();
		StatusMessage = null;
		HasChanges = false;
	}

	public void RequestClose(Action close)
	{
		if (!HasChanges)
		{
			close();
			return;
		}

		ConfirmDiscard(
			LocalizedExtension.Get("ThemeDiscardOnCloseTitle"),
			LocalizedExtension.Get("ThemeDiscardOnCloseMessage"),
			close);
	}

	partial void OnSearchTextChanged(string value)
		=> ApplyFilter();

	partial void OnSelectedWindowThemeChanged(MobileThemeOption? value)
	{
		if (_isUpdatingSelection || !IsWindowTheme || value?.WindowTheme is not { } theme)
			return;
		if (HasChanges && !ReferenceEquals(theme, _originalWindowTheme))
		{
			RestoreWindowThemeSelection();
			ConfirmDiscard(
				LocalizedExtension.Get("MobileThemeDiscardSwitchTitle"),
				LocalizedExtension.Get("MobileThemeDiscardSwitchMessage"),
				() => OpenWindowTheme(theme));
			return;
		}
		OpenWindowTheme(theme);
	}

	partial void OnSelectedIntensityThemeChanged(MobileThemeOption? value)
	{
		if (_isUpdatingSelection || !IsIntensityTheme || value?.IntensityTheme is not { } theme)
			return;
		if (HasChanges && !ReferenceEquals(theme, _originalIntensityTheme))
		{
			RestoreIntensityThemeSelection();
			ConfirmDiscard(
				LocalizedExtension.Get("MobileThemeDiscardSwitchTitle"),
				LocalizedExtension.Get("MobileThemeDiscardSwitchMessage"),
				() => OpenIntensityTheme(theme));
			return;
		}
		OpenIntensityTheme(theme);
	}

	private void RestoreWindowThemeSelection()
	{
		_isUpdatingSelection = true;
		SelectedWindowTheme = WindowThemes.FirstOrDefault(x => ReferenceEquals(x.WindowTheme, _originalWindowTheme));
		_isUpdatingSelection = false;
	}

	private void RestoreIntensityThemeSelection()
	{
		_isUpdatingSelection = true;
		SelectedIntensityTheme = IntensityThemes.FirstOrDefault(x => ReferenceEquals(x.IntensityTheme, _originalIntensityTheme));
		_isUpdatingSelection = false;
	}

	private static void ConfirmDiscard(string title, string message, Action confirmed)
	{
		var activity = MainActivity.Current;
		if (activity == null)
		{
			confirmed();
			return;
		}
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(() => ConfirmDiscard(title, message, confirmed));
			return;
		}

		new global::Android.App.AlertDialog.Builder(activity)
			.SetTitle(title)
			.SetMessage(message)
			.SetPositiveButton(LocalizedExtension.Get("DialogYes"), (_, _) => confirmed())
			.SetNegativeButton(LocalizedExtension.Get("DialogNo"), (_, _) => { })
			.Show();
	}

	private void ReloadThemeOptions()
	{
		WindowThemes.Clear();
		IntensityThemes.Clear();
		foreach (var theme in _selector.WindowThemes ?? [])
			WindowThemes.Add(new MobileThemeOption(theme));
		foreach (var theme in _selector.IntensityThemes ?? [])
			IntensityThemes.Add(new MobileThemeOption(theme));
	}

	private void BuildWindowFields(WindowTheme theme)
	{
		Fields.Clear();
		var properties = typeof(WindowTheme)
			.GetProperties(BindingFlags.Instance | BindingFlags.Public)
			.Where(x => x.CanRead && x.CanWrite)
			.OrderBy(x => WindowFieldOrder(x.Name));
		foreach (var property in properties)
		{
			var name = property.Name;
			var label = WindowLabel(name);
			var group = WindowGroup(name);
			if (name == nameof(WindowTheme.Name))
			{
				Fields.Add(new MobileThemeField(
					name, label, group, MobileThemeFieldKind.Text,
					value => theme.Name = value,
					_ => { }, _ => { }, MarkChanged,
					initialText: theme.Name));
			}
			else if (WindowBooleanProperties.Contains(name))
			{
				Fields.Add(new MobileThemeField(
					name, label, group, MobileThemeFieldKind.Toggle,
					_ => { }, _ => { },
					value => property.SetValue(theme, value),
					MarkChanged,
					initialBoolean: (bool)(property.GetValue(theme) ?? false)));
			}
			else if (WindowNumberProperties.Contains(name))
			{
				Fields.Add(new MobileThemeField(
					name, label, group, MobileThemeFieldKind.Number,
					_ => { }, value => property.SetValue(theme, value), _ => { },
					MarkChanged,
					initialNumber: Convert.ToDouble(property.GetValue(theme) ?? 0d),
					numberMaximum: 3,
					numberIncrement: 0.02));
			}
			else if (property.PropertyType == typeof(string))
			{
				Fields.Add(new MobileThemeField(
					name, label, group, MobileThemeFieldKind.Color,
					value => property.SetValue(theme, value),
					_ => { }, _ => { }, MarkChanged,
					initialText: (string?)property.GetValue(theme) ?? ""));
			}
		}
		ApplyFilter();
	}

	private void BuildIntensityFields(IntensityTheme theme)
	{
		Fields.Clear();
		var properties = typeof(IntensityTheme)
			.GetProperties(BindingFlags.Instance | BindingFlags.Public)
			.Where(x => x.CanRead && x.CanWrite)
			.OrderBy(x => IntensityFieldOrder(x.Name));
		foreach (var property in properties)
		{
			var name = property.Name;
			var label = IntensityLabel(name);
			var group = name.StartsWith("Lpgm", StringComparison.Ordinal)
				? LocalizedExtension.Get("ThemeLongPeriodIntensity")
				: LocalizedExtension.Get("ThemeIntensity");
			if (name == nameof(IntensityTheme.Name))
			{
				Fields.Add(new MobileThemeField(
					name, LocalizedExtension.Get("ThemeName"), group, MobileThemeFieldKind.Text,
					value => theme.Name = value,
					_ => { }, _ => { }, MarkChanged,
					initialText: theme.Name));
			}
			else if (name == nameof(IntensityTheme.BorderWidthMultiply))
			{
				Fields.Add(new MobileThemeField(
					name, LocalizedExtension.Get("ThemeBorderWidth"), group, MobileThemeFieldKind.Number,
					_ => { }, value => theme.BorderWidthMultiply = (float)value, _ => { }, MarkChanged,
					initialNumber: theme.BorderWidthMultiply,
					numberMaximum: 1,
					numberIncrement: 0.005));
			}
			else
			{
				Fields.Add(new MobileThemeField(
					name, label, group, MobileThemeFieldKind.Color,
					value => property.SetValue(theme, value),
					_ => { }, _ => { }, MarkChanged,
					initialText: (string?)property.GetValue(theme) ?? ""));
			}
		}
		ApplyFilter();
	}

	private void ApplyFilter()
	{
		var query = SearchText?.Trim().ToLowerInvariant() ?? "";
		VisibleFields.Clear();
		foreach (var field in Fields)
		{
			if (string.IsNullOrEmpty(query) || field.SearchText.Contains(query, StringComparison.Ordinal))
				VisibleFields.Add(field);
		}
	}

	private void MarkChanged()
	{
		HasChanges = true;
		StatusMessage = null;
		_previewTimer.Stop();
		_previewTimer.Start();
	}

	private void ApplyPreview()
	{
		if (_isClosing)
			return;
		if (IsWindowTheme && _workingWindowTheme != null)
		{
			var clone = _workingWindowTheme.Clone();
			_selector.SelectedWindowTheme = new(
				new(ThemeType.Temporary, LocalizedExtension.Get("ThemeEditing")),
				clone,
				clone.CreateResourceDictionary());
		}
		else if (IsIntensityTheme && _workingIntensityTheme != null)
		{
			var clone = _workingIntensityTheme.Clone();
			_selector.SelectedIntensityTheme = new(
				new(ThemeType.Temporary, LocalizedExtension.Get("ThemeEditing")),
				clone,
				clone.CreateResourceDictionary());
		}
	}

	private void Save()
	{
		if (IsSaving)
			return;
		if (Fields.Any(x => x.IsColor && !x.IsColorValid))
		{
			StatusMessage = LocalizedExtension.Get("MobileThemeFixInvalidColors");
			return;
		}
		IsSaving = true;
		_previewTimer.Stop();
		try
		{
			if (IsWindowTheme && _workingWindowTheme != null && _originalWindowTheme != null)
				SaveWindowTheme(_workingWindowTheme, _originalWindowTheme);
			else if (IsIntensityTheme && _workingIntensityTheme != null && _originalIntensityTheme != null)
				SaveIntensityTheme(_workingIntensityTheme, _originalIntensityTheme);
			else
				throw new InvalidOperationException("No theme is being edited.");
		}
		catch (Exception ex)
		{
			StatusMessage = string.Format(LocalizedExtension.Get("ThemeSaveFailedMessage"), ex.Message);
		}
		finally
		{
			IsSaving = false;
		}
	}

	private void SaveWindowTheme(WindowTheme theme, ThemeSelector.WindowTheme original)
	{
		var directory = Path.Combine(PlatformDirectories.ApplicationData, "Themes");
		PlatformDirectories.EnsureDirectoryExists(directory);
		var identifier = original.Meta.Type == ThemeType.ExternalFile
			? original.Meta.Identifier
			: GetUniqueThemeFileName(directory, theme.Name);
		var path = Path.Combine(directory, identifier);
		File.WriteAllText(path, JsonSerializer.Serialize(theme));
		var committedTheme = theme.Clone();
		var saved = new ThemeSelector.WindowTheme(
			new(ThemeType.ExternalFile, identifier),
			committedTheme,
			committedTheme.CreateResourceDictionary());
		if (original.Meta.Type == ThemeType.ExternalFile)
			ReplaceWindowThemeOption(original, saved);
		else if (_selector.WindowThemes is { } windowThemes)
			windowThemes.Add(saved);
		else
			throw new InvalidOperationException("Window theme collection is not available.");
		_selector.SelectedWindowTheme = saved;
		_originalWindowTheme = saved;
		_workingWindowTheme = committedTheme.Clone();
		HasChanges = false;
		ReloadThemeOptions();
		_isUpdatingSelection = true;
		SelectedWindowTheme = WindowThemes.FirstOrDefault(x => ReferenceEquals(x.WindowTheme, saved));
		_isUpdatingSelection = false;
		BuildWindowFields(_workingWindowTheme);
		StatusMessage = LocalizedExtension.Get("MobileThemeSaved");
		ConfigurationLoader.Save(ServiceLocator.Current.RequireService<KyoshinEewViewerConfiguration>());
	}

	private void SaveIntensityTheme(IntensityTheme theme, ThemeSelector.IntensityTheme original)
	{
		var directory = Path.Combine(PlatformDirectories.ApplicationData, "IntensityThemes");
		PlatformDirectories.EnsureDirectoryExists(directory);
		var identifier = original.Meta.Type == ThemeType.ExternalFile
			? original.Meta.Identifier
			: GetUniqueThemeFileName(directory, theme.Name);
		var path = Path.Combine(directory, identifier);
		File.WriteAllText(path, JsonSerializer.Serialize(theme));
		var committedTheme = theme.Clone();
		var saved = new ThemeSelector.IntensityTheme(
			new(ThemeType.ExternalFile, identifier),
			committedTheme,
			committedTheme.CreateResourceDictionary());
		if (original.Meta.Type == ThemeType.ExternalFile)
			ReplaceIntensityThemeOption(original, saved);
		else if (_selector.IntensityThemes is { } intensityThemes)
			intensityThemes.Add(saved);
		else
			throw new InvalidOperationException("Intensity theme collection is not available.");
		_selector.SelectedIntensityTheme = saved;
		_originalIntensityTheme = saved;
		_workingIntensityTheme = committedTheme.Clone();
		HasChanges = false;
		ReloadThemeOptions();
		_isUpdatingSelection = true;
		SelectedIntensityTheme = IntensityThemes.FirstOrDefault(x => ReferenceEquals(x.IntensityTheme, saved));
		_isUpdatingSelection = false;
		BuildIntensityFields(_workingIntensityTheme);
		StatusMessage = LocalizedExtension.Get("MobileThemeSaved");
		ConfigurationLoader.Save(ServiceLocator.Current.RequireService<KyoshinEewViewerConfiguration>());
	}

	private void ReplaceWindowThemeOption(ThemeSelector.WindowTheme original, ThemeSelector.WindowTheme replacement)
	{
		if (_selector.WindowThemes is not { } themes)
			throw new InvalidOperationException("Window theme collection is not available.");
		var index = themes.IndexOf(original);
		if (index >= 0)
		{
			themes.RemoveAt(index);
			themes.Insert(index, replacement);
		}
		else
			themes.Add(replacement);
	}

	private void ReplaceIntensityThemeOption(ThemeSelector.IntensityTheme original, ThemeSelector.IntensityTheme replacement)
	{
		if (_selector.IntensityThemes is not { } themes)
			throw new InvalidOperationException("Intensity theme collection is not available.");
		var index = themes.IndexOf(original);
		if (index >= 0)
		{
			themes.RemoveAt(index);
			themes.Insert(index, replacement);
		}
		else
			themes.Add(replacement);
	}

	private void Reset()
	{
		_previewTimer.Stop();
		if (IsWindowTheme && _originalWindowTheme != null)
			OpenWindowTheme(_originalWindowTheme);
		else if (IsIntensityTheme && _originalIntensityTheme != null)
			OpenIntensityTheme(_originalIntensityTheme);
	}

	private static string GetUniqueThemeFileName(string directory, string name)
	{
		name = string.IsNullOrWhiteSpace(name) ? "MobileTheme" : name.Trim();
		foreach (var invalid in Path.GetInvalidFileNameChars())
			name = name.Replace(invalid, '_');
		if (name.Length > 100)
			name = name[..100];
		var candidate = $"{name}.json";
		var suffix = 2;
		while (File.Exists(Path.Combine(directory, candidate)))
			candidate = $"{name}-{suffix++}.json";
		return candidate;
	}

	private static string WindowLabel(string name)
		=> WindowResourceKeys.TryGetValue(name, out var key)
			? LocalizedExtension.Get(key)
			: SplitPropertyName(name);

	private static string WindowGroup(string name)
	{
		if (name is nameof(WindowTheme.Name) or
			nameof(WindowTheme.TitleBackgroundColor) or
			nameof(WindowTheme.IsDark) or
			nameof(WindowTheme.MainBackgroundColor) or
			nameof(WindowTheme.ForegroundColor) or
			nameof(WindowTheme.SubForegroundColor) or
			nameof(WindowTheme.EmphasisForegroundColor) or
			nameof(WindowTheme.WarningForegroundColor) or
			nameof(WindowTheme.WarningSubForegroundColor) or
			nameof(WindowTheme.WarningBackgroundColor))
			return LocalizedExtension.Get("ThemeWholeWindow");
		if (name.Contains("Dock", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeWidgets");
		if (name.Contains("Land", StringComparison.Ordinal) ||
			name.Contains("Stroke", StringComparison.Ordinal) ||
			name.Contains("Area", StringComparison.Ordinal) ||
			name.Contains("Pref", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeMapSection");
		if (name.Contains("Tsunami", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeTsunamiInfo");
		if (name.Contains("Earthquake", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeEarthquakeInfo");
		if (name.Contains("Eew", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeEew");
		if (name.Contains("Weather", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeWeatherWarning");
		if (name.Contains("Marine", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeMarineWarning");
		if (name.Contains("Ashfall", StringComparison.Ordinal) ||
			name.Contains("Volcanic", StringComparison.Ordinal))
			return LocalizedExtension.Get("ThemeVolcanoInfo");
		return LocalizedExtension.Get("ThemeEditorTitle");
	}

	private static int WindowFieldOrder(string name)
	{
		var index = Array.IndexOf(WindowPropertyOrder, name);
		return index >= 0 ? index : int.MaxValue;
	}

	private static readonly string[] WindowPropertyOrder =
	[
		nameof(WindowTheme.Name),
		nameof(WindowTheme.IsDark),
		nameof(WindowTheme.TitleBackgroundColor),
		nameof(WindowTheme.MainBackgroundColor),
		nameof(WindowTheme.ForegroundColor),
		nameof(WindowTheme.SubForegroundColor),
		nameof(WindowTheme.EmphasisForegroundColor),
		nameof(WindowTheme.WarningForegroundColor),
		nameof(WindowTheme.WarningSubForegroundColor),
		nameof(WindowTheme.WarningBackgroundColor),
		nameof(WindowTheme.DockBackgroundColor),
		nameof(WindowTheme.DockTitleBackgroundColor),
		nameof(WindowTheme.DockWarningBackgroundColor),
		nameof(WindowTheme.DockWarningTitleBackgroundColor),
		nameof(WindowTheme.OverseasLandColor),
		nameof(WindowTheme.LandColor),
		nameof(WindowTheme.LandStrokeColor),
		nameof(WindowTheme.LandStrokeThickness),
		nameof(WindowTheme.PrefStrokeColor),
		nameof(WindowTheme.PrefStrokeThickness),
		nameof(WindowTheme.AreaStrokeColor),
		nameof(WindowTheme.AreaStrokeThickness),
		nameof(WindowTheme.EarthquakeHypocenterBorderColor),
		nameof(WindowTheme.EarthquakeHypocenterColor),
		nameof(WindowTheme.EewForecastHypocenterBorderColor),
		nameof(WindowTheme.EewForecastHypocenterColor),
		nameof(WindowTheme.EewWarningHypocenterBorderColor),
		nameof(WindowTheme.EewWarningHypocenterColor),
		nameof(WindowTheme.IsEewHypocenterBlinkAnimation),
		nameof(WindowTheme.EewForecastPWaveColor),
		nameof(WindowTheme.EewForecastSWaveColor),
		nameof(WindowTheme.IsEewForecastSWaveGradient),
		nameof(WindowTheme.EewWarningPWaveColor),
		nameof(WindowTheme.EewWarningSWaveColor),
		nameof(WindowTheme.IsEewWarningSWaveGradient),
		nameof(WindowTheme.TsunamiForecastColor),
		nameof(WindowTheme.TsunamiForecastForegroundColor),
		nameof(WindowTheme.TsunamiAdvisoryColor),
		nameof(WindowTheme.TsunamiAdvisoryForegroundColor),
		nameof(WindowTheme.TsunamiWarningColor),
		nameof(WindowTheme.TsunamiWarningForegroundColor),
		nameof(WindowTheme.TsunamiMajorWarningColor),
		nameof(WindowTheme.TsunamiMajorWarningForegroundColor),
		nameof(WindowTheme.AshfallLight),
		nameof(WindowTheme.AshfallLightForeground),
		nameof(WindowTheme.AshfallModerate),
		nameof(WindowTheme.AshfallModerateForeground),
		nameof(WindowTheme.AshfallHeavy),
		nameof(WindowTheme.AshfallHeavyForeground),
		nameof(WindowTheme.SmallVolcanicBombFall),
		nameof(WindowTheme.SmallVolcanicBombFallForeground),
		nameof(WindowTheme.WeatherWarningLevel5Color),
		nameof(WindowTheme.WeatherWarningLevel4Color),
		nameof(WindowTheme.WeatherWarningLevel3Color),
		nameof(WindowTheme.WeatherWarningLevel2Color),
		nameof(WindowTheme.MarineWarningTyphoonColor),
		nameof(WindowTheme.MarineWarningStormColor),
		nameof(WindowTheme.MarineWarningGaleColor),
		nameof(WindowTheme.MarineWarningWindColor),
	];

	private static string IntensityLabel(string name)
	{
		if (name is nameof(IntensityTheme.Name) or nameof(IntensityTheme.BorderWidthMultiply))
			return name == nameof(IntensityTheme.Name)
				? LocalizedExtension.Get("ThemeName")
				: LocalizedExtension.Get("ThemeBorderWidth");

		var isLpgm = name.StartsWith("Lpgm", StringComparison.Ordinal);
		var value = isLpgm ? name[4..] : name;
		var suffix = value.EndsWith("Foreground", StringComparison.Ordinal)
			? "Foreground"
			: value.EndsWith("Background", StringComparison.Ordinal)
				? "Background"
				: value.EndsWith("Border", StringComparison.Ordinal)
					? "Border"
					: "";
		var level = suffix.Length == 0 ? value : value[..^suffix.Length];
		var levelName = level switch
		{
			"Unknown" => LocalizedExtension.Get("IntensityThemeUnknown"),
			"Error" => LocalizedExtension.Get("IntensityThemeAnomaly"),
			"Int0" => LocalizedExtension.Get("IntensityThemeLevel0"),
			"Int1" => LocalizedExtension.Get("IntensityThemeLevel1"),
			"Int2" => LocalizedExtension.Get("IntensityThemeLevel2"),
			"Int3" => LocalizedExtension.Get("IntensityThemeLevel3"),
			"Int4" => LocalizedExtension.Get("IntensityThemeLevel4"),
			"Int5Lower" => LocalizedExtension.Get("IntensityThemeLevel5Lower"),
			"Int5Upper" => LocalizedExtension.Get("IntensityThemeLevel5Upper"),
			"Int6Lower" => LocalizedExtension.Get("IntensityThemeLevel6Lower"),
			"Int6Upper" => LocalizedExtension.Get("IntensityThemeLevel6Upper"),
			"Int7" => LocalizedExtension.Get("IntensityThemeLevel7"),
			_ => SplitPropertyName(level),
		};
		var colorName = suffix switch
		{
			"Foreground" => LocalizedExtension.Get("ThemeColorText"),
			"Background" => LocalizedExtension.Get("ThemeColorFill"),
			"Border" => LocalizedExtension.Get("ThemeColorEdge"),
			_ => "",
		};
		return $"{levelName} {colorName}".Trim();
	}

	private static int IntensityFieldOrder(string name)
	{
		if (name == nameof(IntensityTheme.Name))
			return -2;
		if (name == nameof(IntensityTheme.BorderWidthMultiply))
			return -1;
		var isLpgm = name.StartsWith("Lpgm", StringComparison.Ordinal);
		var normalized = isLpgm ? name[4..] : name;
		var level = normalized
			.Replace("Foreground", "", StringComparison.Ordinal)
			.Replace("Background", "", StringComparison.Ordinal)
			.Replace("Border", "", StringComparison.Ordinal);
		var levelOrder = level switch
		{
			"Unknown" => 0,
			"Error" => 1,
			"Int0" => 2,
			"Int1" => 3,
			"Int2" => 4,
			"Int3" => 5,
			"Int4" => 6,
			"Int5Lower" => 7,
			"Int5Upper" => 8,
			"Int6Lower" => 9,
			"Int6Upper" => 10,
			"Int7" => 11,
			_ => 99,
		};
		var suffixOrder = normalized.EndsWith("Foreground", StringComparison.Ordinal)
			? 0
			: normalized.EndsWith("Background", StringComparison.Ordinal)
				? 1
				: 2;
		return (isLpgm ? 100 : 0) + levelOrder * 3 + suffixOrder;
	}

	private static string SplitPropertyName(string value)
	{
		if (string.IsNullOrEmpty(value))
			return value;
		var chars = new List<char>(value.Length + 8);
		for (var i = 0; i < value.Length; i++)
		{
			var current = value[i];
			if (i > 0 && char.IsUpper(current))
				chars.Add(' ');
			chars.Add(current);
		}
		return new string([.. chars]);
	}
}
