using Avalonia.Data.Converters;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.ShakeDetectionVerifier.Converters;

public class ShakeEventValueToStringConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is bool isConfirmed)
			return LocalizedExtension.Get(isConfirmed ? "ShakeVerifierConfirmed" : "ShakeVerifierUnconfirmed");

		if (value is KyoshinEventLevel level)
		{
			var key = level switch
			{
				KyoshinEventLevel.Weaker => "ShakeLevelWeaker",
				KyoshinEventLevel.Weak => "ShakeLevelWeak",
				KyoshinEventLevel.Medium => "ShakeLevelMedium",
				KyoshinEventLevel.Strong => "ShakeLevelStrong",
				KyoshinEventLevel.Stronger => "ShakeLevelStronger",
				_ => "Unknown",
			};
			return LocalizedExtension.Get(key);
		}

		return value?.ToString() ?? string.Empty;
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
