using KyoshinEewViewer.Core;

namespace KyoshinEewViewer.Tests;

public class SemanticVersionTests
{
	[Theory]
	[InlineData("0.1.1")]
	[InlineData("1.2.7")]
	[InlineData("1.2.10")]
	[InlineData("10.20.30")]
	public void AcceptsMajorMinorPatch(string value)
		=> Assert.True(Utils.IsSemanticVersion(value));

	[Theory]
	[InlineData("")]
	[InlineData("  ")]
	[InlineData("1")]
	[InlineData("1.2")]
	[InlineData("1.2.3.4")]
	[InlineData("v1.2.3")]
	[InlineData("1.2.x")]
	[InlineData("1.2.3-beta")]
	[InlineData("1.2.3 ")]
	[InlineData("01.2.3")]
	public void RejectsNonSemanticValues(string value)
		=> Assert.False(Utils.IsSemanticVersion(value));

	[Fact]
	public void AndroidDisplayVersionIsSemanticVersion()
	{
		var csproj = FindRepoFile(
			Path.Combine("src", "KyoshinEewViewer.Android", "KyoshinEewViewer.Android.csproj"));
		var text = File.ReadAllText(csproj);
		var match = System.Text.RegularExpressions.Regex.Match(
			text,
			"<ApplicationDisplayVersion>\\s*([^<]+?)\\s*</ApplicationDisplayVersion>");
		Assert.True(match.Success, "未在 Android 项目中找到 ApplicationDisplayVersion。");
		var version = match.Groups[1].Value;
		Assert.True(
			Utils.IsSemanticVersion(version),
			$"Android 显示版本号 '{version}' 必须遵循语义化版本规范 MAJOR.MINOR.PATCH。");
	}

	private static string FindRepoFile(string relativePath)
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null)
		{
			var candidate = Path.Combine(dir.FullName, relativePath);
			if (File.Exists(candidate))
				return candidate;
			dir = dir.Parent;
		}

		throw new FileNotFoundException($"无法从测试输出目录定位仓库文件：{relativePath}");
	}
}
