using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series;
using R3;
using Sentry;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Buffers;

namespace KyoshinEewViewer.Services.Feedback;

public partial class FeedbackSettingPage : ObservableObject, ISettingPage
{
	private static readonly (string Id, string ResourceKey)[] FeedbackCategories =
	[
		("bug", "FeedbackCategoryBug"),
		("feature", "FeedbackCategoryFeature"),
		("question", "FeedbackCategoryQuestion"),
		("other", "FeedbackCategoryOther"),
	];
	private const long AttachmentMaxTotalSize = 20 * 1024 * 1024; // 合計20MB
	private const string TemporaryAttachmentDirectoryName = "kevi-feedback";

	public bool IsVisible => true;
	public string? Icon => "\xf0e0";
	public string Title => LocalizedExtension.Get("FeedbackTitle");
	public Control DisplayControl => new FeedbackPage() { DataContext = this };
	public ISettingPage[] SubPages => [];

	private KyoshinEewViewerConfiguration Config { get; }
	private ISubWindowsService? SubWindowService { get; }
	private ILogger Logger { get; }
	private string? _resultMessageResourceKey;
	private object?[] _resultMessageArguments = [];

	public string[] Categories => FeedbackCategories.Select(c => LocalizedExtension.Get(c.ResourceKey)).ToArray();

	public bool IsAvailable { get; } = SentrySdk.IsEnabled;

	private string _categoryId = "bug";
	public string Category
	{
		get => LocalizedExtension.Get(FeedbackCategories.First(c => c.Id == _categoryId).ResourceKey);
		set
		{
			var categoryIndex = Array.FindIndex(FeedbackCategories, c => LocalizedExtension.Get(c.ResourceKey) == value);
			if (categoryIndex < 0 || _categoryId == FeedbackCategories[categoryIndex].Id)
				return;
			_categoryId = FeedbackCategories[categoryIndex].Id;
			OnPropertyChanged();
			// 種別切替時は種別に応じた既定値に戻す（バグ報告のみ既定ON）
			IncludeLogs = _categoryId == "bug";
		}
	}

	[ObservableProperty]
	public partial string Subject { get; set; } = "";

	[ObservableProperty]
	public partial string Body { get; set; } = "";

	[ObservableProperty]
	public partial string Email { get; set; } = "";

	[ObservableProperty]
	public partial bool IncludeLogs { get; set; }

	[ObservableProperty]
	public partial bool IsSending { get; set; }

	[ObservableProperty]
	public partial string? ResultMessage { get; set; }

	public ObservableCollection<FeedbackAttachment> Attachments { get; } = [];

	[ObservableProperty]
	public partial string AttachmentsTotalSizeText { get; private set; } = "";

	public IAsyncRelayCommand AddAttachmentCommand { get; }
	public IRelayCommand<FeedbackAttachment> RemoveAttachmentCommand { get; }
	public IAsyncRelayCommand SendCommand { get; }

	/// <summary>
	/// 送信可能か
	/// </summary>
	private bool CanSend => IsAvailable && !IsSending
		&& !string.IsNullOrWhiteSpace(Subject)
		&& !string.IsNullOrWhiteSpace(Body);

	public FeedbackSettingPage(
		KyoshinEewViewerConfiguration config,
		ILogger<FeedbackSettingPage> logger,
		ISubWindowsService? subWindowService = null)
	{
		Config = config;
		SubWindowService = subWindowService;
		Logger = logger;
		CleanupStaleTemporaryAttachments();

		IncludeLogs = _categoryId == "bug";

		AddAttachmentCommand = new AsyncRelayCommand(AddAttachment);
		RemoveAttachmentCommand = new RelayCommand<FeedbackAttachment>(a =>
		{
			if (a != null)
				RemoveAttachment(a);
		});
		SendCommand = new AsyncRelayCommand(Send, () => CanSend);

		// CanSend の依存プロパティが変わったら CanExecute を再評価させる
		Observable.Merge(
				this.ObservePropertyChanged(x => x.Subject).AsUnitObservable(),
				this.ObservePropertyChanged(x => x.Body).AsUnitObservable(),
				this.ObservePropertyChanged(x => x.IsSending).AsUnitObservable())
			.Subscribe(_ => SendCommand.NotifyCanExecuteChanged());

		Attachments.CollectionChanged += (_, _) => UpdateAttachmentsTotalSizeText();
		UpdateAttachmentsTotalSizeText();
		LocalizationCulture.LanguageChanged += OnLanguageChanged;
	}

