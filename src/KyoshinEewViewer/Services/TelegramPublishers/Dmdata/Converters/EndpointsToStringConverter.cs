using Avalonia.Data.Converters;
using DmdataSharp;
using KyoshinEewViewer.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KyoshinEewViewer.Services.TelegramPublishers.Dmdata.Converters;

/// <summary>
/// エンドポイント配列を改行区切り文字列に変換するコンバーター
/// </summary>
public class EndpointsToStringConverter : IValueConverter
{
	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		if (value is not string[] endpoints)
			return LocalizedExtension.Get("DmdataEndpointNone");

		if (endpoints.Length == 0)
			return LocalizedExtension.Get("DmdataEndpointNone");

		var displayNames = endpoints.Select(endpoint => endpoint switch
		{
			var value when value == DmdataV2SocketEndpoints.Global => LocalizedExtension.Get("DmdataEndpointGlobal"),
			var value when value == DmdataV2SocketEndpoints.Tokyo => LocalizedExtension.Get("DmdataEndpointTokyo"),
			var value when value == DmdataV2SocketEndpoints.Osaka => LocalizedExtension.Get("DmdataEndpointOsaka"),
			_ => endpoint,
		});

		return string.Join(", ", displayNames);
	}

	public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();
}
