using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using KyoshinEewViewer.Localization;
using System;

namespace KyoshinEewViewer.Views.SetupWizardPages;
public partial class WelcomePage : UserControl
{
	private bool _useAlternateTitle;

	public WelcomePage()
	{
		InitializeComponent();
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		_useAlternateTitle = new Random().NextDouble() < .05;
		UpdateTitle();
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
		=> UpdateTitle();

	private void UpdateTitle()
		=> TitleText.Text = LocalizedExtension.Get(_useAlternateTitle ? "SetupWizardWelcomePageTitleAlt" : "SetupWizardWelcomePageTitle");

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		LocalizationCulture.LanguageChanged -= OnLanguageChanged;
		base.OnDetachedFromVisualTree(e);
	}
}
