using System.Globalization;
using System.Text.Json;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Qzss.Converters;
using KyoshinEewViewer.Series.ObservationPointEditor.Models;

namespace KyoshinEewViewer.Tests;

public class LocalizationTests
{
	private static readonly string[] NewlyLocalizedKeys =
	[
		"KyoshinColorSampleDescription",
		"ObservationEditorMousePositionUnavailable",
		"QzssLegacyEewDescription",
		"ResetMultiWindowTitle",
		"ResetMultiWindowConfirm",
		"SoundFilePickerTitle",
		"ThemeMapSection",
		"VoicevoxSpeakersNotLoaded",
		"WorkflowSelectTrigger",
		"WorkflowUrgencyLow",
		"WorkflowUrgencyNormal",
		"WorkflowUrgencyCritical",
		"EewPointForecastTitle",
		"SeriesDetail_kyoshin-monitor",
		"SeriesDetail_earthquake",
		"SeriesDetail_tsunami",
		"SeriesDetail_radar",
		"SeriesDetail_qzss",
		"SeriesDetail_typhoon",
		"SeriesDetail_lightning",
		"SeriesDetail_observation-point-editor",
		"SeriesDetail_shake-detection-verifier",
		"SettingPage_Earthquake",
		"SettingPage_Eew",
		"SettingPage_KyoshinMonitor",
		"SettingPage_MapIcons",
		"SettingPage_ObservationPoints",
		"SettingPage_Radar",
		"SettingPage_Tsunami",
		"SoundCategoryTest",
		"SoundCategoryKyoshinMonitor",
		"SoundCategoryEarthquake",
		"SoundCategoryTsunami",
		"SoundCategoryQzss",
		"SoundCategoryLightning",
		"SoundCategoryEew",
		"SoundTestName",
		"SoundTestDescription",
		"SoundEarthquakeUpdated",
		"SoundEarthquakeIntensityUpdated",
		"SoundEarthquakeTrainingUpdated",
		"SoundEarthquakeIntensityDescription",
		"SoundKyoshinWeak",
		"SoundKyoshinMedium",
		"SoundKyoshinStrong",
		"SoundKyoshinStronger",
		"SoundKyoshinDescription",
		"SoundKyoshinIntensityDescription",
		"SoundEewReceived",
		"SoundEewFirstReceived",
		"SoundEewFinalReceived",
		"SoundEewCanceled",
		"SoundEewWarning",
		"SoundEewIntensityDescription",
		"SoundEewFirstIntensityDescription",
		"SoundEewWarningDescription",
		"SoundTsunamiNew",
		"SoundTsunamiUpgrade",
		"SoundTsunamiDowngrade",
		"SoundTsunamiUpdated",
		"SoundTsunamiNewDescription",
		"SoundTsunamiUpgradeDescription",
		"SoundTsunamiDowngradeDescription",
		"SoundTsunamiUpdatedDescription",
		"SoundQzssReceived",
		"SoundQzssGroupAdded",
		"SoundQzssNankaiCompleted",
		"SoundQzssReceivedDescription",
		"SoundQzssGroupAddedDescription",
		"SoundQzssNankaiCompletedDescription",
		"SoundLightningArrival",
		"EewIntensityUnknown",
		"HistoricalTsunamiAllAreasCleared",
		"HistoricalMinimumMagnitude",
		"HistoricalMagnitudeAll",
		"HistoricalMagnitude1",
		"HistoricalMagnitude2",
		"HistoricalMagnitude3",
		"HistoricalMagnitude4",
		"HistoricalMagnitude5",
		"HistoricalMagnitude6",
		"HistoricalMagnitude7",
		"HistoricalMagnitude8",
		"HistoricalMagnitude9",
		"TsunamiNoneAll",
		"QzssTcp",
	];

	[Fact]
	public void LanguageDefaultsToJapaneseForExistingConfigurations()
	{
		var config = JsonSerializer.Deserialize<KyoshinEewViewerConfiguration>("{}")!;

		Assert.Equal("ja", config.Language);
	}

