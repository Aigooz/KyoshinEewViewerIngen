using Avalonia.Controls;
using KyoshinEewViewer.Localization;
using System;

namespace KyoshinEewViewer.Views;
public partial class SetupWizardWindow : Window
{
	public event Action? Continued;

	private int Index { get; set; }
	private UserControl[] Pages { get; } = [
		new KyoshinEewViewer.Views.SetupWizardPages.WelcomePage(),
		new KyoshinEewViewer.Views.SetupWizardPages.SelectThemePage(),
		new KyoshinEewViewer.Views.SetupWizardPages.SelectSeriesPage(),
		new KyoshinEewViewer.Views.SetupWizardPages.DmdataPromotion(),
		new KyoshinEewViewer.Views.SetupWizardPages.EpiloguePage(),
	];

	public SetupWizardWindow()
	{
		InitializeComponent();

		SkipButton.Click += (s, e) => Continued?.Invoke();
		BeforeButton.Click += (s, e) => { Index--; UpdatePage(); };
		NextButton.Click += (s, e) => { Index++; UpdatePage(); };
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
		UpdatePage();
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
		=> UpdateSkipButtonText();

	private void UpdatePage()
	{
		if (Index == 0)
		{
			BeforeButton.IsEnabled = false;
			NextButton.IsEnabled = true;
		}
		else if (Index >= Pages.Length - 1)
		{
			BeforeButton.IsEnabled = true;
			NextButton.IsEnabled = false;
		}
		else
		{
			BeforeButton.IsEnabled = true;
			NextButton.IsEnabled = true;
		}
		UpdateSkipButtonText();
		SkipButtonText.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
		ContentControl.Content = Pages[Index];
		PageGuide.Text = $"{Index + 1}/{Pages.Length}";
	}

	private void UpdateSkipButtonText()
		=> SkipButtonText.Text = LocalizedExtension.Get(Index >= Pages.Length - 1 ? "SetupWizardRun" : "SetupWizardSkipAndRun");

	protected override void OnClosed(EventArgs e)
	{
		LocalizationCulture.LanguageChanged -= OnLanguageChanged;
		base.OnClosed(e);
	}
}
