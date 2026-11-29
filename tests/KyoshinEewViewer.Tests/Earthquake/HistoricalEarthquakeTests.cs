using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.Series.Earthquake.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;

namespace KyoshinEewViewer.Tests.Earthquake;

public class HistoricalEarthquakeTests
{
	[Theory]
	[InlineData(JmaIntensity.Int1, "1")]
	[InlineData(JmaIntensity.Int2, "2")]
	[InlineData(JmaIntensity.Int3, "3")]
	[InlineData(JmaIntensity.Int4, "4")]
	[InlineData(JmaIntensity.Int5Lower, "A")]
	[InlineData(JmaIntensity.Int5Upper, "B")]
	[InlineData(JmaIntensity.Int6Lower, "C")]
	[InlineData(JmaIntensity.Int6Upper, "D")]
	[InlineData(JmaIntensity.Int7, "7")]
	public void HistoricalMinimumIntensityMapsToEqdbFilter(JmaIntensity intensity, string expectedCode)
	{
		Assert.Equal(expectedCode, EarthquakeSeries.GetJmaEqdbMinimumIntensityCode(intensity));
	}

	[Theory]
	[InlineData(JmaIntensity.Unknown)]
	[InlineData(JmaIntensity.Int0)]
	public void HistoricalMinimumIntensityWithoutEqdbFilterReturnsNull(JmaIntensity intensity)
	{
		Assert.Null(EarthquakeSeries.GetJmaEqdbMinimumIntensityCode(intensity));
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(4.9f, 5, false)]
	[InlineData(5.0f, 5, true)]
	[InlineData(6.8f, 5, true)]
	[InlineData(0, 5, false)]
	public void HistoricalMinimumMagnitudeFiltersEvents(float magnitude, int minimumMagnitude, bool expected)
	{
		var earthquake = new EarthquakeEvent("test") { Magnitude = magnitude };

		Assert.Equal(expected, EarthquakeSeries.MatchesHistoricalMagnitude(earthquake, minimumMagnitude));
	}

	[Fact]
	public void HistoricalFiltersCombineIntensityAndMagnitude()
	{
		var earthquake = new EarthquakeEvent("test")
		{
			Intensity = JmaIntensity.Int5Lower,
			Magnitude = 5.2f,
		};

		Assert.True(EarthquakeSeries.MatchesHistoricalFilters(earthquake, JmaIntensity.Int5Lower, 5));
		Assert.False(EarthquakeSeries.MatchesHistoricalFilters(earthquake, JmaIntensity.Int6Lower, 5));
		Assert.False(EarthquakeSeries.MatchesHistoricalFilters(earthquake, JmaIntensity.Int5Lower, 6));
	}

	[Fact]
	public void HistoricalRangeSplitsAtMonthBoundaries()
	{
		var ranges = EarthquakeSeries.SplitHistoricalRangeByMonth(
			new DateTime(2026, 7, 23),
			new DateTime(2026, 10, 23, 23, 59, 0));

		Assert.Collection(ranges,
			range => Assert.Equal((new DateTime(2026, 7, 23), new DateTime(2026, 7, 31, 23, 59, 0)), range),
			range => Assert.Equal((new DateTime(2026, 8, 1), new DateTime(2026, 8, 31, 23, 59, 0)), range),
			range => Assert.Equal((new DateTime(2026, 9, 1), new DateTime(2026, 9, 30, 23, 59, 0)), range),
			range => Assert.Equal((new DateTime(2026, 10, 1), new DateTime(2026, 10, 23, 23, 59, 0)), range));
	}