	[Theory]
	[InlineData("ja-JP", "地震情報の更新", "最大震度")]
	[InlineData("zh-Hans", "地震信息更新", "最大震度")]
	public void SoundSettingsNamesAndDescriptionsFollowUiCulture(string cultureName, string expectedName, string expectedDescription)
	{
		var previousCulture = Properties.Resources.Culture;
		try
		{
			Properties.Resources.Culture = new CultureInfo(cultureName);
			var sound = new KyoshinEewViewer.Services.Sound(null!, new("Earthquake", "地震情報"), "Updated", "日本語の名前", "日本語の説明", null);

			Assert.Equal(expectedName, sound.LocalizedDisplayName);
			Assert.Contains(expectedDescription, sound.LocalizedDescription);
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Theory]
	[InlineData("ja-JP", "表示言語", "外観･基本設定")]
	[InlineData("zh-Hans", "显示语言", "外观与基本设置")]
	public void ResourcesFollowUiCulture(string cultureName, string expectedLanguage, string expectedSettings)
	{
		var previousCulture = Properties.Resources.Culture;
		try
		{
			Properties.Resources.Culture = new CultureInfo(cultureName);

			Assert.Equal(expectedLanguage, LocalizedExtension.Get("Language"));
			Assert.Equal(expectedSettings, LocalizedExtension.Get("SettingsGeneral"));
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Fact]
	public void RecentlyAddedResourcesAreTranslatedInBothLanguages()
	{
		var previousCulture = Properties.Resources.Culture;
		try
		{
			var japaneseResources = Properties.Resources.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
			var chineseResources = Properties.Resources.ResourceManager.GetResourceSet(new CultureInfo("zh-Hans"), true, false)!;

			Properties.Resources.Culture = new CultureInfo("ja-JP");
			var japanese = NewlyLocalizedKeys.ToDictionary(key => key, LocalizedExtension.Get);
			Properties.Resources.Culture = new CultureInfo("zh-Hans");
			foreach (var key in NewlyLocalizedKeys)
			{
				Assert.False(string.IsNullOrWhiteSpace(japaneseResources.GetString(key)));
				Assert.False(string.IsNullOrWhiteSpace(chineseResources.GetString(key)));
				Assert.NotEqual(key, japanese[key]);
				var chinese = LocalizedExtension.Get(key);
				Assert.NotEqual(key, chinese);
				Assert.Equal(chineseResources.GetString(key), chinese);
			}
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Theory]
	[InlineData("ja-JP")]
	[InlineData("zh-Hans")]
	public void DateAndTimeResourcesFormatWithoutLiteralFormatTokens(string cultureName)
	{
		var culture = new CultureInfo(cultureName);
		var previousCulture = Properties.Resources.Culture;
		var timestamp = new DateTime(2026, 10, 4, 6, 7, 0);
		var keys = new (string Key, string ExpectedFragment)[]
		{
			("QzssDateFormatPublished", "07"),
			("QzssDateFormatDay", "04"),
			("QzssDateFormatHour", "06"),
			("QzssDateFormatTime", "07"),
			("QzssDateFormatReportPublished", "07"),
			("TsunamiReportDateFormat", "07"),
			("TsunamiValidUntilFormat", "07"),
			("EarthquakeUpdatedFormat", "07"),
			("TsunamiStationDateFormat", "07"),
			("TsunamiStationTimeFormat", "07"),
			("TsunamiExpiresFormat", "07"),
		};

		try
		{
			Properties.Resources.Culture = culture;
			foreach (var (key, expectedFragment) in keys)
			{
				var formatted = string.Format(culture, LocalizedExtension.Get(key), timestamp);
				Assert.Contains(expectedFragment, formatted);
				Assert.DoesNotContain("HH", formatted);
				Assert.DoesNotContain("mm", formatted);
				Assert.DoesNotContain("{0", formatted);
			}
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Theory]
	[InlineData("ja-JP", "2 秒ごと", "再生速度: 1.5 倍")]
	[InlineData("zh-Hans", "每 2 秒", "播放速度：1.5 倍")]
	public void NumericResourcesFormatForBothLanguages(string cultureName, string expectedInterval, string expectedSpeed)
	{
		var culture = new CultureInfo(cultureName);
		var previousCulture = Properties.Resources.Culture;
		try
		{
			Properties.Resources.Culture = culture;

			Assert.Equal(expectedInterval, string.Format(culture, LocalizedExtension.Get("KyoshinSecondsFormat"), 2));
			Assert.Equal(expectedSpeed, string.Format(culture, LocalizedExtension.Get("PlaybackSpeedFormat"), 1.5));
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Theory]
	[InlineData("ja-JP")]
	[InlineData("zh-Hans")]
	public void NewObservationPointDataDoesNotDependOnUiLanguage(string cultureName)
	{
		var previousCulture = Properties.Resources.Culture;
		try
		{
			Properties.Resources.Culture = new CultureInfo(cultureName);
			var point = new ObservationPointEditorModel().CreateNewObservationPoint();

			Assert.Equal("新規観測点", point.Name);
			Assert.Equal("未設定", point.Region);
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}

	[Theory]
	[InlineData("ja-JP", "北海道その他の市町村", "北海道その他の河川", "沖縄県その他の河川", "東北地方のその他の河川", "予約済み (42)", "その他 (-123456)", "不明")]
	[InlineData("zh-Hans", "北海道其他市町村", "北海道其他河流", "冲绳县其他河流", "东北地区的其他河流", "已预留 (42)", "其他 (-123456)", "未知")]
public void QzssAreaLabelsFollowUiCulture(string cultureName, string municipality, string river, string okinawaRiver, string regionalRiver, string reservedCode, string fallbackCode, string unknown)
	{
		var previousCulture = Properties.Resources.Culture;
		var converter = new DCReportConverters();
		try
		{
			var culture = new CultureInfo(cultureName);
			Properties.Resources.Culture = culture;

			Assert.Equal(municipality, converter.Convert(199999, typeof(string), "AreaInformationCity", culture));
			Assert.Equal(river, converter.Convert(19999999999L, typeof(string), "AreaFloodForecast", culture));
			Assert.Equal(okinawaRiver, converter.Convert(809999999999L, typeof(string), "AreaFloodForecast", culture));
			Assert.Equal(regionalRiver, converter.Convert(829999999999L, typeof(string), "AreaFloodForecast", culture));
			Assert.Equal(fallbackCode, converter.Convert(-123456, typeof(string), "AreaInformationCity", culture));
			Assert.Equal(unknown, converter.Convert(null, typeof(string), "Volcano", culture));
			Assert.Equal(reservedCode, DCReportConverters.GetNPTCoastalRegionText(42));
			Assert.Equal(unknown, DCReportConverters.GetReferenceTimeTypeText((KyoshinEewViewer.DCReportParser.Jma.ReferenceTimeType)255));
		}
		finally
		{
			Properties.Resources.Culture = previousCulture;
		}
	}
}
