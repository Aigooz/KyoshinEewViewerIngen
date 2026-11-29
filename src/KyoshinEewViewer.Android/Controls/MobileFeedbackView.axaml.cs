using Avalonia.Controls;
using Avalonia.Interactivity;
namespace KyoshinEewViewer.Android.Controls;

public partial class MobileFeedbackView : UserControl
{
	public MobileFeedbackView()
		=> InitializeComponent();

	private void Close_Click(object? sender, RoutedEventArgs e)
		=> App.MobileViewModel?.CloseMobileSpecificPages();
}