	private void OnLanguageChanged(object? sender, EventArgs e)
	{
		OnPropertyChanged(nameof(Title));
		OnPropertyChanged(nameof(Categories));
		OnPropertyChanged(nameof(Category));
		RefreshResultMessage();
		UpdateAttachmentsTotalSizeText();
	}

	private void SetResultMessage(string? resourceKey, params object?[] arguments)
	{
		_resultMessageResourceKey = resourceKey;
		_resultMessageArguments = arguments;
		RefreshResultMessage();
	}

	private void RefreshResultMessage()
	{
		ResultMessage = _resultMessageResourceKey is not { } key
			? null
			: _resultMessageArguments.Length == 0
				? LocalizedExtension.Get(key)
				: string.Format(LocalizedExtension.Get(key), _resultMessageArguments);
	}

	private void UpdateAttachmentsTotalSizeText()
	{
		var total = Attachments.Sum(a => a.Size);
		AttachmentsTotalSizeText = string.Format(LocalizedExtension.Get("FeedbackAttachmentTotalSize"), FormatSize(total), FormatSize(AttachmentMaxTotalSize));
	}

	private static string FormatSize(long size) => size switch
	{
		< 1024 => $"{size} B",
		< 1024 * 1024 => $"{size / 1024.0:0.##} KB",
		_ => $"{size / (1024.0 * 1024.0):0.##} MB",
	};

	private async Task AddAttachment()
	{
		if (KyoshinEewViewerApp.TopLevelControl == null)
			return;
		var files = await KyoshinEewViewerApp.TopLevelControl.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
		{
			Title = LocalizedExtension.Get("FeedbackAttachFilePickerTitle"),
			FileTypeFilter = [FilePickerFileTypes.All],
			AllowMultiple = true,
		});
		if (files is not { Count: > 0 })
			return;

