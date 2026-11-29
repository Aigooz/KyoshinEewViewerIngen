using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Android.ViewModels;

public partial class MobileFeedbackViewModel : ObservableObject
{
	private static readonly (string Id, string ResourceKey)[] Categories =
	[
		("bug", "FeedbackCategoryBug"),
		("feature", "FeedbackCategoryFeature"),
		("question", "FeedbackCategoryQuestion"),
		("other", "FeedbackCategoryOther"),
	];

	private const string FeedbackIssuesUrl = "https://github.com/ingen084/KyoshinEewViewerIngen/issues";
	private readonly KyoshinEewViewerConfiguration _config;
	private readonly ILogger<MobileFeedbackViewModel> _logger;
	private string _categoryId = "bug";

	public string Title => LocalizedExtension.Get("MobileFeedbackTitle");
	public string[] CategoryOptions => Categories.Select(c => LocalizedExtension.Get(c.ResourceKey)).ToArray();
	public string DiagnosticDescription => LocalizedExtension.Get("MobileFeedbackDiagnosticDescription");
	public string PrivacyDescription => LocalizedExtension.Get("MobileFeedbackPrivacyDescription");

	[ObservableProperty]
	public partial string Category { get; set; }

	[ObservableProperty]
	public partial string Subject { get; set; } = "";

	[ObservableProperty]
	public partial string Body { get; set; } = "";

	[ObservableProperty]
	public partial bool IncludeLogs { get; set; } = true;

	[ObservableProperty]
	public partial bool IncludeConfiguration { get; set; }

	[ObservableProperty]
	public partial bool IncludeAndroidDiagnostics { get; set; } = true;

	[ObservableProperty]
	public partial string? StatusMessage { get; set; }

	[ObservableProperty]
	public partial bool IsBusy { get; set; }

	public string AppVersion => MainActivity.AppVersionText;
	public string AndroidVersion => MainActivity.AndroidVersionText;
	public string AndroidDevice => MainActivity.AndroidDeviceText;

	public IAsyncRelayCommand ShareDiagnosticsCommand { get; }
	public IRelayCommand OpenIssuesCommand { get; }
	public IRelayCommand CopyFeedbackCommand { get; }

	public MobileFeedbackViewModel(
		KyoshinEewViewerConfiguration config,
		ILogger<MobileFeedbackViewModel> logger)
	{
		_config = config;
		_logger = logger;
		Category = CategoryOptions[0];
		ShareDiagnosticsCommand = new AsyncRelayCommand(ShareDiagnosticsAsync);
		OpenIssuesCommand = new RelayCommand(() => UrlOpener.OpenUrl(FeedbackIssuesUrl));
		CopyFeedbackCommand = new RelayCommand(CopyFeedback);
	}

	partial void OnCategoryChanged(string value)
	{
		var index = Array.FindIndex(CategoryOptions, x => x == value);
		_categoryId = index >= 0 ? Categories[index].Id : "other";
		IncludeLogs = _categoryId == "bug";
	}

	private bool CanCompose
		=> !IsBusy && !string.IsNullOrWhiteSpace(Subject) && !string.IsNullOrWhiteSpace(Body);

	private async Task<bool> PrepareAndShareDiagnosticsAsync()
	{
		if (!CanCompose)
		{
			StatusMessage = LocalizedExtension.Get("MobileFeedbackRequiredFields");
			return false;
		}

		IsBusy = true;
		StatusMessage = LocalizedExtension.Get("MobileFeedbackPreparing");
		try
		{
			var archivePath = await BuildDiagnosticsArchiveAsync();
			var subject = $"KEVi Android {AppVersion}: {Subject.Trim()}";
			var body = BuildFeedbackBody();
			MainActivity.ShareFile(archivePath, "application/zip", subject, body);
			StatusMessage = LocalizedExtension.Get("MobileFeedbackReady");
			return true;
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to prepare Android diagnostic feedback");
			StatusMessage = string.Format(LocalizedExtension.Get("MobileFeedbackFailed"), ex.Message);
			return false;
		}
		finally
		{
			IsBusy = false;
		}
	}

	private Task ShareDiagnosticsAsync()
		=> PrepareAndShareDiagnosticsAsync();

