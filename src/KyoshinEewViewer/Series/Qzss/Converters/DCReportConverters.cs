using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using KyoshinEewViewer.DCReportParser;
using KyoshinEewViewer.DCReportParser.Jma;
using KyoshinEewViewer.Localization;
using KyoshinMonitorLib;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Series.Qzss.Converters;

public class DCReportConverters : IValueConverter
{
	private static readonly string[] PrefectureNames =
	[
		"北海道", "青森県", "岩手県", "宮城県", "秋田県", "山形県", "福島県", "茨城県", "栃木県", "群馬県",
		"埼玉県", "千葉県", "東京都", "神奈川県", "新潟県", "富山県", "石川県", "福井県", "山梨県", "長野県",
		"岐阜県", "静岡県", "愛知県", "三重県", "滋賀県", "京都府", "大阪府", "兵庫県", "奈良県", "和歌山県",
		"鳥取県", "島根県", "岡山県", "広島県", "山口県", "徳島県", "香川県", "愛媛県", "高知県", "福岡県",
		"佐賀県", "長崎県", "熊本県", "大分県", "宮崎県", "鹿児島県", "沖縄県",
	];
	private static readonly string[] ChinesePrefectureNames =
	[
		"北海道", "青森县", "岩手县", "宫城县", "秋田县", "山形县", "福岛县", "茨城县", "栃木县", "群马县",
		"埼玉县", "千叶县", "东京都", "神奈川县", "新潟县", "富山县", "石川县", "福井县", "山梨县", "长野县",
		"岐阜县", "静冈县", "爱知县", "三重县", "滋贺县", "京都府", "大阪府", "兵库县", "奈良县", "和歌山县",
		"鸟取县", "岛根县", "冈山县", "广岛县", "山口县", "德岛县", "香川县", "爱媛县", "高知县", "福冈县",
		"佐贺县", "长崎县", "熊本县", "大分县", "宫崎县", "鹿儿岛县", "冲绳县",
	];

