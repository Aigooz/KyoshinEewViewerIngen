using Avalonia.Controls;
using Avalonia.Interactivity;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileThemeEditorView : UserControl
{
	public MobileThemeEditorView()
		=> InitializeComponent();

	private void Close_Click(object? sender, RoutedEventArgs e)
		=> App.MobileViewModel?.CloseThemeEditors();
}
