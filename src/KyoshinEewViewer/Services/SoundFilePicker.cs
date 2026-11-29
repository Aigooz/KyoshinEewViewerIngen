using Avalonia.Platform.Storage;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Services;

internal static class SoundFilePicker
{
	public static async Task<string?> PickAsync()
	{
		if (KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
			return null;

		try
		{
			var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
			{
				Title = LocalizedExtension.Get("SoundFilePickerTitle"),
				FileTypeFilter = [FilePickerFileTypes.All],
				AllowMultiple = false,
			});
			if (files is not { Count: > 0 })
				return null;
			return await GetPlayablePathAsync(files[0]);
		}
		catch (Exception ex)
		{
			AppLog.Default.LogWarning(ex, "The sound file picker failed");
			return null;
		}
	}

	private static async Task<string?> GetPlayablePathAsync(IStorageFile file)
	{
		if (file.TryGetLocalPath() is { } localPath)
			return localPath;

		// Android SAF can expose content:// files without a filesystem path. Keep a
		// private copy so the notification sound remains reachable after selection.
		try
		{
			var directory = Path.Combine(PlatformDirectories.ApplicationData, "sounds");
			Directory.CreateDirectory(directory);
			var extension = Path.GetExtension(file.Name);
			var fileName = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}{extension}";
			var destination = Path.Combine(directory, fileName);
			await using (var source = await file.OpenReadAsync())
			await using (var target = File.Create(destination))
				await source.CopyToAsync(target);
			return destination;
		}
		catch (Exception ex)
		{
			AppLog.Default.LogWarning(ex, "The selected sound file could not be copied into app storage");
			return null;
		}
	}
}
