using Avalonia.Data.Converters;
using KyoshinEewViewer.Localization;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Converters;

public class EewTitleConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is not int serialNo)
			return string.Empty;

		var key = Equals(parameter, "final") ? "EewFinalTitleFormat" : "EewTitleFormat";
		return string.Format(culture, LocalizedExtension.Get(key), serialNo);
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