	private void CopyFeedback()
	{
		if (!CanCompose)
		{
			StatusMessage = LocalizedExtension.Get("MobileFeedbackRequiredFields");
			return;
		}

		MainActivity.CopyTextToClipboard(
			"KEVi feedback",
			$"KEVi Android {AppVersion}: {Subject.Trim()}\n\n{BuildFeedbackBody()}");
		StatusMessage = LocalizedExtension.Get("MobileFeedbackCopied");
	}

	public async Task ShareLogTextAsync()
	{
		try
		{
			var provider = ServiceLocator.Current.GetService(typeof(InMemoryLoggerProvider)) as InMemoryLoggerProvider;
			if (provider == null)
				return;

			var path = Path.Combine(BuildShareDirectory(), $"kevi-logs-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
			await File.WriteAllTextAsync(path, FormatLogs(provider.GetLogs()), Encoding.UTF8);
			MainActivity.ShareFile(path, "text/plain", "KEVi Android logs", "Recent application logs");
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Failed to share Android logs");
			StatusMessage = ex.Message;
		}
	}

	private async Task<string> BuildDiagnosticsArchiveAsync()
	{
		var shareDirectory = BuildShareDirectory();
		var directory = Path.Combine(shareDirectory, $"kevi-feedback-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);
		var archivePath = Path.Combine(shareDirectory, $"kevi-feedback-{DateTime.Now:yyyyMMdd-HHmmss}.zip");

		try
		{
			var details = new StringBuilder()
				.AppendLine($"KEVi Android: {AppVersion}")
				.AppendLine($"Android: {AndroidVersion}")
				.AppendLine($"Device: {AndroidDevice}")
				.AppendLine($"Category: {_categoryId}")
				.AppendLine($"Subject: {Subject.Trim()}")
				.AppendLine($"Timestamp: {DateTimeOffset.Now:O}")
				.AppendLine($"RuntimeIdentifier: {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}")
				.AppendLine()
				.AppendLine(Body.Trim());
			await File.WriteAllTextAsync(Path.Combine(directory, "feedback.txt"), details.ToString(), Encoding.UTF8);

			if (IncludeLogs && ServiceLocator.Current.GetService(typeof(InMemoryLoggerProvider)) is InMemoryLoggerProvider provider)
				await File.WriteAllTextAsync(Path.Combine(directory, "recent-logs.txt"), FormatLogs(provider.GetLogs()), Encoding.UTF8);

			if (IncludeConfiguration)
				await File.WriteAllTextAsync(
					Path.Combine(directory, "config.json"),
					JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }),
					Encoding.UTF8);

			if (IncludeAndroidDiagnostics)
				await File.WriteAllTextAsync(
					Path.Combine(directory, "device-info.txt"),
					$"Application: {AppVersion}{Environment.NewLine}Android: {AndroidVersion}{Environment.NewLine}Device: {AndroidDevice}{Environment.NewLine}RuntimeIdentifier: {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}{Environment.NewLine}",
					Encoding.UTF8);

			await Task.Run(() => ZipFile.CreateFromDirectory(directory, archivePath, CompressionLevel.Fastest, false));
			return archivePath;
		}
		catch
		{
			try { File.Delete(archivePath); } catch { }
			throw;
		}
		finally
		{
			try { Directory.Delete(directory, recursive: true); } catch { }
		}
	}

	private string BuildFeedbackBody()
		=> $"[{Category}]\n\nSubject: {Subject.Trim()}\n\n{Body.Trim()}\n\n---\nKEVi Android: {AppVersion}\nAndroid: {AndroidVersion}\nDevice: {AndroidDevice}";

	private static string BuildShareDirectory()
	{
		var cachePath = MainActivity.Current?.CacheDir?.AbsolutePath ??
			throw new InvalidOperationException("The Android activity is not available.");
		var directory = Path.Combine(cachePath, "share");
		Directory.CreateDirectory(directory);
		return directory;
	}

	private static string FormatLogs(System.Collections.Generic.IEnumerable<LogEntry> logs)
	{
		var sb = new StringBuilder();
		foreach (var log in logs)
		{
			sb.Append(log.Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffK"))
				.Append(" [").Append(log.LogLevel).Append("] ")
				.Append(log.CategoryName).Append(": ")
				.AppendLine(log.Message?.ReplaceLineEndings("\n"));
			if (log.Exception != null)
				sb.AppendLine(log.Exception.ToString());
		}
		return sb.ToString();
	}
}
