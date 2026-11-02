using Avalonia.Data.Converters;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Converters;

public class EewWarningSourceToStringConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is not EewWarningAreas warningAreas)
			return string.Empty;

		return string.Format(culture, LocalizedExtension.Get("EewWarningSourceFormat"), warningAreas.DisplaySource, warningAreas.SerialNo);
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
