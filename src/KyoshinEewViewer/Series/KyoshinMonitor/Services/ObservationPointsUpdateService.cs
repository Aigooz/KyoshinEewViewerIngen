using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

/// <summary>
/// 観測点情報の自動更新を管理するシングルトンサービス
/// </summary>
public partial class ObservationPointsUpdateService : ObservableObject
{
	private const string GithubReleasesUrl = "https://api.github.com/repos/ingen084/kyoshin-monitor-observation-points/releases";
	private const string AssetFileName = "intensity-points-v2.kmop";
	private const string BuiltinAssetPath = "avares://KyoshinEewViewer/Assets/observation-points.kmop";

	private ILogger Logger { get; }
	private KyoshinEewViewerConfiguration Config { get; }
	private HttpClient Client { get; } = new();
	private readonly SemaphoreSlim _loadLock = new(1, 1);
	private readonly SemaphoreSlim _updateLock = new(1, 1);
	private bool _autoUpdateCheckStarted;

	// キャッシュされた観測点データ
	private ObservationPointV2[]? _cachedObservationPoints;
	private ObservationPointsFileHeader? _currentHeader;

	[ObservableProperty]
	public partial bool IsUpdating { get; set; }

	[ObservableProperty]
	public partial string UpdateStatus { get; set; } = "NotUpdated";

