using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinMonitorLib;

namespace KyoshinEewViewer.Tests;

public sealed class DebugObservationPointLookupTests
{
	[Fact]
	public void ReturnsNullWhenThereAreNoMatchingPoints()
	{
		var result = KyoshinMonitorSeries.FindNearestDebugObservationPoint(
			Array.Empty<RealtimeObservationPoint>(), 38, 142, 0.0025);

		Assert.Null(result);
	}

	[Fact]
	public void ReturnsNullWhenAllPointsAreOutsideSearchRadius()
	{
		var result = KyoshinMonitorSeries.FindNearestDebugObservationPoint(
			[CreatePoint("far-away", 39, 143)], 38, 142, 0.0025);

		Assert.Null(result);
	}

	[Theory]
	[InlineData(90.01, 142, 0.0025)]
	[InlineData(38, -180.01, 0.0025)]
	[InlineData(38, 142, -0.1)]
	[InlineData(double.NaN, 142, 0.0025)]
	public void ReturnsNullForInvalidSearchCoordinatesOrRadius(double latitude, double longitude, double radiusSquared)
	{
		var result = KyoshinMonitorSeries.FindNearestDebugObservationPoint(
			[CreatePoint("valid", 38, 142)], latitude, longitude, radiusSquared);

		Assert.Null(result);
	}

	[Fact]
	public void ReturnsNearestPointWithinSearchRadius()
	{
		var farther = CreatePoint("farther", 38.02, 142);
		var nearer = CreatePoint("nearer", 38.01, 142);

		var result = KyoshinMonitorSeries.FindNearestDebugObservationPoint(
			[farther, nearer], 38, 142, 0.0025);

		Assert.Same(nearer, result);
	}

	[Fact]
	public void MatchesAcrossTheInternationalDateLine()
	{
		var point = CreatePoint("date-line", 0, -179.9);

		var result = KyoshinMonitorSeries.FindNearestDebugObservationPoint(
			[point], 0, 179.9, 0.05);

		Assert.Same(point, result);
	}

	[Fact]
	public void FindsDebugObservationPointByStableCode()
	{
		var point = CreatePoint("DEBUG-01", 38, 142);

		Assert.Same(point, KyoshinMonitorSeries.FindDebugObservationPointByCode([point], "DEBUG-01"));
		Assert.Null(KyoshinMonitorSeries.FindDebugObservationPointByCode([point], "DEBUG-02"));
		Assert.Null(KyoshinMonitorSeries.FindDebugObservationPointByCode([point], null));
	}

	[Fact]
	public void SnapshotContainsDisplayValuesAndDoesNotRetainMutablePointState()
	{
		var point = CreatePoint("snapshot", 38, 142);
		point.Update(KyoshinMonitorDisplay.GetIntensityColor(4), 4);
		var snapshot = KyoshinMonitorSeries.CreateDebugObservationPointSnapshot([point]);

		point.Update(KyoshinMonitorDisplay.GetIntensityColor(1), 1);

		Assert.Single(snapshot);
		Assert.Equal(point.Location, snapshot[0].Location);
		Assert.Equal(JmaIntensity.Int4, snapshot[0].Intensity);
		Assert.Equal(KyoshinMonitorDisplay.GetIntensityColor(4), snapshot[0].Color);
	}

	private static RealtimeObservationPoint CreatePoint(string code, double latitude, double longitude)
		=> new(new ObservationPointV2
		{
			Code = code,
			Type = ObservationPointType.K_NET,
			Name = code,
			Region = "test",
			Location = new Location((float)latitude, (float)longitude),
			Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
		});
}
