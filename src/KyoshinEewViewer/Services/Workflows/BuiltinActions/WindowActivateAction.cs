using Avalonia.Controls;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Core.Models.Events;
using System;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services.Workflows.BuiltinActions;

public class WindowActivateAction : WorkflowAction
{
	[JsonIgnore]
	public override Control DisplayControl => LocalizedExtension.CreateTextBlock("WorkflowWindowActivateDescription");

	public override Task ExecuteAsync(WorkflowEvent content)
	{
		if (OperatingSystem.IsAndroid())
		{
			// Android does not allow arbitrary background Activity launches. Let the
			// host reveal the event series when possible and leave a tappable
			// notification fallback for background execution.
			MobileActivationBridge.Request(content.EventedSeries);
			return Task.CompletedTask;
		}

		StrongReferenceMessenger.Default.Send(new ShowMainWindowRequested());
		return Task.CompletedTask;
	}
}
