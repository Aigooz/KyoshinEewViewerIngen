using Avalonia.Data.Converters;
using DmdataSharp.Redundancy;
using KyoshinEewViewer.Localization;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Services.TelegramPublishers.Dmdata.Converters;

/// <summary>
/// RedundancyStatusを日本語文字列に変換するコンバーター
/// </summary>
public class RedundancyStatusToStringConverter : IValueConverter
{
	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is not RedundancyStatus status)
			return LocalizedExtension.Get("DmdataRedundancyUnknown");

		return status switch
		{
			RedundancyStatus.FullyConnected => LocalizedExtension.Get("DmdataRedundancyFullyConnected"),
			RedundancyStatus.PartiallyConnected => LocalizedExtension.Get("DmdataRedundancyPartiallyConnected"),
			RedundancyStatus.Disconnected => LocalizedExtension.Get("DmdataRedundancyDisconnected"),
			_ => LocalizedExtension.Get("DmdataRedundancyUnknown"),
		};
	}

	public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
