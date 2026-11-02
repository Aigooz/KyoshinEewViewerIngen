using Avalonia.Controls;
using CommunityToolkit.Mvvm.Messaging;
using KyoshinEewViewer.Core.Models.Events;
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
		StrongReferenceMessenger.Default.Send(new ShowMainWindowRequested());
		return Task.CompletedTask;
	}
}
