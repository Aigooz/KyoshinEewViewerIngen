using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Series.Earthquake.Workflow;
using KyoshinEewViewer.Series.KyoshinMonitor.Workflow;
using KyoshinEewViewer.Series.Qzss.Workflow;
using KyoshinEewViewer.Series.Tsunami.Workflow;
using KyoshinEewViewer.Services.Workflows.BuiltinTriggers;
using System;
using System.Text.Json.Serialization;
using KyoshinEewViewer.Localization;

namespace KyoshinEewViewer.Services.Workflows;

public sealed class WorkflowTriggerInfo : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
	private readonly string _name;
	private readonly bool _localized;
	public Type Type { get; }
	public string DisplayName => _localized ? LocalizedExtension.Get(_name) : _name;
	public Func<WorkflowTrigger> Create { get; }

	public WorkflowTriggerInfo(Type type, string name, Func<WorkflowTrigger> create, bool localized = false)
	{
		Type = type;
		_name = name;
		Create = create;
		_localized = localized;
		if (localized)
			LocalizationCulture.LanguageChanged += (_, _) => OnPropertyChanged(nameof(DisplayName));
	}
}

[JsonDerivedType(typeof(DummyTrigger), typeDiscriminator: "Dummy")]
[JsonDerivedType(typeof(AllTrigger), typeDiscriminator: "All")]
[JsonDerivedType(typeof(ShakeDetectTrigger), typeDiscriminator: "KyoshinShakeDetected")]
[JsonDerivedType(typeof(EewTrigger), typeDiscriminator: "Eew")]
[JsonDerivedType(typeof(ApplicationStartupTrigger), typeDiscriminator: "ApplicationStartup")]
[JsonDerivedType(typeof(UpdateAvailableTrigger), typeDiscriminator: "UpdateAvailable")]
[JsonDerivedType(typeof(EarthquakeInformationTrigger), typeDiscriminator: "EarthquakeInformation")]
[JsonDerivedType(typeof(TsunamiInformationTrigger), typeDiscriminator: "TsunamiInformation")]
[JsonDerivedType(typeof(QzssTrigger), typeDiscriminator: "Qzss")]
public abstract class WorkflowTrigger : ObservableObject
{
	/// <summary>
	/// このトリガーが発火するイベントの型
	/// </summary>
	[JsonIgnore]
	public abstract Type EventType { get; }

	static WorkflowTrigger()
	{
		WorkflowService.RegisterLocalizedTrigger<DummyTrigger>("WorkflowTriggerDummy");
		WorkflowService.RegisterLocalizedTrigger<AllTrigger>("WorkflowTriggerAll");
		WorkflowService.RegisterLocalizedTrigger<ApplicationStartupTrigger>("WorkflowTriggerStartup");
		WorkflowService.RegisterLocalizedTrigger<UpdateAvailableTrigger>("WorkflowTriggerUpdate");
		WorkflowService.RegisterLocalizedTrigger<ShakeDetectTrigger>("WorkflowTriggerShake");
		WorkflowService.RegisterLocalizedTrigger<EewTrigger>("WorkflowTriggerEew");
		WorkflowService.RegisterLocalizedTrigger<EarthquakeInformationTrigger>("WorkflowTriggerEarthquake");
		WorkflowService.RegisterLocalizedTrigger<TsunamiInformationTrigger>("WorkflowTriggerTsunami");
		WorkflowService.RegisterLocalizedTrigger<QzssTrigger>("WorkflowTriggerQzss");
	}

	[JsonIgnore]
	public abstract Control DisplayControl { get; }
	public abstract bool CheckTrigger(WorkflowEvent content);

	public abstract WorkflowEvent CreateTestEvent();
}

public class DummyTrigger : WorkflowTrigger
{
	public override Type EventType => typeof(TestEvent);
	[JsonIgnore]
	public override Control DisplayControl => LocalizedExtension.CreateTextBlock("WorkflowDummyTriggerDescription");

	public override bool CheckTrigger(WorkflowEvent content)
		=> content is TestEvent;

	public override WorkflowEvent CreateTestEvent()
		=> new TestEvent();
}

public class TestEvent : WorkflowEvent
{
	public TestEvent(): base("Test", null)
	{
		IsTest = true;
	}
	public DateTime Time { get; } = DateTime.Now;
}
