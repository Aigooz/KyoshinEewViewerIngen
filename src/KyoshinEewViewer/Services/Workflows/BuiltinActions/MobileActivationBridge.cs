using KyoshinEewViewer.Series;
using System;

namespace KyoshinEewViewer.Services.Workflows.BuiltinActions;

/// <summary>
/// Host-provided bridge for workflow requests that require Android Activity behavior.
/// </summary>
public static class MobileActivationBridge
{
	public static Action<SeriesBase?>? RequestOverride { get; set; }

	internal static void Request(SeriesBase? series)
		=> RequestOverride?.Invoke(series);
}
