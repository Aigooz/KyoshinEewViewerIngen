using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinMonitorLib;
using Location = KyoshinMonitorLib.Location;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class RegionIntensityAggregatorTests
{
	[Fact]
	public void BuildReturnsMaximumIntensityPerRegionFromIntensityFourAndAbove()
	{
		var points = new[]
		{
			CreatePoint("01", "宮城県", 5.1),
			CreatePoint("02", "宮城県", 6.2),
			CreatePoint("03", "福島県", 4.0),
			CreatePoint("04", "岩手県", 3.4),
			CreatePoint("05", "北海道", null),
		};

		var result = RegionIntensityAggregator.Build(points);

		Assert.Collection(result,
			reading => { Assert.Equal("宮城県", reading.Region); Assert.Equal(JmaIntensity.Int6Upper, reading.Intensity); },
			reading => { Assert.Equal("福島県", reading.Region); Assert.Equal(JmaIntensity.Int4, reading.Intensity); });
	}

	[Fact]
	public void BuildReturnsEmptyWhenNoRegionReachesIntensityFour()
	{
		var result = RegionIntensityAggregator.Build([CreatePoint("01", "長野県", 3.4), CreatePoint("02", "", 6.5)]);

		Assert.Empty(result);
	}

	private static RealtimeObservationPoint CreatePoint(string code, string region, double? intensity)
	{
		var point = new RealtimeObservationPoint(new ObservationPointV2
		{
			Code = code,
			Name = code,
			Region = region,
			Type = ObservationPointType.Unknown,
			Location = new Location(38, 140),
			Point = new KyoshinImagePoint(new Point2(0, 0), new Point2(0, 0)),
		});
		point.LatestIntensity = intensity;
		return point;
	}
}
