using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using System;

namespace KyoshinEewViewer.Android.Controls;

public partial class MobileStartupView : UserControl
{
	private readonly TextBlock? _statusText;
	private readonly ProgressBar? _progressBar;
	private readonly Button? _restartButton;

	public event EventHandler? RestartRequested;

	public MobileStartupView()
	{
		InitializeComponent();
		_statusText = this.FindControl<TextBlock>("StatusText");
		_progressBar = this.FindControl<ProgressBar>("StartupProgress");
		_restartButton = this.FindControl<Button>("RestartButton");
	}

	private void InitializeComponent()
		=> AvaloniaXamlLoader.Load(this);

	public void UpdateStatus(string text)
	{
		if (_statusText != null)
			_statusText.Text = text;
	}

	public void ShowError(string message)
	{
		if (_statusText == null)
			return;
		_statusText.Text = message;
		_statusText.Foreground = Avalonia.Media.Brushes.IndianRed;
	}

	public void ShowRestart(string message)
	{
		if (_statusText == null)
			return;
		_statusText.Text = message;
		_statusText.Foreground = Avalonia.Media.Brushes.IndianRed;
		if (_progressBar != null)
			_progressBar.IsVisible = false;
		if (_restartButton != null)
			_restartButton.IsVisible = true;
	}

	private void Restart_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
		=> RestartRequested?.Invoke(this, EventArgs.Empty);
}
