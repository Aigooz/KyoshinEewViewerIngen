using Avalonia.Markup.Xaml;
using Avalonia.Controls;
using Avalonia.Data;
using System;
using System.Collections.Concurrent;
using System.Globalization;

namespace KyoshinEewViewer.Localization;

public class LocalizedExtension(string key) : MarkupExtension
{
	private static readonly ConcurrentDictionary<string, LocalizedValue> Values = new(StringComparer.Ordinal);

	public string Key { get; } = key;

	public override object ProvideValue(IServiceProvider serviceProvider)
		=> new Avalonia.Data.Binding(nameof(LocalizedValue.Value))
		{
			Source = GetValue(Key),
			Mode = Avalonia.Data.BindingMode.OneWay,
		};

	public static string Get(string key)
		=> Properties.Resources.ResourceManager.GetString(key, Properties.Resources.Culture ?? CultureInfo.CurrentUICulture) ?? key;

	public static LocalizedValue GetValue(string key)
		=> Values.GetOrAdd(key, static resourceKey => new LocalizedValue(resourceKey));

	public static TextBlock CreateTextBlock(string key)
	{
		var textBlock = new TextBlock();
		textBlock.Bind(TextBlock.TextProperty, new Binding(nameof(LocalizedValue.Value))
		{
			Source = GetValue(key),
			Mode = BindingMode.OneWay,
		});
		return textBlock;
	}

	internal static void RefreshValues()
	{
		foreach (var value in Values.Values)
			value.Refresh();
	}
}
