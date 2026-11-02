using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Controls;

public partial class ShakeDetectedRegionPanel : UserControl
{
	private string _title = string.Empty;

	public ShakeDetectedRegionPanel()
	{
		InitializeComponent();
		_title = GetTitle(Level);
		AttachedToVisualTree += OnAttachedToVisualTree;
		DetachedFromVisualTree += OnDetachedFromVisualTree;
	}

	private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
		=> LocalizationCulture.LanguageChanged += OnLanguageChanged;

	private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
		=> LocalizationCulture.LanguageChanged -= OnLanguageChanged;

	private void OnLanguageChanged(object? sender, System.EventArgs e)
		=> UpdateTitle();

	private void UpdateTitle()
	{
		var oldTitle = _title;
		_title = GetTitle(Level);
		RaisePropertyChanged(TitleProperty, oldTitle, _title);
	}

	public static readonly StyledProperty<ShakeDetectedRegion[]> RegionsProperty =
		AvaloniaProperty.Register<ShakeDetectedRegionPanel, ShakeDetectedRegion[]>(
			nameof(Regions),
			defaultValue: []
		);

	public ShakeDetectedRegion[] Regions
	{
		get => GetValue(RegionsProperty);
		set => SetValue(RegionsProperty, value);
	}

	public static readonly StyledProperty<KyoshinEventLevel> LevelProperty =
		AvaloniaProperty.Register<ShakeDetectedRegionPanel, KyoshinEventLevel>(
			nameof(Level),
			defaultValue: KyoshinEventLevel.Weaker
		);

	public KyoshinEventLevel Level
	{
		get => GetValue(LevelProperty);
		set => SetValue(LevelProperty, value);
	}

	public string Title => _title;

	/// <summary>
	/// KyoshinEventLevel に応じたタイトルを取得
	/// </summary>
	public static string GetTitle(KyoshinEventLevel level)
		=> level switch
		{
			KyoshinEventLevel.Stronger => LocalizedExtension.Get("ShakeLevelTitleStronger"),
			KyoshinEventLevel.Strong => LocalizedExtension.Get("ShakeLevelTitleStrong"),
			KyoshinEventLevel.Medium => LocalizedExtension.Get("ShakeLevelTitleMedium"),
			KyoshinEventLevel.Weak => LocalizedExtension.Get("ShakeLevelTitleWeak"),
			_ => LocalizedExtension.Get("ShakeLevelTitleWeaker"),
		};

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == LevelProperty)
			UpdateTitle();
	}

	private static readonly DirectProperty<ShakeDetectedRegionPanel, string> TitleProperty =
		AvaloniaProperty.RegisterDirect<ShakeDetectedRegionPanel, string>(
			nameof(Title),
			o => o.Title
		);
}
