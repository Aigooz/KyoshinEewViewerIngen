using System;
using Avalonia.Controls;
using System.Text.Json.Serialization;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services.Workflows.BuiltinTriggers;

public class ApplicationStartupTrigger : WorkflowTrigger
{
	public override Type EventType => typeof(ApplicationStartupEvent);
	[JsonIgnore]
	public override Control DisplayControl => LocalizedExtension.CreateTextBlock("WorkflowStartupTriggerDescription");

	public override bool CheckTrigger(WorkflowEvent content)
		=> content is ApplicationStartupEvent;

	public override WorkflowEvent CreateTestEvent()
		=> new ApplicationStartupEvent { IsTest = true };
}
public class ApplicationStartupEvent() : WorkflowEvent("ApplicationStartup", null);
