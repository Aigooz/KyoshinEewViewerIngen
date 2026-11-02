using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace KyoshinEewViewer.Series.Earthquake;

public sealed class BalancedDatePicker : DatePicker
{
	protected override System.Type StyleKeyOverride => typeof(DatePicker);

	protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
	{
		base.OnApplyTemplate(e);

		if (e.NameScope.Find<Grid>("PART_ButtonContentGrid") is not { } grid)
			return;

		for (var i = 0; i < grid.ColumnDefinitions.Count; i += 2)
			grid.ColumnDefinitions[i].Width = new GridLength(1, GridUnitType.Star);
	}
}
