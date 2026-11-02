using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace KyoshinEewViewer.Localization;

public sealed class LocalizedValue(string key) : INotifyPropertyChanged
{
	public string Key { get; } = key;
	public string Value => LocalizedExtension.Get(Key);

	public event PropertyChangedEventHandler? PropertyChanged;

	internal void Refresh()
		=> PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));

	public override string ToString() => Value;
}
