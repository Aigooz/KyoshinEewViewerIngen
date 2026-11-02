using Avalonia.Media;
using KyoshinEewViewer.Core.Models;

namespace KyoshinEewViewer.Tests;

public class WindowThemeTransparencyTests
{
	[Theory]
	[MemberData(nameof(Themes))]
	public void ReplayDockBackgroundIsMoreTransparentThanStandardDock(WindowTheme theme)
	{
		var resources = theme.CreateResourceDictionary();
		var standard = Assert.IsType<Color>(resources["DockBackgroundColor"]);
		var replay = Assert.IsType<Color>(resources["ReplayDockBackgroundColor"]);

		Assert.Equal(standard.R, replay.R);
		Assert.Equal(standard.G, replay.G);
		Assert.Equal(standard.B, replay.B);
		Assert.Equal((byte)Math.Round(standard.A * 0.72), replay.A);
		Assert.True(replay.A < standard.A);
	}

	public static TheoryData<WindowTheme> Themes => new()
	{
		WindowTheme.Dark,
		WindowTheme.Light,
		WindowTheme.Quarog,
	};
}
