using Avalonia.Data.Converters;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.Earthquake.Converters;

public sealed class HistoricalDateConverter : IValueConverter
{
	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is DateTimeOffset date ? date.Date : null;

	public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is DateTime date ? new DateTimeOffset(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified)) : null;
}
