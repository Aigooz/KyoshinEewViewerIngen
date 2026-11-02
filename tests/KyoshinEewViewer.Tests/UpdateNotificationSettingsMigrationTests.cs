using KyoshinEewViewer;
using KyoshinEewViewer.Core.Models;

namespace KyoshinEewViewer.Tests;

public sealed class UpdateNotificationSettingsMigrationTests
{
	[Fact]
	public void MigrationDisablesExistingReminderPreferenceOnce()
	{
		var config = new KyoshinEewViewerConfiguration();
		config.Update.NotifyOnUpdateAvailable = true;

		Assert.True(ConfigurationLoader.MigrateSettings(config));

		Assert.False(config.Update.NotifyOnUpdateAvailable);
		Assert.True(config.Update.UpdateReminderPreferenceMigrated);
		Assert.False(ConfigurationLoader.MigrateSettings(config));
	}

	[Fact]
	public void MigrationPreservesReminderPreferenceAfterFirstRun()
	{
		var config = new KyoshinEewViewerConfiguration();
		config.Update.UpdateReminderPreferenceMigrated = true;
		config.Update.NotifyOnUpdateAvailable = true;

		Assert.False(ConfigurationLoader.MigrateSettings(config));

		Assert.True(config.Update.NotifyOnUpdateAvailable);
	}
}
