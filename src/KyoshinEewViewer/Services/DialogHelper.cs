using FluentAvalonia.UI.Controls;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services;

public static class DialogHelper
{
	/// <summary>
	/// 確認ダイアログを表示します
	/// </summary>
	/// <param name="title">ダイアログのタイトル</param>
	/// <param name="message">確認メッセージ</param>
	/// <returns>「はい」が選択された場合true、それ以外はfalse</returns>
	public static async Task<bool> ShowSettingWindowConfirmationDialogAsync(string title, string message)
	{
		var windowService = ServiceLocator.Current.GetService<ISubWindowsService>();
		if (windowService == null)
			return false;

		var dialog = new FAContentDialog()
		{
			Title = title,
			Content = message,
			PrimaryButtonText = LocalizedExtension.Get("DialogYes"),
			SecondaryButtonText = LocalizedExtension.Get("DialogNo"),
			DefaultButton = FAContentDialogButton.Secondary
		};

		// Android has no desktop SettingWindow. A top-level fallback keeps confirmation
		// workflows usable in the single-view shell.
		var result = windowService.SettingWindow is { } settingWindow
			? await dialog.ShowAsync(settingWindow)
			: await dialog.ShowAsync();
		return result == FAContentDialogResult.Primary;
	}
}
