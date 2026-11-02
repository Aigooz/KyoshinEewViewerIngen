using Avalonia.Data.Converters;
using KyoshinEewViewer.Localization;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.Qzss.Converters;

public class GpsModeConverter : IValueConverter
{
	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value switch
		{
			"N" => LocalizedExtension.Get("GpsModeNoData"),
			"A" => LocalizedExtension.Get("GpsModeAutonomous"),
			"D" => LocalizedExtension.Get("GpsModeDifferential"),
			"E" => LocalizedExtension.Get("GpsModeEstimated"),
			_ => $"不明({value})",
		};

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
