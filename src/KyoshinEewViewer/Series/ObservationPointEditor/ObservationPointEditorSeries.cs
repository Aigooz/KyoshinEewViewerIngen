using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using Avalonia;
using Avalonia.Platform.Storage;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.ObservationPointEditor.Controls;
using KyoshinEewViewer.Series.ObservationPointEditor.Layers;
using KyoshinEewViewer.Series.ObservationPointEditor.Models;
using KyoshinEewViewer.Series.ObservationPointEditor.Services;
using KyoshinEewViewer.Series.ObservationPointEditor.View;
using KyoshinEewViewer.Series.ObservationPointEditor.ViewModels;
using R3;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Avalonia.Threading;

namespace KyoshinEewViewer.Series.ObservationPointEditor;

public class ObservationPointEditorSeries : SeriesBase
{
	public static SeriesMeta MetaData { get; } = new(
		typeof(ObservationPointEditorSeries),
		"observation-point-editor",
		LocalizedExtension.Get("ObservationEditorSeriesTitle"),
		new FAFontIconSource { Glyph = "\xf044", FontFamily = new(Utils.IconFontName) },
		false,
		LocalizedExtension.Get("ObservationEditorSeriesDescription")
	);

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
		PropertyNameCaseInsensitive = true,
		Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
		Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
		WriteIndented = true
	};

	private KyoshinEewViewerConfiguration Config { get; }
	private ObservationPointsUpdateService ObservationPointsUpdateService { get; }
	private ILogger<ObservationPointEditorSeries> Logger { get; }
	private bool _suspendMapObservationPointSync;
	public ObservationPointEditorModel Model { get; }
	public KyoshinImageMapViewModel MapViewModel { get; }
	public ObservationPointEditorLayer EditorLayer { get; }

	private ObservationPointEditorView? _control;
	public override Control DisplayControl => _control ?? throw new InvalidOperationException("初期化前にコントロールが呼ばれています");

	public override ISettingPage[] SettingPages => [];

	public ObservationPointEditorSeries(
		KyoshinEewViewerConfiguration config,
		ObservationPointsUpdateService observationPointsUpdateService,
		ILogger<ObservationPointEditorSeries> logger) : base(MetaData)
	{
		Config = config;
		ObservationPointsUpdateService = observationPointsUpdateService;
		Logger = logger;
		Model = new ObservationPointEditorModel();
		MapViewModel = new KyoshinImageMapViewModel();
		EditorLayer = new ObservationPointEditorLayer(Model);

		// MapDisplayParameterにレイヤーを設定
		MapDisplayParameter = new MapDisplayParameter
		{
			OverlayLayers = [EditorLayer],
			Padding = new Thickness(0, 0, 0, 0)
		};

		// モデルのフィルター変更監視を設定
		Model.ObservePropertyChanged(x => x.SearchText).Subscribe(_ => Model.ApplyFilter());
		Model.ObservePropertyChanged(x => x.ShowKiKNet).Subscribe(_ => Model.ApplyFilter());
		Model.ObservePropertyChanged(x => x.ShowKNet).Subscribe(_ => Model.ApplyFilter());
		Model.ObservePropertyChanged(x => x.ShowSuspended).Subscribe(_ => Model.ApplyFilter());

		// 選択観測点の変更を監視してメイン地図をナビゲート
		Model.ObservePropertyChanged(x => x.SelectedObservationPoint)
			.Subscribe(point =>
			{
				if (point == null || point.Location == null)
				{
					// 選択が解除された場合はナビゲーションリクエストをクリア
					MapNavigationRequest = null;
					return;
				}

				const double margin = 0.1;
				var centerLat = point.Location.Latitude;
				var centerLng = point.Location.Longitude;

				var bound = new Rect(
					centerLat - margin, centerLng - margin,
					margin * 2, margin * 2
				);
				var mustBound = new Rect(
					centerLat - margin, centerLng - margin,
					margin * 0.1, margin * 0.1
				);

				MapNavigationRequest = new(bound, mustBound);
			});

		// ModelとMapViewModelのバインディング設定
		SetupModelBindings();

		// LeftBottomRectの変更を監視してMapPaddingを更新
		MapViewModel.ObservePropertyChanged(x => x.LeftBottomRect)
			.Subscribe(rect =>
			{
				// 左下パネルの幅と高さを取得してMapPaddingに設定
				var leftPadding = rect.Width > 0 ? rect.Width + 10 : 0; // 10はマージン
				var bottomPadding = rect.Height > 0 ? rect.Height + 10 : 0; // 10はマージン
				MapDisplayParameter = MapDisplayParameter with
				{
					Padding = new Thickness(leftPadding, 0, 0, bottomPadding)
				};
			});

		_ = LoadDefaultObservationPointsAsync();
	}

	public override void RecreateDisplayControl()
	{
		_control = new ObservationPointEditorView { DataContext = this };
		SetupEventHandlers();
	}

	#region バインディング設定

	/// <summary>
	/// ModelとMapViewModelのバインディングを設定する
	/// </summary>
	private void SetupModelBindings()
	{
		// ObservableCollection → Array の変換バインディング
		Model.FilteredObservationPoints.CollectionChanged += (sender, e)
		=>
		{
			if (!_suspendMapObservationPointSync)
				MapViewModel.ObservationPoints = Model.FilteredObservationPoints.ToArray();
		};

		// 初期値の設定
		MapViewModel.ObservationPoints = [];

		// 選択状態の双方向バインディング
		Model.ObservePropertyChanged(x => x.SelectedObservationPoint)
			.Subscribe(x => MapViewModel.SelectedObservationPoint = x);

		// MapViewModelからModelへの選択状態同期
		MapViewModel.ObservePropertyChanged(x => x.SelectedObservationPoint)
			.Where(x => x != Model.SelectedObservationPoint)
			.Subscribe(x => Model.SelectedObservationPoint = x);
	}

	private async Task LoadDefaultObservationPointsAsync()
	{
		try
		{
			var points = await ObservationPointsUpdateService.GetObservationPointsAsync();
			var commonPoints = points.Select(point => new CommonObservationPoint
			{
				Type = point.Type,
				Code = point.Code,
				Name = point.Name,
				Region = point.Region,
				SubRegion = point.SubRegion,
				IsSuspended = point.IsSuspended,
				Location = point.Location,
				Point = point.Point,
			}).ToArray();

			await Dispatcher.UIThread.InvokeAsync(() =>
			{
				// An explicit file load or edit takes precedence over a late default-data load.
				if (Model.ObservationPoints.Count != 0 || Model.CurrentFilePath != null || Model.IsModified)
					return;

				_suspendMapObservationPointSync = true;
				try
				{
					Model.SetObservationPoints(commonPoints);
				}
				finally
				{
					_suspendMapObservationPointSync = false;
				}
				MapViewModel.ObservationPoints = Model.FilteredObservationPoints.ToArray();
				Logger.LogInformation("観測点編集データを読み込みました: {Count}件", commonPoints.Length);
			});
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "観測点編集データの読み込みに失敗しました");
		}
	}

	/// <summary>
	/// イベントハンドラーを設定する
	/// </summary>
	private void SetupEventHandlers() => MapViewModel.ObservationPointMoved += OnObservationPointMoved;


	/// <summary>
	/// 観測点移動イベントハンドラー
	/// </summary>
	private void OnObservationPointMoved(object? sender, ObservationPointMovedEventArgs e)
	{
		// 変更履歴を記録
		var oldPoint = e.CommonObservationPoint.Point;
		var newPoint = e.NewPosition;

		// 観測点の位置を更新
		// 注意: ここでは画像上のピクセル座標を直接Point2として設定しています
		// 実際のCenter/Offset計算は保存時に行われます
		e.CommonObservationPoint.Point = newPoint;
		Model.UpdateObservationPoint();

		// Undo履歴に追加
		Model.RecordChange(e.CommonObservationPoint, oldPoint, newPoint);
	}

	/// <summary>
	/// 最後の変更をUndoする
	/// </summary>
	public void UndoLastChange() => Model.Undo();

	/// <summary>
	/// 最後にUndoした変更をRedoする
	/// </summary>
	public void RedoLastChange() => Model.Redo();


	#endregion

	#region ファイル操作メソッド

	/// <summary>
	/// JSONファイルを開く
	/// </summary>
	public async void OpenFile()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
				throw new InvalidOperationException("No active window is available.");

			var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
			{
				Title = LocalizedExtension.Get("ObservationEditorFileOpenTitle"),
				FileTypeFilter = [
					new("JSON") { Patterns = ["*.json"] },
					new(LocalizedExtension.Get("ObservationEditorAllFiles")) { Patterns = ["*"] }
				],
				AllowMultiple = false,
			});

			if (files?.Count > 0)
				await LoadFromFile(files[0]);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorFileLoadErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorFileLoadError"), ex.Message));
		}
	}

	public async Task SaveKmopFile()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
				throw new InvalidOperationException("No active window is available.");

			var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions()
			{
				Title = LocalizedExtension.Get("ObservationEditorKmopSaveTitle"),
				FileTypeChoices = [
					new("KMOP") { Patterns = ["*.kmop"] }
				],
				DefaultExtension = "kmop"
			});

			if (file == null)
				return;
			
			var dialog = new FAContentDialog
			{
				Title = LocalizedExtension.Get("ObservationEditorKmopVersionPrompt"),
				Content = new TextBox(),
				PrimaryButtonText = LocalizedExtension.Get("DialogOk"),
				SecondaryButtonText = LocalizedExtension.Get("ObservationEditorCancel"),
				DefaultButton = FAContentDialogButton.Primary
			};

			var result = await ShowDialogAsync(dialog, topLevel);

			if (result != FAContentDialogResult.Primary || dialog.Content is not TextBox textBox)
				return;

			await using var outputStream = await file.OpenWriteAsync();

			// KMOP writing seeks back to the beginning for its header. Buffer the file
			// so Android SAF providers that return a non-seekable stream still work.
			using var buffer = new MemoryStream();
			var writer = new ObservationPointsFileReader(buffer);
			await writer.WriteHeader(new ObservationPointsFileHeader()
			{
				Version = 0,
				PackedAt = DateTime.Now,
				Source = "KyoshinEewViewer for ingen",
				DataVersion = textBox.Text ?? "",
				CompressionMode = ObservationPointsCompressionMode.MessagePackCSharpLz4BlockArray,
			});
			await writer.WriteData(Model.ObservationPoints.Select(p => p.ToV2()).ToArray(),
				ObservationPointsCompressionMode.MessagePackCSharpLz4BlockArray);
			buffer.Position = 0;
			await buffer.CopyToAsync(outputStream);
			await outputStream.FlushAsync();
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorFileSaveErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorFileSaveError"), ex.Message));
		}
	}

	/// <summary>
	/// JSONファイルに保存
	/// </summary>
	public async Task SaveFile()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
				throw new InvalidOperationException("No active window is available.");

			var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions()
			{
				Title = LocalizedExtension.Get("ObservationEditorFileSaveTitle"),
				FileTypeChoices = [
					new("JSON") { Patterns = ["*.json"] }
				],
				DefaultExtension = "json"
			});
			if (file == null)
				return;

			await SaveToFile(file);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorFileSaveErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorFileSaveError"), ex.Message));
		}
	}

	/// <summary>
	/// JSONファイルから観測点データを読み込む
	/// </summary>
	private async Task LoadFromFile(IStorageFile file)
	{
		// CommonObservationPointとしてJSONを読み込む
		await using var stream = await file.OpenReadAsync();
		var commonPoints = await JsonSerializer.DeserializeAsync<CommonObservationPoint[]>(stream, JsonOptions)
			?? throw new InvalidOperationException(LocalizedExtension.Get("ObservationEditorJsonLoadError"));

		Model.SetObservationPoints(commonPoints);
		Model.CurrentFilePath = file.TryGetLocalPath() ?? file.Name;
	}

	/// <summary>
	/// 観測点データをJSONファイルに保存する
	/// </summary>
	private async Task SaveToFile(IStorageFile file)
	{
		// JSONとして保存
		var json = JsonSerializer.Serialize(Model.ObservationPoints.ToArray(), JsonOptions);
		await using var stream = await file.OpenWriteAsync();
		if (stream.CanSeek)
			stream.SetLength(0);
		var bytes = Encoding.UTF8.GetBytes(json);
		await stream.WriteAsync(bytes);
		await stream.FlushAsync();

		Model.CurrentFilePath = file.TryGetLocalPath() ?? file.Name;
		Model.IsModified = false;
	}

	/// <summary>
	/// エラーダイアログを表示する
	/// </summary>
	private async Task ShowErrorDialog(string title, string message)
	{
		var dialog = new FAContentDialog
		{
			Title = title,
			Content = message,
			CloseButtonText = LocalizedExtension.Get("DialogOk")
		};
		if (KyoshinEewViewerApp.TopLevelControl is not { } topLevel)
		{
			Logger.LogWarning("Could not display observation-point-editor dialog because no TopLevel is available: {Message}", message);
			return;
		}
		await ShowDialogAsync(dialog, topLevel);
	}

	private static async Task<FAContentDialogResult> ShowDialogAsync(
		FAContentDialog dialog,
		TopLevel? topLevel = null)
	{
		topLevel ??= KyoshinEewViewerApp.TopLevelControl;
		return topLevel is null ? await dialog.ShowAsync() : await dialog.ShowAsync(topLevel);
	}

	#endregion

	#region 編集メソッド

	public void AddObservationPoint()
	{
		var newPoint = Model.CreateNewObservationPoint();
		Model.AddObservationPoint(newPoint);
		Model.SelectedObservationPoint = newPoint;
	}

	public void RemoveObservationPoint()
	{
		if (Model.SelectedObservationPoint != null)
		{
			Model.RemoveObservationPoint(Model.SelectedObservationPoint);
		}
	}

	/// <summary>
	/// 重複観測点を統合する
	/// </summary>
	public async void ConsolidateDuplicateObservationPoints()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } tlc)
				throw new InvalidOperationException("No active window is available.");

			// 確認ダイアログを表示
			var dialog = new FAContentDialog
			{
				Title = LocalizedExtension.Get("ObservationEditorDuplicateTitle"),
				Content = LocalizedExtension.Get("ObservationEditorDuplicateConfirm"),
				PrimaryButtonText = LocalizedExtension.Get("ObservationEditorMerge"),
				SecondaryButtonText = LocalizedExtension.Get("ObservationEditorCancel"),
				DefaultButton = FAContentDialogButton.Secondary
			};
			var confirmResult = await ShowDialogAsync(dialog, tlc);

			if (confirmResult != FAContentDialogResult.Primary)
				return;

			// 統合処理を実行
			var result = Model.ConsolidateDuplicateObservationPoints();

			// 結果を表示
			await ShowConsolidationResultDialog(tlc, result);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorDuplicateErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorDuplicateError"), ex.Message));
		}
	}

	/// <summary>
	/// 統合結果ダイアログを表示する
	/// </summary>
	private static async Task ShowConsolidationResultDialog(TopLevel parentWindow, DuplicateConsolidationResult result)
	{
		string content;
		string title;

		if (!result.HasDuplicates)
		{
			title = LocalizedExtension.Get("ObservationEditorMergeComplete");
			content = LocalizedExtension.Get("ObservationEditorNoDuplicates");
		}
		else
		{
			title = LocalizedExtension.Get("ObservationEditorMergeComplete");
			var summary = string.Format(LocalizedExtension.Get("ObservationEditorMergeSummaryFormat"), result.GroupCount, result.RemovedCount);

			var details = LocalizedExtension.Get("ObservationEditorMergeDetails");
			foreach (var point in result.ConsolidatedPoints.Take(10)) // 最初の10件のみ表示
				details += string.Format(LocalizedExtension.Get("ObservationEditorMergeDetailFormat"), point.Code, point.Name, point.Reason);

			if (result.ConsolidatedPoints.Count > 10)
				details += string.Format(LocalizedExtension.Get("ObservationEditorOtherCountFormat"), result.ConsolidatedPoints.Count - 10);

			content = summary + details;
		}

		await ShowDialogAsync(new FAContentDialog
		{
			Title = title,
			Content = content,
			CloseButtonText = LocalizedExtension.Get("DialogOk")
		}, parentWindow);
	}

	#endregion

	#region NIEDデータインポート

	/// <summary>
	/// NIED観測点データをインポートする
	/// </summary>
	public async Task ImportFromNied()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } tlc)
				throw new InvalidOperationException("No active window is available.");

			// 確認ダイアログを表示
			if (!await NiedDataImporter.ShowImportConfirmationDialog(tlc))
				return;

			// ディレクトリ選択とインポート
			var result = await NiedDataImporter.ImportFromLocalFiles(Model, tlc);
			if (result == null)
				return; // キャンセルされた

			var (addedCount, updateCount, errorCount) = result.Value;

			// 結果を表示
			await NiedDataImporter.ShowImportResultDialog(tlc, addedCount, updateCount, errorCount);
		}
		catch (FileNotFoundException ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorImportErrorTitle"), ex.Message);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorImportErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorImportError"), ex.Message));
		}
	}

	#endregion

	#region 未割当ピクセル検出

	/// <summary>
	/// 未割当ピクセルを検出する
	/// </summary>
	public async Task DetectUnassignedPixels()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } tlc)
				throw new InvalidOperationException("No active window is available.");

			// 強震モニタ画像が読み込まれているか確認
			if (MapViewModel.KyoshinImage == null)
			{
				await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorUnassignedErrorTitle"), LocalizedExtension.Get("ObservationEditorImageNotLoaded"));
				return;
			}

			var image = MapViewModel.KyoshinImage;
			var observationPoints = Model.FilteredObservationPoints.ToArray();

			// 各観測点の3x3範囲を記録
			var assignedPixels = new HashSet<(int x, int y)>();
			foreach (var point in observationPoints)
			{
				if (point.Point?.Center == null) continue;

				var centerX = (int)point.Point.Center.X;
				var centerY = (int)point.Point.Center.Y;

				// 3x3範囲を追加
				for (int dy = -1; dy <= 1; dy++)
				{
					for (int dx = -1; dx <= 1; dx++)
					{
						var x = centerX + dx;
						var y = centerY + dy;
						if (x >= 0 && x < image.Width && y >= 0 && y < image.Height)
						{
							assignedPixels.Add((x, y));
						}
					}
				}
			}

			// 未割当ピクセルを検出
			var unassignedPixels = new List<(int x, int y)>();
			for (int y = 0; y < image.Height; y++)
			{
				for (int x = 0; x < image.Width; x++)
				{
					// 既に割り当てられているピクセルはスキップ
					if (assignedPixels.Contains((x, y))) continue;

					var pixel = image.GetPixel(x, y);

					// 黒 (RGB=0,0,0) と透過 (Alpha=0) を除外
					if ((pixel.Red == 0 && pixel.Green == 0 && pixel.Blue == 0) || pixel.Alpha == 0)
						continue;

					unassignedPixels.Add((x, y));
				}
			}

			// 1件目の未割当ピクセルに最も近い観測点を探す
			CommonObservationPoint? nearestPoint = null;
			if (unassignedPixels.Count > 0 && observationPoints.Length > 0)
			{
				// 1件目の未割当ピクセルの座標を取得
				var (x, y) = unassignedPixels[0];

				// 最も近い観測点を探す
				nearestPoint = observationPoints
					.Where(p => p.Point?.Center != null)
					.OrderBy(p =>
					{
						var dx = p.Point!.Center.X - x;
						var dy = p.Point.Center.Y - y;
						return Math.Sqrt(dx * dx + dy * dy);
					})
					.FirstOrDefault();

				// 観測点を選択状態にする
				if (nearestPoint != null)
				{
					Model.SelectedObservationPoint = nearestPoint;
				}
			}

			// 結果をダイアログで表示
			await ShowUnassignedPixelsResultDialog(tlc, unassignedPixels.Count, nearestPoint);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorUnassignedErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorUnassignedDuringError"), ex.Message));
		}
	}

	/// <summary>
	/// 未割当ピクセル検出結果ダイアログを表示する
	/// </summary>
	private static async Task ShowUnassignedPixelsResultDialog(TopLevel parentWindow, int pixelCount, CommonObservationPoint? nearestPoint)
	{
		string title = LocalizedExtension.Get("ObservationEditorUnassignedResultTitle");
		string content;

		if (pixelCount == 0)
		{
			content = LocalizedExtension.Get("ObservationEditorNoUnassigned");
		}
		else
		{
			content = string.Format(LocalizedExtension.Get("ObservationEditorUnassignedCountFormat"), pixelCount);

			if (nearestPoint != null)
			{
				content += LocalizedExtension.Get("ObservationEditorNearestPoint");
				content += string.Format(LocalizedExtension.Get("ObservationEditorPointCodeFormat"), nearestPoint.Code);
				content += string.Format(LocalizedExtension.Get("ObservationEditorPointNameFormat"), nearestPoint.Name);
				content += string.Format(LocalizedExtension.Get("ObservationEditorPointTypeFormat"), nearestPoint.Type);
				content += string.Format(LocalizedExtension.Get("ObservationEditorPointRegionFormat"), nearestPoint.Region);
			}
		}

		await ShowDialogAsync(new FAContentDialog
		{
			Title = title,
			Content = content,
			CloseButtonText = LocalizedExtension.Get("DialogOk")
		}, parentWindow);
	}

	#endregion

	#region 透明ピクセル観測点検出

	/// <summary>
	/// 読み取り位置は有効だが、3x3範囲内に透明ピクセルが存在する観測点を検出する
	/// </summary>
	public async Task DetectTransparentPixelObservationPoints()
	{
		try
		{
			if (KyoshinEewViewerApp.TopLevelControl is not { } tlc)
				throw new InvalidOperationException("No active window is available.");

			if (MapViewModel.KyoshinImage == null)
			{
				await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorTransparentErrorTitle"), LocalizedExtension.Get("ObservationEditorImageNotLoaded"));
				return;
			}

			var image = MapViewModel.KyoshinImage;
			var observationPoints = Model.ObservationPoints.ToArray();

			var transparentPixelPoints = new List<(CommonObservationPoint Point, int TransparentCount)>();

			foreach (var point in observationPoints)
			{
				if (point.Point?.Center == null) continue;

				// 読み取り位置 (Center + Offset) が透明な場合はスキップ
				var actualX = (int)(point.Point.Center.X + point.Point.Offset.X);
				var actualY = (int)(point.Point.Center.Y + point.Point.Offset.Y);
				if (actualX < 0 || actualX >= image.Width || actualY < 0 || actualY >= image.Height)
					continue;

				var actualPixel = image.GetPixel(actualX, actualY);
				if (actualPixel.Alpha == 0)
					continue;

				// 3x3範囲の透明ピクセル数をカウント
				var centerX = (int)point.Point.Center.X;
				var centerY = (int)point.Point.Center.Y;
				var transparentCount = 0;

				for (int dy = -1; dy <= 1; dy++)
				{
					for (int dx = -1; dx <= 1; dx++)
					{
						var x = centerX + dx;
						var y = centerY + dy;

						if (x < 0 || x >= image.Width || y < 0 || y >= image.Height)
							continue;

						var pixel = image.GetPixel(x, y);
						if (pixel.Alpha == 0)
							transparentCount++;
					}
				}

				if (transparentCount > 0)
					transparentPixelPoints.Add((point, transparentCount));
			}

			// 透明ピクセル数が多い順にソート
			transparentPixelPoints.Sort((a, b) => b.TransparentCount.CompareTo(a.TransparentCount));

			// 最初の該当観測点を選択
			if (transparentPixelPoints.Count > 0)
				Model.SelectedObservationPoint = transparentPixelPoints[0].Point;

			await ShowTransparentPixelResultDialog(tlc, transparentPixelPoints);
		}
		catch (Exception ex)
		{
			await ShowErrorDialog(LocalizedExtension.Get("ObservationEditorTransparentErrorTitle"), string.Format(LocalizedExtension.Get("ObservationEditorTransparentDuringError"), ex.Message));
		}
	}

	/// <summary>
	/// 透明ピクセル観測点の検出結果ダイアログを表示する
	/// </summary>
	private static async Task ShowTransparentPixelResultDialog(
		TopLevel parentWindow,
		List<(CommonObservationPoint Point, int TransparentCount)> results)
	{
		string title = LocalizedExtension.Get("ObservationEditorTransparentResultTitle");
		string content;

		if (results.Count == 0)
		{
			content = LocalizedExtension.Get("ObservationEditorNoTransparentPoints");
		}
		else
		{
			content = string.Format(LocalizedExtension.Get("ObservationEditorTransparentCountFormat"), results.Count);

			content += LocalizedExtension.Get("ObservationEditorMatchingPoints");
			foreach (var (point, transparentCount) in results.Take(15))
				content += string.Format(LocalizedExtension.Get("ObservationEditorTransparentPointFormat"), point.Code, point.Name, transparentCount);

			if (results.Count > 15)
				content += string.Format(LocalizedExtension.Get("ObservationEditorOtherTransparentCountFormat"), results.Count - 15);
		}

		await ShowDialogAsync(new FAContentDialog
		{
			Title = title,
			Content = content,
			CloseButtonText = LocalizedExtension.Get("DialogOk")
		}, parentWindow);
	}

	#endregion
}
