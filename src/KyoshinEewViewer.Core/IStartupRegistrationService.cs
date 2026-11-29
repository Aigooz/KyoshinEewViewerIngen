namespace KyoshinEewViewer.Core;

public interface IStartupRegistrationService
{
	bool IsEnabled { get; }
	void SetEnabled(bool enabled);
}
