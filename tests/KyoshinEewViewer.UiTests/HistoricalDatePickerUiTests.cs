using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.UiTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.UiTests;

public sealed class HistoricalDatePickerUiTests
{
	[AvaloniaTheory]
	[InlineData("zh-Hans", 640)]
	[InlineData("zh-Hans", 1280)]
	[InlineData("ja", 800)]
	public void HistoricalDatesStayAlignedAndInsideTheSidebar(string language, double width)
	{
		LocalizationCulture.SetLanguage(language);
		using var provider = CreateProvider();
		var series = provider.GetRequiredService<EarthquakeSeries>();
		series.IsHistoricalDatabase = true;
		series.IsHistoryShown = true;
		series.IsLoading = false;
		var view = new EarthquakeView { DataContext = series };
		var window = new Window { Width = width, Height = 700, Content = view };
		using var bindings = new BindingErrorRecorder();
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();

			var range = view.FindControl<Grid>("HistoricalDateRangeGrid")!;
			Assert.True(range.IsEffectivelyVisible);
			Assert.Equal(72, range.Bounds.Height);
			var start = view.FindControl<CalendarDatePicker>("HistoricalStartDatePicker")!;
			var end = view.FindControl<CalendarDatePicker>("HistoricalEndDatePicker")!;
			Assert.Equal(start.Bounds.X, end.Bounds.X);
			Assert.Equal(start.Bounds.Width, end.Bounds.Width);
			var filters = view.FindControl<Grid>("HistoricalFiltersGrid")!;
			var intensityLabel = view.FindControl<TextBlock>("HistoricalMinimumIntensityLabel")!;
			var magnitudeLabel = view.FindControl<TextBlock>("HistoricalMinimumMagnitudeLabel")!;
			var intensityFilter = view.FindControl<ComboBox>("HistoricalMinimumIntensityFilter")!;
			var magnitudeFilter = view.FindControl<ComboBox>("HistoricalMinimumMagnitudeFilter")!;
			Assert.True(filters.IsEffectivelyVisible);
			var panel = view.FindControl<Border>("HistoricalSearchPanelBorder")!;
			var quickRanges = view.FindControl<Grid>("HistoricalQuickRangeGrid")!;
			var quickRangeButtons = new[]
			{
				view.FindControl<Button>("HistoricalRangeThreeMonthsButton")!,
				view.FindControl<Button>("HistoricalRangeOneYearButton")!,
				view.FindControl<Button>("HistoricalRangeFiveYearsButton")!,
			};
			Assert.InRange(Math.Abs(range.Bounds.Width - quickRanges.Bounds.Width), 0, 0.01);
			Assert.InRange(Math.Abs(filters.Bounds.Width - quickRanges.Bounds.Width), 0, 0.01);
			Assert.All(quickRangeButtons, button =>
			{
				Assert.Equal(36, button.Bounds.Height);
				Assert.Equal(quickRangeButtons[0].Bounds.Width, button.Bounds.Width);
			});
			Assert.True(quickRangeButtons[0].Bounds.Left >= 0);
			Assert.True(quickRangeButtons[2].Bounds.Right <= quickRanges.Bounds.Width);
			Assert.Equal(quickRangeButtons[0].Bounds.Y, quickRangeButtons[1].Bounds.Y);
			Assert.Equal(quickRangeButtons[1].Bounds.Y, quickRangeButtons[2].Bounds.Y);
			Assert.InRange(Math.Abs(quickRangeButtons[0].Bounds.Width - quickRangeButtons[1].Bounds.Width), 0, 0.01);
			Assert.InRange(Math.Abs(quickRangeButtons[1].Bounds.Width - quickRangeButtons[2].Bounds.Width), 0, 0.01);
			var panelPosition = panel.TranslatePoint(default, view)!.Value;
			var rangePosition = quickRanges.TranslatePoint(default, view)!.Value;
			Assert.True(rangePosition.X >= panelPosition.X + panel.Padding.Left);
			Assert.True(rangePosition.X + quickRanges.Bounds.Width <= panelPosition.X + panel.Bounds.Width - panel.Padding.Right);
			var searchButtons = view.FindControl<Grid>("HistoricalSearchButtonsGrid")!;
			var searchButton = view.FindControl<Button>("HistoricalSearchButton")!;
			var cancelButton = view.FindControl<Button>("HistoricalSearchCancelButton")!;
			Assert.Equal(searchButton.Bounds.Width, cancelButton.Bounds.Width);
			Assert.Equal(searchButton.Bounds.Y, cancelButton.Bounds.Y);
			Assert.InRange(Math.Abs(searchButtons.Bounds.Width - quickRanges.Bounds.Width), 0, 0.01);
			var intensityLabelPosition = intensityLabel.TranslatePoint(default, filters)!.Value;
			var magnitudeLabelPosition = magnitudeLabel.TranslatePoint(default, filters)!.Value;
			var intensityFilterPosition = intensityFilter.TranslatePoint(default, filters)!.Value;
			var magnitudeFilterPosition = magnitudeFilter.TranslatePoint(default, filters)!.Value;
			Assert.Equal(intensityLabelPosition.Y, magnitudeLabelPosition.Y);
			Assert.Equal(intensityFilterPosition.Y, magnitudeFilterPosition.Y);
			Assert.True(intensityFilterPosition.X + intensityFilter.Bounds.Width <= magnitudeFilterPosition.X);
			AssertInside(intensityLabel, filters);
			AssertInside(magnitudeLabel, filters);
			AssertInside(intensityFilter, filters);
			AssertInside(magnitudeFilter, filters);
			foreach (var name in new[] { "HistoricalStartDatePicker", "HistoricalEndDatePicker" })
			{
				var picker = view.FindControl<CalendarDatePicker>(name)!;
				Assert.Equal(CalendarDatePickerFormat.Custom, picker.SelectedDateFormat);
				Assert.Equal("yyyy-MM-dd", picker.CustomDateFormatString);
				Assert.Equal(32, picker.Bounds.Height);
				Assert.InRange(picker.Bounds.Width, 150, 210);
				AssertInside(picker, range);
				AssertInside(picker.GetVisualDescendants().OfType<TextBox>().Single(), picker);
				AssertInside(picker.GetVisualDescendants().OfType<Button>().Single(), picker);
			}
			Assert.Empty(bindings.Errors);
		}
		finally
		{
			window.Close();
			LocalizationCulture.SetLanguage("zh-Hans");
		}
	}

	[AvaloniaFact]
	public void HistoricalDatesSupportTypingCalendarSelectionAndRangePresets()
	{
		LocalizationCulture.SetLanguage("zh-Hans");
		using var provider = CreateProvider();
		var series = provider.GetRequiredService<EarthquakeSeries>();
		series.IsHistoricalDatabase = true;
		series.IsHistoryShown = true;
		series.IsLoading = false;
		var view = new EarthquakeView { DataContext = series };
		var start = view.FindControl<CalendarDatePicker>("HistoricalStartDatePicker")!;
		var end = view.FindControl<CalendarDatePicker>("HistoricalEndDatePicker")!;
		Calendar? calendar = null;
		start.TemplateApplied += (_, e) => calendar = e.NameScope.Find<Calendar>("PART_Calendar");
		var window = new Window { Width = 800, Height = 700, Content = view };
		using var bindings = new BindingErrorRecorder();
		try
		{
			window.Show();
			Dispatcher.UIThread.RunJobs();
			var today = DateTimeOffset.Now.Date;
			Assert.Equal(today, series.HistoricalEndDate!.Value.Date);
			Assert.Equal(today.AddMonths(-3), series.HistoricalStartDate!.Value.Date);
			Assert.Equal(series.HistoricalStartDate!.Value.Date, start.SelectedDate);
			Assert.Equal(series.HistoricalEndDate!.Value.Date, end.SelectedDate);

			start.GetVisualDescendants().OfType<TextBox>().Single().Focus();
			start.Text = "2024-02-29";
			end.GetVisualDescendants().OfType<TextBox>().Single().Focus();
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(new DateTime(2024, 2, 29), series.HistoricalStartDate!.Value.Date);
			var button = start.GetVisualDescendants().OfType<Button>().Single();
			button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			Assert.True(start.IsDropDownOpen);
			Assert.NotNull(calendar);
			calendar.SelectedDate = new DateTime(2024, 3, 10);
			start.IsDropDownOpen = false;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(new DateTime(2024, 3, 10), series.HistoricalStartDate!.Value.Date);

			foreach (var (command, months) in new[]
			{
				(series.SetHistoricalRangeThreeMonthsCommand, 3),
				(series.SetHistoricalRangeOneYearCommand, 12),
				(series.SetHistoricalRangeFiveYearsCommand, 60),
			})
			{
				command.Execute(null);
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(today.AddMonths(-months), series.HistoricalStartDate!.Value.Date);
				Assert.Equal(today, series.HistoricalEndDate!.Value.Date);
				Assert.Equal(today.AddMonths(-months), start.SelectedDate);
				Assert.Equal(today, end.SelectedDate);
			}
			end.SelectedDate = null;
			Assert.Null(series.HistoricalEndDate);
			Assert.Empty(bindings.Errors);
		}
		finally
		{
			window.Close();
		}
	}

	private static ServiceProvider CreateProvider()
	{
		var services = new ServiceCollection();
		var config = new KyoshinEewViewerConfiguration();
		config.Update.Enable = false;
		services.AddSingleton(config);
		services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
		services.AddKyoshinEewViewer();
		var provider = services.BuildServiceProvider();
		ServiceLocator.SetProvider(provider);
		return provider;
	}

	private static void AssertInside(Control child, Control parent)
	{
		var position = child.TranslatePoint(default, parent)!.Value;
		Assert.True(position.X >= -0.01 && position.Y >= -0.01 &&
			position.X + child.Bounds.Width <= parent.Bounds.Width + 0.01 &&
			position.Y + child.Bounds.Height <= parent.Bounds.Height + 0.01,
			$"{child.Name} is outside {parent.Name}: {position}, {child.Bounds}");
	}
}
