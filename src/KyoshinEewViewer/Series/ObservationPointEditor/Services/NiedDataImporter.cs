using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Series.ObservationPointEditor.Models;
using KyoshinMonitorLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Series.ObservationPointEditor.Services;

/// <summary>
/// NIED観測点データのインポートを行うサービス
/// </summary>
public static class NiedDataImporter
{
	/// <summary>
	/// ローカルファイルからNIEDデータをインポートする（ディレクトリ選択）
	/// </summary>
	public static async Task<(int addedCount, int updateCount, int errorCount)?> ImportFromLocalFiles(
		ObservationPointEditorModel model, 
		TopLevel parent)
	{
		var storageProvider = parent.StorageProvider;
		if (!OperatingSystem.IsAndroid())
		{
			var folderPicker = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
			{
				Title = LocalizedExtension.Get("ObservationEditorNiedFolderTitle"),
				AllowMultiple = false
			});

			if (folderPicker is not { Count: > 0 })
				return null; // キャンセルされた

			var selectedFolder = folderPicker[0].TryGetLocalPath()
				?? throw new NotSupportedException("The selected NIED folder does not expose a local filesystem path.");
			return ImportFromDirectory(selectedFolder, model);
		}

		// Android SAF folder listings are not exposed consistently by every provider.
		// Let mobile users select the two known NIED CSVs directly instead.
		var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			Title = LocalizedExtension.Get("ObservationEditorNiedFolderTitle"),
			FileTypeFilter = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
			AllowMultiple = true,
		});
		if (files is not { Count: > 0 })
			return null;

		return await ImportFromFiles(files, model);
	}

	/// <summary>
	/// Retains the desktop-facing Window overload while SAF callers use TopLevel.
	/// </summary>
	public static Task<(int addedCount, int updateCount, int errorCount)?> ImportFromLocalFiles(
		ObservationPointEditorModel model,
		Window parent)
		=> ImportFromLocalFiles(model, (TopLevel)parent);

	/// <summary>
	/// Android SAF の content URI から NIED データをインポートする
	/// </summary>
	public static async Task<(int addedCount, int updateCount, int errorCount)> ImportFromFiles(
		IReadOnlyList<IStorageFile> files,
		ObservationPointEditorModel model)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		var encoding = Encoding.GetEncoding("Shift-JIS");
		var kikNet = files.FirstOrDefault(file =>
			string.Equals(Path.GetFileName(file.Name), "sitepub_kik_sj.csv", StringComparison.OrdinalIgnoreCase));
		var kNet = files.FirstOrDefault(file =>
			string.Equals(Path.GetFileName(file.Name), "sitepub_knet_sj.csv", StringComparison.OrdinalIgnoreCase));

		// Some providers expose temporary download names instead of the original
		// NIED filenames. If only one canonical name is visible, use the other
		// selected file instead of reporting a missing file despite a valid pair.
		if (kikNet == null && kNet == null && files.Count >= 1)
			kikNet = files[0];
		if (kNet == null && files.Count >= 2)
			kNet = files.FirstOrDefault(file => !ReferenceEquals(file, kikNet));
		if (kikNet == null && files.Count >= 2)
			kikNet = files.FirstOrDefault(file => !ReferenceEquals(file, kNet));
		if (kikNet == null)
			throw new FileNotFoundException(string.Format(
				LocalizedExtension.Get("ObservationEditorMissingKikNetFile"),
				"sitepub_kik_sj.csv"));
		if (kNet == null)
			throw new FileNotFoundException(string.Format(
				LocalizedExtension.Get("ObservationEditorMissingKNetFile"),
				"sitepub_knet_sj.csv"));

		async Task<(int addedCount, int updateCount, int errorCount)> ImportAsync(
			IStorageFile file,
			ObservationPointType type)
		{
			await using var stream = await file.OpenReadAsync();
			using var reader = new StreamReader(
				stream,
				encoding,
				detectEncodingFromByteOrderMarks: true,
				bufferSize: 1024,
				leaveOpen: true);
			return ImportCsvData(reader, type, model);
		}

		var (kikAdded, kikUpdated, kikErrors) = await ImportAsync(kikNet, ObservationPointType.KiK_net);
		var (knetAdded, knetUpdated, knetErrors) = await ImportAsync(kNet, ObservationPointType.K_NET);
		return (kikAdded + knetAdded, kikUpdated + knetUpdated, kikErrors + knetErrors);
	}

	/// <summary>
	/// 指定されたディレクトリからNIEDデータをインポートする
	/// </summary>
	public static (int addedCount, int updateCount, int errorCount) ImportFromDirectory(
		string directoryPath, 
		ObservationPointEditorModel model)
	{
		// Shift-JISエンコーディングプロバイダーを登録
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		
		var kikNetPath = Path.Combine(directoryPath, "sitepub_kik_sj.csv");
		var kNetPath = Path.Combine(directoryPath, "sitepub_knet_sj.csv");

		if (!File.Exists(kikNetPath))
			throw new FileNotFoundException(string.Format(LocalizedExtension.Get("ObservationEditorMissingKikNetFile"), kikNetPath));
		if (!File.Exists(kNetPath))
			throw new FileNotFoundException(string.Format(LocalizedExtension.Get("ObservationEditorMissingKNetFile"), kNetPath));

		var addedCount = 0;
		var updateCount = 0;
		var errorCount = 0;

		// KiK-netデータのインポート
		using (var reader = new StreamReader(kikNetPath, Encoding.GetEncoding("Shift-JIS")))
		{
			var (added, updated, errors) = ImportCsvData(reader, ObservationPointType.KiK_net, model);
			addedCount += added;
			updateCount += updated;
			errorCount += errors;
		}

		// K-NETデータのインポート
		using (var reader = new StreamReader(kNetPath, Encoding.GetEncoding("Shift-JIS")))
		{
			var (added, updated, errors) = ImportCsvData(reader, ObservationPointType.K_NET, model);
			addedCount += added;
			updateCount += updated;
			errorCount += errors;
		}

		return (addedCount, updateCount, errorCount);
	}


	/// <summary>
	/// CSVデータをインポートする
	/// </summary>
	private static (int addedCount, int updateCount, int errorCount) ImportCsvData(
		TextReader reader,
		ObservationPointType type,
		ObservationPointEditorModel model)
	{
		var addedCount = 0;
		var updateCount = 0;
		var errorCount = 0;
		string? line;

		while ((line = reader.ReadLine()) != null)
		{
			try
			{
				var strings = line.Split(',');
				if (strings.Length < 12)
					continue;

				// 既存の観測点を検索
				var existingPoint = model.ObservationPoints.FirstOrDefault(p =>
					p.Type == type &&
					p.Code == strings[0]);

				if (existingPoint != null)
				{
					// 既存データの更新
					existingPoint.IsSuspended = strings[11] == "suspension";
					existingPoint.Name = strings[1];
					existingPoint.Region = strings[7];
					existingPoint.Location = new KyoshinMonitorLib.Location(
						float.Parse(strings[3]),
						float.Parse(strings[4])
					);
					updateCount++;
				}
				else
				{
					// 新規追加
					var newPoint = new CommonObservationPoint
					{
						Type = type,
						Code = strings[0],
						IsSuspended = strings[11] == "suspension",
						Name = strings[1],
						Region = strings[7],
						Location = new KyoshinMonitorLib.Location(
							float.Parse(strings[3]), float.Parse(strings[4])),
					};
					model.AddObservationPoint(newPoint);
					addedCount++;
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"CSVパースエラー: {ex.Message}");
				errorCount++;
			}
		}

		return (addedCount, updateCount, errorCount);
	}

	/// <summary>
	/// インポート確認ダイアログを表示する
	/// </summary>
	public static async Task<bool> ShowImportConfirmationDialog(TopLevel parent)
	{
		var dialog = new FAContentDialog
		{
			Title = LocalizedExtension.Get("ObservationEditorNiedImportTitle"),
			Content = LocalizedExtension.Get("ObservationEditorNiedImportConfirm"),
			PrimaryButtonText = LocalizedExtension.Get("ObservationEditorContinue"),
			SecondaryButtonText = LocalizedExtension.Get("ObservationEditorCancel"),
			DefaultButton = FAContentDialogButton.Secondary
		};

		return await dialog.ShowAsync(parent) == FAContentDialogResult.Primary;
	}

	public static Task<bool> ShowImportConfirmationDialog(Window parent)
		=> ShowImportConfirmationDialog((TopLevel)parent);


	/// <summary>
	/// インポート結果ダイアログを表示する
	/// </summary>
	public static async Task ShowImportResultDialog(TopLevel parent, int addedCount, int updateCount, int errorCount) =>
		await new FAContentDialog
		{
			Title = LocalizedExtension.Get("ObservationEditorImportComplete"),
			Content = string.Format(LocalizedExtension.Get("ObservationEditorImportReportFormat"), addedCount, updateCount, errorCount),
			CloseButtonText = LocalizedExtension.Get("DialogOk")
		}.ShowAsync(parent);

	public static Task ShowImportResultDialog(
		Window parent,
		int addedCount,
		int updateCount,
		int errorCount)
		=> ShowImportResultDialog((TopLevel)parent, addedCount, updateCount, errorCount);
}