	[Fact]
	public void HistoricalRangeCanBeGroupedIntoLargerChunks()
	{
		var ranges = EarthquakeSeries.SplitHistoricalRangeByMonths(
			new DateTime(2026, 7, 23),
			new DateTime(2026, 10, 23, 23, 59, 0),
			3);

		Assert.Collection(ranges,
			range => Assert.Equal((new DateTime(2026, 7, 23), new DateTime(2026, 9, 30, 23, 59, 0)), range),
			range => Assert.Equal((new DateTime(2026, 10, 1), new DateTime(2026, 10, 23, 23, 59, 0)), range));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	public void HistoricalRangeRejectsInvalidChunkSize(int monthsPerRange)
	{
		Assert.Empty(EarthquakeSeries.SplitHistoricalRangeByMonths(
			new DateTime(2026, 7, 1), new DateTime(2026, 10, 1), monthsPerRange));
	}

	[Fact]
	public void HistoricalMaximumIntensityFromEqdbIsParsed()
	{
		Assert.Equal(JmaIntensity.Int7, "震度７".ToJmaIntensity());
	}

	[Theory]
	[InlineData("7414835", "宇城市豊野町＊")]
	[InlineData("not-a-code", "宇城市豊野町*")]
	[InlineData("7415030", "氷川町島地＊")]
	public void HistoricalStationNameFallbackResolvesMunicipality(string stationCode, string stationName)
	{
		Assert.True(EarthquakeSeries.TryGetHistoricalStationInfo(stationCode, stationName, out var stationInfo));
		Assert.Equal(stationName.Contains("宇城市", StringComparison.Ordinal) ? 4321300 : 4346800, stationInfo.MunicipalityCode);
		Assert.Equal(stationName.Contains("宇城市", StringComparison.Ordinal) ? "宇城市" : "氷川町", stationInfo.MunicipalityName);
		Assert.Equal(43, stationInfo.PrefectureCode);
		Assert.Equal(741, stationInfo.SubdivisionCode);
		Assert.Equal("熊本県熊本", stationInfo.SubdivisionName);
	}

	[Fact]
	public void HistoricalSubdivisionIntensityUsesMaximumValidObservation()
	{
		var intensities = EarthquakeSeries.GetMaximumSubdivisionIntensities([
			(741, JmaIntensity.Int3),
			(741, JmaIntensity.Int5Lower),
			(741, JmaIntensity.Int2),
			(742, JmaIntensity.Int4),
			(743, JmaIntensity.Int0),
			(744, JmaIntensity.Unknown),
			(0, JmaIntensity.Int7),
		]);

		Assert.Equal(2, intensities.Count);
		Assert.Equal(JmaIntensity.Int5Lower, intensities[741]);
		Assert.Equal(JmaIntensity.Int4, intensities[742]);
		Assert.DoesNotContain(743, intensities.Keys);
		Assert.DoesNotContain(744, intensities.Keys);
		Assert.DoesNotContain(0, intensities.Keys);
	}

	[Fact]
	public void LocalRealtimeEewUsesStoredEnvelopeForReplayMatching()
	{
		var origin = new DateTime(2026, 11, 28, 1, 5, 6);
		var envelope = new HistoricalReplayHypocenter(
			origin, "茨城県南部", new Location(36.1f, 139.9f), 4.8f, 50, JmaIntensity.Int3);
		var report = new Eew
		{
			Id = "20261128010506",
			Source = EewSource.Dmdata,
			DisplaySource = "test",
			ReceiveTime = origin.AddSeconds(10),
			SerialNo = 3,
			IsFinal = true,
			IsWarning = false,
			Hypocenter = new()
			{
				OccurrenceTime = origin,
				Place = envelope.Place,
				Location = envelope.Location,
				Magnitude = envelope.Magnitude,
				Depth = envelope.Depth,
				IsTemporary = false,
			},
		};

		var earthquake = EarthquakeSeries.CreateLocalEewEarthquake(
			new StoredHistoricalData<JmaEewArchive>(envelope, new(new("app://realtime-eew/test"), [report])))!;

		Assert.Equal(report.Id, earthquake.EventId);
		Assert.Equal(envelope.OccurrenceTime, earthquake.Time);
		Assert.Equal(envelope.Place, earthquake.Place);
		Assert.Equal(envelope.Magnitude, earthquake.Magnitude);
		Assert.Equal(envelope.Depth, earthquake.Depth);
		Assert.Equal(envelope.Intensity, earthquake.Intensity);
		Assert.True(earthquake.HasLocalEewArchive);
		Assert.True(EarthquakeSeries.MatchesHistoricalFilters(earthquake, JmaIntensity.Int3, 4));
	}

	[Fact]
	public void HistoricalStationCanBeGroupedByPrefectureAndMunicipality()
	{
		Assert.True(EarthquakeSeries.TryGetHistoricalStationInfo("not-a-code", "宇城市豊野町＊", out var stationInfo));
		var groups = new List<ObservationIntensityGroup>();

		groups.AddStation(JmaIntensity.Int7, "熊本県", stationInfo.PrefectureCode,
			stationInfo.MunicipalityName, stationInfo.MunicipalityCode, "宇城市豊野町＊", "not-a-code");

		var prefecture = Assert.Single(groups).PrefectureAreas.Single();
		Assert.Equal("熊本県", prefecture.Name);
		var municipality = Assert.IsType<ObservationCityArea>(Assert.Single(prefecture.Areas));
		Assert.Equal("宇城市", municipality.Name);
		Assert.Equal("宇城市豊野町＊", Assert.Single(municipality.Points).Name);
	}
}