		var currentTotal = Attachments.Sum(a => a.Size);
		var rejectedOversize = new List<string>();
		var failed = new List<string>();
		foreach (var file in files)
		{
			var fileName = string.IsNullOrWhiteSpace(file.Name) ? "attachment" : Path.GetFileName(file.Name);
			var localPath = file.TryGetLocalPath();
			var sourceId = localPath == null ? file.Path.AbsoluteUri : Path.GetFullPath(localPath);
			if (Attachments.Any(a => string.Equals(a.SourceId, sourceId, StringComparison.Ordinal)))
				continue;
			try
			{
				if (localPath != null)
				{
					var info = new FileInfo(localPath);
					if (!info.Exists)
						continue;
					if (currentTotal + info.Length > AttachmentMaxTotalSize)
					{
						rejectedOversize.Add(info.Name);
						continue;
					}
					Attachments.Add(new FeedbackAttachment(localPath, info.Name, info.Length, sourceId));
					currentTotal += info.Length;
					continue;
				}

				var copied = await CopyStorageFileToTempAsync(file, sourceId, fileName, AttachmentMaxTotalSize - currentTotal);
				if (copied is not { } attachment)
				{
					rejectedOversize.Add(fileName);
					continue;
				}
				Attachments.Add(attachment);
				currentTotal += attachment.Size;
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "Failed to read attachment candidate: {SourceId}", sourceId);
				failed.Add(fileName);
			}
		}

		if (rejectedOversize.Count > 0 || failed.Count > 0)
		{
			var sb = new StringBuilder();
			if (rejectedOversize.Count > 0)
			{
				sb.AppendLine(string.Format(LocalizedExtension.Get("FeedbackAttachmentTooLarge"), AttachmentMaxTotalSize / (1024 * 1024)));
				foreach (var name in rejectedOversize)
					sb.AppendLine($"・{name}");
			}
			if (failed.Count > 0)
			{
				if (sb.Length > 0)
					sb.AppendLine();
				sb.AppendLine(LocalizedExtension.Get("FeedbackAttachmentReadFailed"));
				foreach (var name in failed)
					sb.AppendLine($"・{name}");
			}

			await new FAContentDialog
			{
			Title = LocalizedExtension.Get("FeedbackAttachmentRejectedTitle"),
				Content = sb.ToString().TrimEnd(),
				CloseButtonText = "OK",
			}.ShowAsync(SubWindowService?.SettingWindow);
		}
	}

	private void RemoveAttachment(FeedbackAttachment attachment)
	{
		Attachments.Remove(attachment);
		DeleteTemporaryAttachment(attachment);
	}

	private async Task<FeedbackAttachment?> CopyStorageFileToTempAsync(
		IStorageFile file,
		string sourceId,
		string fileName,
		long remainingSize)
	{
		var directory = Path.Combine(Path.GetTempPath(), TemporaryAttachmentDirectoryName);
		Directory.CreateDirectory(directory);
		var destination = Path.Combine(directory, $"{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
		try
		{
			await using var source = await file.OpenReadAsync();
			await using var target = new FileStream(
				destination,
				FileMode.CreateNew,
				FileAccess.Write,
				FileShare.None,
				81920,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
			var buffer = ArrayPool<byte>.Shared.Rent(81920);
			try
			{
				long total = 0;
				while (true)
				{
					var read = await source.ReadAsync(buffer.AsMemory());
					if (read == 0)
						break;
					total += read;
					if (total > remainingSize)
					{
						await target.DisposeAsync();
						TryDeleteFile(destination);
						return null;
					}
					await target.WriteAsync(buffer.AsMemory(0, read));
				}
				return new FeedbackAttachment(destination, fileName, total, sourceId, IsTemporary: true);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}
		catch
		{
			TryDeleteFile(destination);
			throw;
		}
	}

	private void CleanupTemporaryAttachments(IEnumerable<FeedbackAttachment> attachments)
	{
		foreach (var attachment in attachments)
			DeleteTemporaryAttachment(attachment);
	}

	private void DeleteTemporaryAttachment(FeedbackAttachment attachment)
	{
		if (!attachment.IsTemporary)
			return;
		try
		{
			File.Delete(attachment.FilePath);
		}
		catch (Exception ex)
		{
			Logger.LogDebug(ex, "Failed to delete temporary feedback attachment: {FilePath}", attachment.FilePath);
		}
	}

	private void CleanupStaleTemporaryAttachments()
	{
		var directory = Path.Combine(Path.GetTempPath(), TemporaryAttachmentDirectoryName);
		if (!Directory.Exists(directory))
			return;
		try
		{
			foreach (var file in Directory.EnumerateFiles(directory))
				TryDeleteFile(file);
		}
		catch (Exception ex)
		{
			Logger.LogDebug(ex, "Failed to clean stale feedback attachments");
		}
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch
		{
			// Best-effort cleanup. A later app start retries the temporary directory.
		}
	}

	private async Task Send()
	{
		if (!SentrySdk.IsEnabled)
		{
			SetResultMessage("FeedbackUnavailable");
			return;
		}

		IsSending = true;
		SetResultMessage("FeedbackSending");
		try
		{
			var subject = Subject.Trim();
			var body = Body.Trim();
			var email = string.IsNullOrWhiteSpace(Email) ? null : Email.Trim();
			var category = _categoryId;
			var categoryDisplayName = Category;
			var includeLogs = IncludeLogs;
			var attachments = Attachments.ToArray();

			var version = Core.Utils.Version.Replace("\n", "-");
			var instanceId = Config.InstanceId.ToString();

			// フィードバックエンベロープは添付ファイルを1件しか含められないため、
			// ログ添付有効・添付ファイル2件以上の場合は先にイベントとして送信し、
			// feedback から参照させる
			var useAssociatedEvent = includeLogs || attachments.Length >= 2;

			byte[]? logBytes = null;
			if (includeLogs)
			{
				var provider = ServiceLocator.Current.GetService<InMemoryLoggerProvider>();
				if (provider != null)
					logBytes = Encoding.UTF8.GetBytes(FormatLogsForAttachment(provider.GetLogs()));
			}

			await Task.Run(() =>
			{
				SentryId? associatedEventId = null;
				if (useAssociatedEvent)
				{
					var eventId = SentrySdk.CaptureMessage(
						$"[Feedback:{categoryDisplayName}] {subject}",
						scope =>
						{
							scope.Level = SentryLevel.Info;
							scope.SetTag("feedback.category", category);
							scope.SetTag("app.version", version);
							scope.SetExtra("feedback.instance_id", instanceId);

							if (logBytes is { Length: > 0 })
								scope.AddAttachment(logBytes, "recent-logs.txt", AttachmentType.Default, "text/plain");
							foreach (var a in attachments)
								scope.AddAttachment(a.FilePath);
						},
						SentryLevel.Info);
					if (eventId != SentryId.Empty)
						associatedEventId = eventId;
				}

				var message = new StringBuilder();
				message.AppendLine($"[{categoryDisplayName}] {subject}");
				message.AppendLine();
				message.AppendLine(body);
				var feedback = new SentryFeedback(
					message: message.ToString(),
					contactEmail: email,
					name: null,
					replayId: null,
					url: null,
					associatedEventId: associatedEventId);

				SentrySdk.CaptureFeedback(feedback, scope =>
				{
					scope.SetTag("feedback.category", category);
					scope.SetTag("app.version", version);
					scope.SetExtra("feedback.instance_id", instanceId);

					// 添付ファイルが1件だけで関連イベントを作っていない場合は
					// フィードバックエンベロープに直接添付する
					if (!useAssociatedEvent && attachments.Length == 1)
						scope.AddAttachment(attachments[0].FilePath);
				});
				SentrySdk.Flush(TimeSpan.FromSeconds(10));
			});

			Logger.LogInformation("フィードバックを送信しました ({Category})", category);
			Subject = "";
			Body = "";
			Email = "";
			CleanupTemporaryAttachments(Attachments);
			Attachments.Clear();
			SetResultMessage(null);

			await new FAContentDialog
			{
			Title = LocalizedExtension.Get("FeedbackSentTitle"),
			Content = LocalizedExtension.Get("FeedbackSentMessage"),
				CloseButtonText = "OK",
			}.ShowAsync(SubWindowService?.SettingWindow);
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "フィードバックの送信に失敗しました");
			SetResultMessage("FeedbackSendFailed", ex.Message);
		}
		finally
		{
			IsSending = false;
		}
	}

	private static string FormatLogsForAttachment(IEnumerable<LogEntry> logs)
	{
		var sb = new StringBuilder();
		foreach (var log in logs)
		{
			sb.Append(log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"));
			sb.Append(" [");
			sb.Append(log.LogLevel);
			sb.Append("] ");
			sb.Append(log.CategoryName);
			sb.Append(": ");
			sb.AppendLine(log.Message);
			if (log.Exception != null)
				sb.AppendLine(log.Exception.ToString());
		}
		return sb.ToString();
	}
}

public record class FeedbackAttachment(
	string FilePath,
	string FileName,
	long Size,
	string SourceId,
	bool IsTemporary = false)
{
	public string SizeText => Size switch
	{
		< 1024 => $"{Size} B",
		< 1024 * 1024 => $"{Size / 1024.0:0.##} KB",
		_ => $"{Size / (1024.0 * 1024.0):0.##} MB",
	};
}
