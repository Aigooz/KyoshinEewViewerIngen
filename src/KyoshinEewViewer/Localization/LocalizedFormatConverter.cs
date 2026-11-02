using Avalonia.Data.Converters;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Localization;

public sealed class LocalizedFormatConverter : IValueConverter
{
	public static LocalizedFormatConverter Instance { get; } = new();

	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (parameter is not string resourceKey)
			return value?.ToString() ?? string.Empty;

		var uiCulture = Properties.Resources.Culture ?? CultureInfo.CurrentUICulture;
		return string.Format(uiCulture, LocalizedExtension.Get(resourceKey), value);
	}

	public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> Avalonia.Data.BindingOperations.DoNothing;
}
