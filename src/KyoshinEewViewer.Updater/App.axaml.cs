using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using KyoshinEewViewer.Core.Models;
using System;
using System.IO;
using System.Text.Json;

namespace KyoshinEewViewer.Updater;

public class App : Application
{
	public override void Initialize() => AvaloniaXamlLoader.Load(this);

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			try
			{
				var config = JsonSerializer.Deserialize<KyoshinEewViewerConfiguration>(File.ReadAllText(Path.Combine("../", "config.json")));
				UpdaterStrings.SetLanguage(config?.Language);
			}
			catch (Exception)
			{
				UpdaterStrings.SetLanguage(null);
			}

			desktop.MainWindow = new MainWindow();
		}

		base.OnFrameworkInitializationCompleted();
	}
}