	public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> parameter switch
		{
			"ReportClassification" => value switch
			{
				ReportClassification.Maximum => LocalizedExtension.Get("QzssReportClassificationMaximum"),
				ReportClassification.Priority => LocalizedExtension.Get("QzssReportClassificationPriority"),
				ReportClassification.Regular => LocalizedExtension.Get("QzssReportClassificationRegular"),
				ReportClassification.TrainingOrTest => LocalizedExtension.Get("QzssReportDrillTestShort"),
				_ => Format("QzssReportInformationOtherCode", value)
			},
			"ReportClassificationLong" => value switch
			{
				ReportClassification.Maximum => LocalizedExtension.Get("QzssReportClassificationMaximum"),
				ReportClassification.Priority => LocalizedExtension.Get("QzssReportClassificationPriority"),
				ReportClassification.Regular => LocalizedExtension.Get("QzssReportClassificationRegular"),
				ReportClassification.TrainingOrTest => LocalizedExtension.Get("QzssReportDrillTest"),
				_ => Format("QzssReportInformationOtherCode", value)
			},
			"InformationType" => value switch
			{
				InformationType.Issue => LocalizedExtension.Get("QzssReportPublished"),
				InformationType.Cancellation => LocalizedExtension.Get("QzssReportCancel"),
				InformationType.Correction => LocalizedExtension.Get("QzssReportCorrection"),
				_ => "-",
			},
			"EewSeismicIntensity" => EewSeismicIntensityToJmaIntensity(value),
			"SeismicIntensity" => value switch
			{
				SeismicIntensity.Int4 => JmaIntensity.Int4,
				SeismicIntensity.Int5Lower => JmaIntensity.Int5Lower,
				SeismicIntensity.Int5Upper => JmaIntensity.Int5Upper,
				SeismicIntensity.Int6Lower => JmaIntensity.Int6Lower,
				SeismicIntensity.Int6Upper => JmaIntensity.Int6Upper,
				SeismicIntensity.Int7 => JmaIntensity.Int7,
				_ => JmaIntensity.Unknown,
			},
			"Magnitude" => value switch
			{
				(byte)127 => LocalizedExtension.Get("QzssReportMagnitudeUnknown"),
				(byte)101 => LocalizedExtension.Get("QzssReportMagnitudeHuge"),
				byte m => $"M{m / 10.0:F1}",
				_ => throw new NotImplementedException($"不明な Magnitude {value}")
			},
			"InformationSerialCode" => value switch
			{
				InformationSerialCode.InvestigatingA => LocalizedExtension.Get("QzssReportInvestigatingEarthquake"),
				InformationSerialCode.InvestigatingB => LocalizedExtension.Get("QzssReportStateInvestigatingB"),
				InformationSerialCode.InvestigatingC => LocalizedExtension.Get("QzssReportInvestigatingObservation"),
				InformationSerialCode.HugeEarthquakeWarning => LocalizedExtension.Get("QzssReportStateHugeWarning"),
				InformationSerialCode.HugeEarthquakeCaution => LocalizedExtension.Get("QzssReportStateHugeCaution"),
				InformationSerialCode.InvestigateEnded => LocalizedExtension.Get("QzssReportInvestigationEnded"),
				_ => LocalizedExtension.Get("QzssReportOther")
			},
			"TsunamiWarningCode" => value switch
			{
				(byte)1 => LocalizedExtension.Get("QzssReportNoTsunami"),
				(byte)2 => LocalizedExtension.Get("QzssReportWarningCleared"),
				(byte)3 => LocalizedExtension.Get("QzssReportTsunamiWarning"),
				(byte)4 or (byte)5 => LocalizedExtension.Get("QzssReportTsunamiMajorWarning"),
				(byte)15 => LocalizedExtension.Get("QzssReportTsunamiOtherWarning"),
				_ => Format("QzssReportInformationOtherCode", value),
			},
			"ReferenceTimeType" => value is ReferenceTimeType referenceTimeType ? GetReferenceTimeTypeText(referenceTimeType, LocalizedExtension.Get("QzssReportInformationNone")) : LocalizedExtension.Get("QzssReportInformationNone"),
			"Epicenter" => value switch {
				0 => LocalizedExtension.Get("QzssReportInformationNone"),
				int v => CsvDictionary.AreaEpicenter.TryGetValue(v, out var area) ? area : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"Volcano" => value switch
			{
				int v => CsvDictionary.PointVolcano.TryGetValue(v, out var volcano) ? volcano : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"VolcanicWarningCode" => value switch
			{
				(byte)127 => LocalizedExtension.Get("QzssReportOther"),
				byte v => CsvDictionary.VolcanicWarning.TryGetValue(v, out var volcanicWarning) ? volcanicWarning : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"Marine" => value switch
			{
				10000 => LocalizedExtension.Get("QzssReportOther"),
				int v => CsvDictionary.AreaMarineJ.TryGetValue(v, out var marine) ? marine : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"MarineWarningCode" => value switch
			{
				(byte)31 => LocalizedExtension.Get("QzssReportOther"),
				byte v => CsvDictionary.MarineWarning.TryGetValue(v, out var marineWarning) ? marineWarning : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"EewSeismicIntensityToForegroundColor" => GetColorFromIntensity(EewSeismicIntensityToJmaIntensity(value), true),
			"EewSeismicIntensityToBackgroundColor" => GetColorFromIntensity(EewSeismicIntensityToJmaIntensity(value), false),
			"IntensityToBackgroundColor" => GetColorFromIntensity(value is JmaIntensity i ? i : JmaIntensity.Error, false),
			"IntensityToForegroundColor" => GetColorFromIntensity(value is JmaIntensity i ? i : JmaIntensity.Error, true),
			"TsunamiArea" => value switch
			{
				990 => LocalizedExtension.Get("QzssReportReserved"),
				1000 => LocalizedExtension.Get("QzssReportOther"),
				int v => CsvDictionary.AreaTsunami.TryGetValue(v, out var name) ? name : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"WeatherDisasterSubCategory" => value switch
			{
				(byte)1 => LocalizedExtension.Get("QzssReportWeatherViolentSnow"),
				(byte)2 => LocalizedExtension.Get("QzssReportWeatherHeavyRain"),
				(byte)3 => LocalizedExtension.Get("QzssReportWeatherViolentWind"),
				(byte)4 => LocalizedExtension.Get("QzssReportWeatherHeavySnow"),
				(byte)5 => LocalizedExtension.Get("QzssReportWeatherHighWaves"),
				(byte)6 => LocalizedExtension.Get("QzssReportWeatherStormSurge"),
				(byte)7 => LocalizedExtension.Get("QzssReportWeatherAllWarnings"),
				(byte)21 => LocalizedExtension.Get("QzssReportWeatherShortIntenseRain"),
				(byte)22 => LocalizedExtension.Get("QzssReportWeatherTornado"),
				(byte)23 => LocalizedExtension.Get("QzssReportWeatherLandslide"),
				(byte)31 => LocalizedExtension.Get("QzssReportWeatherOtherElement"),
				byte b => Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"AreaForecastLocalM" => value switch
			{
				500000 => LocalizedExtension.Get("QzssReportOther"),
				int v => CsvDictionary.AreaForecastLocalM.TryGetValue(v, out var name) ? name : Format("QzssReportInformationOtherCode", v),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TsunamigenicPotential" => value switch
			{
				(byte)0 => LocalizedExtension.Get("QzssReportTsunamigenicNone"),
				(byte)1 => LocalizedExtension.Get("QzssReportTsunamigenicWide"),
				(byte)2 => LocalizedExtension.Get("QzssReportTsunamigenicRegional"),
				(byte)3 => LocalizedExtension.Get("QzssReportTsunamigenicNearSource"),
				(byte)4 => LocalizedExtension.Get("QzssReportTsunamigenicLocalLow"),
				byte b => Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"NPTCoastalRegionArea" => value is byte areaCode ? GetNPTCoastalRegionAreaText(areaCode) : LocalizedExtension.Get("IntensityThemeUnknown"),
			"NPTCoastalRegion" => value is byte regionCode ? GetNPTCoastalRegionText(regionCode) : LocalizedExtension.Get("IntensityThemeUnknown"),
			"AreaInformationCity" => value switch
			{
				int i when IsOtherMunicipalityCode(i) => Format("QzssReportOtherMunicipality", GetPrefectureName(i / 100000 - 1)),
				int i => CsvDictionary.AreaInformationCity.TryGetValue(i, out var name) ? name : Format("QzssReportInformationOtherCode", i),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"AshFallWarningType" => value switch
			{
				(byte)1 => LocalizedExtension.Get("QzssReportAshFallQuick"),
				(byte)2 => LocalizedExtension.Get("QzssReportAshFallDetailed"),
				byte b => Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"AshFallWarningTypeFormatted" => Format("QzssEachAreaFormat", Convert(value, targetType, "AshFallWarningType", culture)),
			"AshFallWarningColor" => value switch
			{
				(byte)1 => GetColorFromKey("AshfallLight"),
				(byte)2 => GetColorFromKey("AshfallModerate"),
				(byte)3 => GetColorFromKey("AshfallHeavy"),
				(byte)4 => GetColorFromKey("SmallVolcanicBombFall"),
				_ => GetColorFromKey("AshfallLight"),
			},
			"AshFallWarningForegroundColor" => value switch
			{
				(byte)1 => GetColorFromKey("AshfallLightForeground"),
				(byte)2 => GetColorFromKey("AshfallModerateForeground"),
				(byte)3 => GetColorFromKey("AshfallHeavyForeground"),
				(byte)4 => GetColorFromKey("SmallVolcanicBombFallForeground"),
				_ => GetColorFromKey("AshfallLightForeground"),
			},
			"AshFallWarningCode" => value switch
			{
				(byte)1 => LocalizedExtension.Get("QzssReportAshFallLight"),
				(byte)2 => LocalizedExtension.Get("QzssReportAshFallModerate"),
				(byte)3 => LocalizedExtension.Get("QzssReportAshFallHeavy"),
				(byte)4 => LocalizedExtension.Get("QzssReportAshFallSmallBombs"),
				byte b => Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"AreaFloodForecast" => value switch
			{
				long i when IsOtherPrefectureRiverCode(i) => Format("QzssReportOtherRiver", GetPrefectureName((int)(i / 10000000000L) - 1)),
				819999999999 => Format("QzssReportOtherRiver", GetPrefectureName(0)),
				809999999999 => Format("QzssReportOtherRiver", GetPrefectureName(46)),
				long i when IsOtherRegionalRiverCode(i) => Format("QzssReportRegionalOtherRiver", GetRiverRegionName((int)(i / 10000000000L))),
				long i => CsvDictionary.AreaFloodForecast.TryGetValue(i, out var name) ? name : Format("QzssReportInformationOtherCode", i),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"FloodWarningColor" => value switch
			{
				(byte)1 => GetColorFromKey("DockTitleBackgroundColor"),
				(byte)2 => GetColorFromKey("TsunamiAdvisoryColor"),
				(byte)3 => GetColorFromKey("TsunamiWarningColor"),
				(byte)4 => GetColorFromKey("TsunamiMajorWarningColor"),
				byte b => GetColorFromKey("DockTitleBackgroundColor"),
				_ => GetColorFromKey("DockTitleBackgroundColor"),
			},
			"FloodWarningForegroundColor" => value switch
			{
				(byte)1 => GetColorFromKey("SubForegroundColor"),
				(byte)2 => GetColorFromKey("TsunamiAdvisoryForegroundColor"),
				(byte)3 => GetColorFromKey("TsunamiWarningForegroundColor"),
				(byte)4 => GetColorFromKey("TsunamiMajorWarningForegroundColor"),
				byte b => GetColorFromKey("DockTitleForeground"),
				_ => GetColorFromKey("SubForegroundColor"),
			},
			"FloodWarningLevel" => value switch
			{
				(byte)1 => LocalizedExtension.Get("QzssReportFloodCleared"),
				(byte)2 => LocalizedExtension.Get("QzssReportFloodWarning"),
				(byte)3 => LocalizedExtension.Get("QzssReportFloodDanger"),
				(byte)4 => LocalizedExtension.Get("QzssReportFloodOccurred"),
				byte b => Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TyphoonScale" => value switch
			{
				(byte)0 => "-",
				byte b => GetTyphoonScaleText(b) ?? Format("QzssReportInformationOtherCode", value),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TyphoonIntensity" => value switch
			{
				(byte)0 => "-",
				byte b => GetTyphoonIntensityText(b) ?? Format("QzssReportInformationOtherCode", b),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TyphoonMaximumWindSpeed" => value switch
			{
				(byte)0 => LocalizedExtension.Get("IntensityThemeUnknown"),
				byte b => b.ToString(),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TyphoonMaximumWindSpeedHasValue" => value switch
			{
				(byte)0 => false,
				byte => true,
				_ => false,
			},
			"TyphoonMaximumWindGustSpeed" => value switch
			{
				(byte)0 => LocalizedExtension.Get("IntensityThemeUnknown"),
				byte b => b.ToString(),
				_ => LocalizedExtension.Get("IntensityThemeUnknown"),
			},
			"TyphoonMaximumWindGustSpeedHasValue" => value switch
			{
				(byte)0 => false,
				byte => true,
				_ => false,
			},
			"TyphoonReferenceTimeType" => value is ReferenceTimeType typhoonReferenceTimeType ? GetReferenceTimeTypeText(typhoonReferenceTimeType) : LocalizedExtension.Get("IntensityThemeUnknown"),
			_ => throw new NotImplementedException($"不明な targetType {targetType}")
		};

	/// <summary>
	/// 台風の大きさカテゴリ文字列を取得する。該当なし(0または未知の値)の場合は null を返す
	/// </summary>
	public static string? GetTyphoonScaleText(byte scale) => scale switch
	{
		1 => LocalizedExtension.Get("QzssReportTyphoonLarge"),
		2 => LocalizedExtension.Get("QzssReportTyphoonVeryLarge"),
		_ => null,
	};

	/// <summary>
	/// 台風の強さカテゴリ文字列を取得する。該当なし(0または未知の値)の場合は null を返す
	/// </summary>
	public static string? GetTyphoonIntensityText(byte intensity) => intensity switch
	{
		1 => LocalizedExtension.Get("QzssReportTyphoonStrong"),
		2 => LocalizedExtension.Get("QzssReportTyphoonVeryStrong"),
		3 => LocalizedExtension.Get("QzssReportTyphoonViolent"),
		_ => null,
	};

	/// <summary>
	/// 基準時刻種別の文字列を取得する
	/// </summary>
	/// <param name="unknownText">未知の種別の場合に返す文字列</param>
	public static string GetReferenceTimeTypeText(ReferenceTimeType type, string? unknownText = null) => type switch
	{
		ReferenceTimeType.Analysis => LocalizedExtension.Get("QzssReportReferenceLive"),
		ReferenceTimeType.Estimate => LocalizedExtension.Get("QzssReportReferenceEstimated"),
		ReferenceTimeType.Forecast => LocalizedExtension.Get("QzssReportReferenceForecast"),
		_ => unknownText ?? LocalizedExtension.Get("IntensityThemeUnknown"),
	};

	/// <summary>
	/// 北西太平洋津波の予報地点が属する沿岸地域名を取得する
	/// </summary>
	public static string GetNPTCoastalRegionAreaText(byte code) => code switch
	{
		1 or 2 or 66 or 67 => "カムチャツカ半島東海岸",
		3 or 4 => "千島列島",
		5 or 6 or 7 or (>= 68 and <= 70) => "韓国南海岸",
		8 or (>= 71 and <= 74) => "台湾",
		>= 9 and <= 14 => "フィリピン東海岸",
		(>= 15 and <= 20) or 75 => "イリアンジャヤ北海岸",
		(>= 21 and <= 28) or 76 => "パプアニューギニア北海岸",
		29 or 30 => "マリアナ諸島",
		31 => "パラオ",
		>= 32 and <= 35 => "ミクロネシア",
		36 => "マーシャル諸島",
		37 or 38 or 39 or 77 => "ソロモン諸島北海岸",
		40 or 41 or (>= 78 and <= 82) => "ソロモン海",
		83 => "珊瑚海",
		>= 84 and <= 86 => "東シナ海沿岸",
		_ => Format("QzssReportUnknownCode", code),
	};

	/// <summary>
	/// 北西太平洋津波の予報地点名を取得する
	/// </summary>
	public static string GetNPTCoastalRegionText(byte code) => code switch
	{
		1 => "ウスト・カムチャツク",
		2 => "ペトロパブロフスク・カムチャツキー",
		3 => "セベロ・クリリスク",
		4 => "ウルップ島",
		5 => "釜山",
		6 => "蘆花島",
		7 => "西帰浦",
		8 => "花蓮",
		9 => "バスコ",
		10 => "パラナン",
		11 => "レガスピ",
		12 => "ラオアン",
		13 => "マドリッド",
		14 => "ダバオ",
		15 => "ベレベレ",
		16 => "パタニ",
		17 => "ソロン",
		18 => "マノクワリ",
		19 => "ワルサ",
		20 => "ジャヤプラ",
		21 => "バニモ",
		22 => "ウェワク",
		23 => "マダン",
		24 => "マヌス諸島",
		25 => "ラバウル",
		26 => "カビエン",
		27 => "キンベ",
		28 => "キエタ",
		29 => "グアム",
		30 => "サイパン",
		31 => "マラカル",
		32 => "ヤップ島",
		33 => "チューク島",
		34 => "ポンペイ島",
		35 => "コスラエ島",
		36 => "エニウェトク島",
		37 => "パンゴー",
		38 => "アウキ",
		39 => "キラキラ",
		40 => "ムンダ",
		41 => "ホニアラ",
		73 or (>= 42 and <= 65) or (>= 87 and <= 96) => Format("QzssReportReservedCode", code),
		66 => "カラギンスキー島",
		67 => "ニコリスコエ",
		68 => "統営",
		69 => "黒山島",
		70 => "済州島",
		71 => "基隆",
		72 => "台東",
		74 => "ホメル",
		75 => "ゲメ",
		76 => "ウラモナ",
		77 => "ガテレ",
		78 => "アムン",
		79 => "ファラマエ",
		80 => "ミシマ島",
		81 => "アロタウ",
		82 => "ラエ",
		83 => "ポートモレスビー",
		84 => "上海",
		85 => "舟山",
		86 => "温州",
		99 => Format("QzssReportUnknownCode", code),
		_ => Format("QzssReportInformationOtherCode", code),
	};

	private static bool IsOtherMunicipalityCode(int code)
		=> code % 100000 == 99999 && code / 100000 is >= 1 and <= 47;

	private static bool IsOtherPrefectureRiverCode(long code)
		=> code % 10000000000L == 9999999999L && code / 10000000000L is >= 1 and <= 47;

	private static bool IsOtherRegionalRiverCode(long code)
		=> code % 10000000000L == 9999999999L && code / 10000000000L is >= 82 and <= 89;

	private static string GetPrefectureName(int index)
		=> Properties.Resources.Culture?.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true
			? ChinesePrefectureNames[index]
			: PrefectureNames[index];

	private static string GetRiverRegionName(int code) => code switch
	{
		82 => LocalizedExtension.Get("QzssReportRegionTohoku"),
		83 => LocalizedExtension.Get("QzssReportRegionKanto"),
		84 => LocalizedExtension.Get("QzssReportRegionHokuriku"),
		85 => LocalizedExtension.Get("QzssReportRegionChubu"),
		86 => LocalizedExtension.Get("QzssReportRegionKinki"),
		87 => LocalizedExtension.Get("QzssReportRegionChugoku"),
		88 => LocalizedExtension.Get("QzssReportRegionShikoku"),
		89 => LocalizedExtension.Get("QzssReportRegionKyushu"),
		_ => code.ToString(CultureInfo.InvariantCulture),
	};

	private JmaIntensity EewSeismicIntensityToJmaIntensity(object? value)
		=> value switch
		{
			EewSeismicIntensity.Int0 => JmaIntensity.Int0,
			EewSeismicIntensity.Int1 => JmaIntensity.Int1,
			EewSeismicIntensity.Int2 => JmaIntensity.Int2,
			EewSeismicIntensity.Int3 => JmaIntensity.Int3,
			EewSeismicIntensity.Int4 => JmaIntensity.Int4,
			EewSeismicIntensity.Int5Lower => JmaIntensity.Int5Lower,
			EewSeismicIntensity.Int5Upper => JmaIntensity.Int5Upper,
			EewSeismicIntensity.Int6Lower => JmaIntensity.Int6Lower,
			EewSeismicIntensity.Int6Upper => JmaIntensity.Int6Upper,
			EewSeismicIntensity.Int7 => JmaIntensity.Int7,
			_ => JmaIntensity.Unknown,
		};

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotImplementedException();

	private static SolidColorBrush GetColorFromIntensity(JmaIntensity intensity, bool isForeground)
	{
		var attr = isForeground ? "Foreground" : "Background";
		return new SolidColorBrush((Color)(KyoshinEewViewerApp.Application?.FindResource($"{intensity}{attr}") ?? throw new NullReferenceException("震度色リソースを取得できません")));
	}
	private static SolidColorBrush GetColorFromKey(string key)
		=> new SolidColorBrush((Color)(KyoshinEewViewerApp.Application?.FindResource(key) ?? throw new NullReferenceException($"リソース {key} を取得できません")));

	private static string Format(string key, object? value)
		=> string.Format(CultureInfo.CurrentCulture, LocalizedExtension.Get(key), value);
}
