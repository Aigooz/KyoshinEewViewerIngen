using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Services.Workflows.BuiltinActions;
using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services.Workflows;

public sealed class WorkflowActionInfo : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
	private readonly string _name;
	private readonly bool _localized;
	public Type Type { get; }
	public string DisplayName => _localized ? LocalizedExtension.Get(_name) : _name;
	public Func<WorkflowAction> Create { get; }

	public WorkflowActionInfo(Type type, string name, Func<WorkflowAction> create, bool localized = false)
	{
		Type = type;
		_name = name;
		Create = create;
		_localized = localized;
		if (localized)
			LocalizationCulture.LanguageChanged += (_, _) => OnPropertyChanged(nameof(DisplayName));
	}
}

[JsonDerivedType(typeof(DummyAction), typeDiscriminator: "Dummy")]
[JsonDerivedType(typeof(MultipleAction), typeDiscriminator: "Multiple")]
[JsonDerivedType(typeof(SendNotificationAction), typeDiscriminator: "SendNotification")]
[JsonDerivedType(typeof(PlaySoundAction), typeDiscriminator: "PlaySound")]
[JsonDerivedType(typeof(WindowActivateAction), typeDiscriminator: "WindowActivate")]
[JsonDerivedType(typeof(WaitAction), typeDiscriminator: "Wait")]
[JsonDerivedType(typeof(LogOutputAction), typeDiscriminator: "LogOutput")]
[JsonDerivedType(typeof(WebhookAction), typeDiscriminator: "Webhook")]
[JsonDerivedType(typeof(ExecuteFileAction), typeDiscriminator: "ExecuteFile")]
[JsonDerivedType(typeof(VoicevoxSpeechAction), typeDiscriminator: "VoicevoxSpeech")]
[JsonDerivedType(typeof(SwitchTabAction), typeDiscriminator: "SwitchTab")]
public abstract class WorkflowAction : ObservableObject
{
	static WorkflowAction()
	{
		WorkflowService.RegisterLocalizedAction<DummyAction>("WorkflowActionDummy");
		WorkflowService.RegisterLocalizedAction<MultipleAction>("WorkflowActionMultiple");
		WorkflowService.RegisterLocalizedAction<SendNotificationAction>("WorkflowActionNotification");
		WorkflowService.RegisterLocalizedAction<PlaySoundAction>("WorkflowActionSound");
		WorkflowService.RegisterLocalizedAction<VoicevoxSpeechAction>("WorkflowActionVoicevox");
		WorkflowService.RegisterLocalizedAction<WindowActivateAction>("WorkflowActionWindow");
		WorkflowService.RegisterLocalizedAction<SwitchTabAction>("WorkflowActionSwitchTab");
		WorkflowService.RegisterLocalizedAction<WaitAction>("WorkflowActionWait");
		WorkflowService.RegisterLocalizedAction<LogOutputAction>("WorkflowActionLog");
		WorkflowService.RegisterLocalizedAction<WebhookAction>("WorkflowActionWebhook");
		WorkflowService.RegisterLocalizedAction<ExecuteFileAction>("WorkflowActionExecuteFile");
	}

	[JsonIgnore]
	public abstract Control DisplayControl { get; }

	public virtual Task PrepareAsync(WorkflowEvent content) => Task.CompletedTask;
	public abstract Task ExecuteAsync(WorkflowEvent content);

	/// <summary>
	/// このアクションが所属するワークフローのトリガーからイベント型を取得する
	/// </summary>
	public Type? FindEventType()
		=> FindWorkflow()?.Trigger?.EventType;

	/// <summary>
	/// このアクションが所属するワークフローを取得する
	/// </summary>
	public Workflow? FindWorkflow()
	{
		var workflowService = ServiceLocator.Current.GetService<WorkflowService>();
		if (workflowService == null)
			return null;
		return workflowService.Workflows.Concat(workflowService.SystemWorkflows)
			.FirstOrDefault(w => w.Actions == this || w.Actions.ChildActions.Any(c => c.Action == this));
	}
}

public class DummyAction : WorkflowAction
{
	[JsonIgnore]
	public override Control DisplayControl => LocalizedExtension.CreateTextBlock("WorkflowDummyActionDescription");
	public override Task ExecuteAsync(WorkflowEvent content)
		=> Task.CompletedTask;
}