	public ObservationPointsUpdateService(ILogger<ObservationPointsUpdateService> logger, KyoshinEewViewerConfiguration config)
	{
		Logger = logger;
		Config = config;
		Client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "KEVi;" + Utils.Version);
	}

	/// <summary>
	/// キャッシュディレクトリのパス
	/// </summary>
	private string CacheDirectory => PlatformDirectories.ApplicationData;

	/// <summary>
	/// キャッシュファイルのパス
	/// </summary>
	private string CacheFilePath => Path.Combine(CacheDirectory, "observation-points.kmop");

	/// <summary>
	/// 現在使用中の観測点データヘッダ
	/// </summary>
	public ObservationPointsFileHeader? CurrentHeader => _currentHeader;

	/// <summary>
	/// 現在使用中の観測点数
	/// </summary>
	public int ObservationPointsCount => _cachedObservationPoints?.Length ?? 0;

	/// <summary>
	/// 観測点データを取得（自動更新が有効な場合は更新チェックも実行）
	/// </summary>
	public async Task<ObservationPointV2[]> GetObservationPointsAsync()
	{
		if (_cachedObservationPoints != null)
			return _cachedObservationPoints;

		await _loadLock.WaitAsync();
		ObservationPointV2[] observationPoints;
		var shouldCheckForUpdates = false;
		try
		{
			observationPoints = _cachedObservationPoints ??= await LoadLatestDataAsync();
			if (Config.KyoshinMonitor.AutoUpdateObservationPoints && !_autoUpdateCheckStarted)
			{
				_autoUpdateCheckStarted = true;
				shouldCheckForUpdates = true;
			}
		}
		finally
		{
			_loadLock.Release();
		}

		// Return usable local data immediately; network refresh must not block the editor or monitor.
		if (shouldCheckForUpdates)
			_ = CheckAndUpdateAsync();

		return observationPoints;
	}

	/// <summary>
	/// バージョンチェックと自動更新を実行
	/// </summary>
	public async Task CheckAndUpdateAsync()
	{
		await _updateLock.WaitAsync();

		IsUpdating = true;
		UpdateStatus = "Checking";

		try
		{
			Logger.LogDebug("観測点情報の更新チェックを開始します");

			// ローカルデータの作成時刻を取得
			var localPackedAt = await GetLocalDataPackedAtAsync();

			// GitHub Releasesから最新情報を取得
			var releases = await GitHubRelease.GetReleasesAsync(Client, GithubReleasesUrl);
			var latestRelease = releases
				.Where(r => !r.Draft)
				.OrderByDescending(r => r.CreatedAt)
				.FirstOrDefault();

			if (latestRelease == null)
			{
				Logger.LogDebug("利用可能な観測点情報のリリースが見つかりませんでした");
				UpdateStatus = "NoUpdate";
				return;
			}

			// 対象アセットを検索
			var asset = latestRelease.Assets?.FirstOrDefault(a => a.Name == AssetFileName);
			if (asset == null)
			{
				Logger.LogDebug("リリース内に {AssetFileName} が見つかりませんでした", AssetFileName);
				UpdateStatus = "NoUpdate";
				return;
			}

			// バージョン比較（created_atが1分以上後の場合は新しいと判定）
			if (localPackedAt.HasValue && latestRelease.CreatedAt <= localPackedAt.Value.AddMinutes(1))
			{
				Logger.LogDebug("観測点情報は最新です (ローカル: {LocalPackedAt}, GitHub: {CreatedAt})", localPackedAt, latestRelease.CreatedAt);
				UpdateStatus = "UpToDate";
				return;
			}

			Logger.LogInformation("新しい観測点情報が見つかりました (ローカル: {LocalPackedAt}, GitHub: {CreatedAt})", localPackedAt, latestRelease.CreatedAt);
			UpdateStatus = "Downloading";

			// ダウンロードと保存
			await DownloadAndSaveAsync(asset.BrowserDownloadUrl, asset.GetSha256Hash());

			// キャッシュをクリアして次回読み込み時に新しいデータを使用
			_cachedObservationPoints = null;

			UpdateStatus = "Completed";
			Logger.LogInformation("観測点情報の更新が完了しました");
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "観測点情報の更新チェック中にエラーが発生しました");
			UpdateStatus = "Failed";
		}
		finally
		{
			IsUpdating = false;
			_updateLock.Release();
		}
	}

	/// <summary>
	/// 手動更新を実行
	/// </summary>
	public async Task<bool> ManualUpdateAsync()
	{
		try
		{
			await CheckAndUpdateAsync();
			return UpdateStatus == "Completed";
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "手動更新に失敗しました");
			return false;
		}
	}

	/// <summary>
	/// ローカルデータ（キャッシュまたは内蔵）の作成時刻を取得
	/// </summary>
	private async Task<DateTime?> GetLocalDataPackedAtAsync()
	{
		// キャッシュファイルを優先
		var cachePath = CacheFilePath;
		if (File.Exists(cachePath))
		{
			try
			{
				using var stream = File.OpenRead(cachePath);
				using var reader = new ObservationPointsFileReader(stream);
				var header = await reader.ReadHeader();
				return header.PackedAt;
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "キャッシュファイルの読み込みに失敗しました");
			}
		}

		// 内蔵データを確認
		try
		{
			using var stream = AssetLoader.Open(new Uri(BuiltinAssetPath, UriKind.Absolute));
			using var reader = new ObservationPointsFileReader(stream);
			var header = await reader.ReadHeader();
			return header.PackedAt;
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "内蔵データの読み込みに失敗しました");
			return null;
		}
	}

	/// <summary>
	/// 最新のデータを読み込み
	/// </summary>
	private async Task<ObservationPointV2[]> LoadLatestDataAsync()
	{
		DateTime? cachePackedAt = null;
		DateTime? builtinPackedAt = null;

		// キャッシュファイルの作成時刻を取得
		var cachePath = CacheFilePath;
		if (File.Exists(cachePath))
		{
			try
			{
				using var stream = File.OpenRead(cachePath);
				using var reader = new ObservationPointsFileReader(stream);
				var header = await reader.ReadHeader();
				cachePackedAt = header.PackedAt;
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "キャッシュファイルのヘッダ読み込みに失敗しました");
			}
		}

		// 内蔵データの作成時刻を取得
		try
		{
			using var stream = AssetLoader.Open(new Uri(BuiltinAssetPath, UriKind.Absolute));
			using var reader = new ObservationPointsFileReader(stream);
			var header = await reader.ReadHeader();
			builtinPackedAt = header.PackedAt;
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "内蔵データのヘッダ読み込みに失敗しました");
		}

		// より新しいデータを選択
		bool useCached = cachePackedAt.HasValue &&
		                 (!builtinPackedAt.HasValue || cachePackedAt.Value > builtinPackedAt.Value);

		if (useCached)
		{
			Logger.LogInformation("キャッシュデータを使用します (作成日時: {CachePackedAt})", cachePackedAt);
			try
			{
				var cachedData = await LoadDataFromFileAsync(cachePath);
				if (cachedData.Length > 0)
					return cachedData;

				Logger.LogWarning("キャッシュの観測点データが空のため、内蔵データにフォールバックします");
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "キャッシュの観測点データ読み込みに失敗したため、内蔵データにフォールバックします");
			}
		}

		Logger.LogInformation("内蔵データを使用します (作成日時: {BuiltinPackedAt})", builtinPackedAt);
		var builtinData = await LoadDataFromBuiltinAsync();
		if (builtinData.Length == 0)
			throw new InvalidDataException("内蔵観測点データが空です");
		return builtinData;
	}

	/// <summary>
	/// ファイルからデータを読み込み
	/// </summary>
	private async Task<ObservationPointV2[]> LoadDataFromFileAsync(string path)
	{
		using var stream = File.OpenRead(path);
		using var reader = new ObservationPointsFileReader(stream);
		_currentHeader = await reader.ReadHeader();
		var data = await reader.ReadData(_currentHeader.CompressionMode);
		return data;
	}

	/// <summary>
	/// 内蔵アセットからデータを読み込み
	/// </summary>
	private async Task<ObservationPointV2[]> LoadDataFromBuiltinAsync()
	{
		using var stream = AssetLoader.Open(new Uri(BuiltinAssetPath, UriKind.Absolute));
		using var reader = new ObservationPointsFileReader(stream);
		_currentHeader = await reader.ReadHeader();
		var data = await reader.ReadData(_currentHeader.CompressionMode);
		return data;
	}

	/// <summary>
	/// ファイルのSHA256ハッシュを計算
	/// </summary>
	private static async Task<string> ComputeSha256HashAsync(string filePath)
	{
		using var stream = File.OpenRead(filePath);
		var hashBytes = await SHA256.HashDataAsync(stream);
		return Convert.ToHexStringLower(hashBytes);
	}

	/// <summary>
	/// GitHub APIから取得したハッシュを使用してファイルを検証
	/// </summary>
	private async Task<bool> VerifyFileHashAsync(string filePath, string? expectedHash)
	{
		if (string.IsNullOrEmpty(expectedHash))
		{
			Logger.LogWarning("GitHub APIにハッシュ情報がないため、ハッシュ検証をスキップします");
			return true;
		}

		try
		{
			Logger.LogDebug("ダウンロードしたファイルのハッシュを検証します");

			// 実際のファイルハッシュを計算
			var actualHash = await ComputeSha256HashAsync(filePath);

			// GitHub APIのハッシュと比較（大文字小文字を区別しない）
			if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
			{
				Logger.LogError("ハッシュ検証に失敗しました (期待値: {ExpectedHash}, 実際: {ActualHash})", expectedHash, actualHash);
				return false;
			}

			Logger.LogInformation("ハッシュ検証に成功しました");
			return true;
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "ハッシュ検証中にエラーが発生しました。検証をスキップします");
			return true;
		}
	}

	/// <summary>
	/// データをダウンロードして保存
	/// </summary>
	private async Task DownloadAndSaveAsync(string url, string? expectedHash)
	{
		var tempPath = Path.GetTempFileName();

		try
		{
			// ダウンロード
			Logger.LogDebug("観測点情報をダウンロードします: {Url}", url);
			using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
			{
				response.EnsureSuccessStatusCode();

				await using var stream = await response.Content.ReadAsStreamAsync();
				await using var fileStream = File.Create(tempPath);
				await stream.CopyToAsync(fileStream);
			}

			// ハッシュ検証
			if (!await VerifyFileHashAsync(tempPath, expectedHash))
			{
				throw new Exception("ダウンロードしたファイルのハッシュ検証に失敗しました");
			}

			// 検証
			Logger.LogDebug("ダウンロードしたファイルを検証します");
			using (var stream = File.OpenRead(tempPath))
			{
				using var reader = new ObservationPointsFileReader(stream);
				var header = await reader.ReadHeader();
				var data = await reader.ReadData(header.CompressionMode);

				if (data == null || data.Length == 0)
					throw new Exception("観測点データが空です");

				Logger.LogInformation("観測点情報の検証が完了しました (観測点数: {Length}, 作成日時: {PackedAt})", data.Length, header.PackedAt);
			}

			// キャッシュディレクトリを作成
			var cacheDir = CacheDirectory;
			if (!Directory.Exists(cacheDir))
				Directory.CreateDirectory(cacheDir);

			// ファイルを移動
			var cachePath = CacheFilePath;
			File.Copy(tempPath, cachePath, true);

			Logger.LogDebug("観測点情報をキャッシュに保存しました: {CachePath}", cachePath);
		}
		finally
		{
			// 一時ファイルを削除
			if (File.Exists(tempPath))
			{
				try
				{
					File.Delete(tempPath);
				}
				catch
				{
					// 削除失敗は無視
				}
			}
		}
	}
}
