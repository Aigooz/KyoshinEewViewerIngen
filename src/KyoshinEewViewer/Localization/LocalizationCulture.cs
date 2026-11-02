using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace KyoshinEewViewer.Localization;

public static class LocalizationCulture
{
	public static void SetLanguage(string language)
	{
		var culture = language == "zh-Hans"
			? CultureInfo.GetCultureInfo("zh-Hans")
			: CultureInfo.GetCultureInfo("ja-JP");

		void ApplyLanguage()
		{
			CultureInfo.CurrentUICulture = culture;
			CultureInfo.CurrentCulture = culture;
			CultureInfo.DefaultThreadCurrentUICulture = culture;
			CultureInfo.DefaultThreadCurrentCulture = culture;
			Properties.Resources.Culture = culture;
			if (Application.Current is { } application)
				application.Resources["MainFont"] = language == "zh-Hans" && RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
					? new FontFamily("HarmonyOS Sans SC")
					: new FontFamily("avares://KyoshinEewViewer.Core/Assets/Fonts/NotoSansJP/#Noto Sans JP");
			LocalizedExtension.RefreshValues();
			LanguageChanged?.Invoke(null, System.EventArgs.Empty);
			RefreshBindings();
		}

		if (Dispatcher.UIThread.CheckAccess())
			ApplyLanguage();
		else
			Dispatcher.UIThread.Post(ApplyLanguage);
	}

	public static event System.EventHandler? LanguageChanged;

	private static void RefreshBindings()
	{
		if (Application.Current?.ApplicationLifetime is not { } lifetime)
			return;

		if (lifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			foreach (var window in desktop.Windows.ToArray())
				RefreshTextBindings(window);
		}
		else if (lifetime is ISingleViewApplicationLifetime singleView && singleView.MainView is Control mainView)
			RefreshTextBindings(mainView);
	}

	internal static void RefreshTextBindings(Control root)
	{
		RefreshTextBindingsForControl(root);
		foreach (var control in root.GetVisualDescendants().OfType<Control>())
			RefreshTextBindingsForControl(control);
	}

	private static void RefreshTextBindingsForControl(Control control)
	{
		if (control is not TextBlock textBlock)
			return;

		BindingOperations.GetBindingExpressionBase(textBlock, TextBlock.TextProperty)?.UpdateTarget();
		if (textBlock.Inlines is { } inlines)
			foreach (var inline in inlines)
				RefreshInlineTextBindings(inline);
	}

	private static void RefreshInlineTextBindings(Inline inline)
	{
		if (inline is Run run)
			BindingOperations.GetBindingExpressionBase(run, Run.TextProperty)?.UpdateTarget();

		if (inline is Span span)
			foreach (var child in span.Inlines)
				RefreshInlineTextBindings(child);
	}
}
