using Avalonia.Data.Converters;
using KyoshinEewViewer.Localization;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Converters;

public class AccuracyDetailToStringConverter : IValueConverter
{
	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is not int code)
			return LocalizedExtension.Get("Unknown");

		var key = parameter switch
		{
			"epicenter" or "depth" when code is >= 1 and <= 8 => $"AccuracyDetailEpicenterDepth{code}",
			"magnitude" when code is 2 or 3 or 4 or 5 or 6 or 8 => $"AccuracyDetailMagnitude{code}",
			"epicenter" or "depth" or "magnitude" when code == 0 => "Unknown",
			"epicenter" or "depth" or "magnitude" => "AccuracyUnknownFormat",
			_ => "AccuracyParameterMissing",
		};

		var format = LocalizedExtension.Get(key);
		return key == "AccuracyUnknownFormat"
			? string.Format(culture, format, code)
			: format;
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
