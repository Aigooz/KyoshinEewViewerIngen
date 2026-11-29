using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using KyoshinEewViewer.Android.ViewModels;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileSetupWizardView : UserControl
{
	public MobileSetupWizardView()
	{
		InitializeComponent();
	}

	private void InitializeComponent()
		=> AvaloniaXamlLoader.Load(this);

	private async void NextOrFinish_Click(object? sender, RoutedEventArgs e)
	{
		if (DataContext is not MobileSetupWizardViewModel wizard)
			return;

		if (wizard.IsLastStep)
			await CompleteSetupAsync(wizard);
		else
			wizard.MoveNext();
	}

	private async void Skip_Click(object? sender, RoutedEventArgs e)
	{
		if (DataContext is MobileSetupWizardViewModel wizard)
			await CompleteSetupAsync(wizard);
	}

	private static async Task CompleteSetupAsync(MobileSetupWizardViewModel wizard)
	{
		var requiresRestart = wizard.HasSeriesSelectionChanged;
		wizard.RequestCompletion();
		await MainActivity.RequestNotificationPermissionAsync();
		if (requiresRestart)
			MainActivity.Current?.RestartApplication();
	}
}
