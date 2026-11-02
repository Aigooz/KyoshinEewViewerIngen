using KyoshinEewViewer.Map;
using KyoshinEewViewer.Map.Data;
using KyoshinMonitorLib;
using Xunit;

namespace KyoshinEewViewer.Tests.Earthquake;

public class PolygonFeatureContainmentTests
{
	[Fact]
	public void BundledMapDistinguishesJapaneseLandFromOffshoreEpicenter()
	{
		var map = MapData.LoadDefaultMap();

		Assert.True(map.IsLandLocation(35.6812, 139.7671));
		Assert.False(map.IsLandLocation(38.3, 142.4));
	}

	[Fact]
	public void ContainsHandlesInteriorHoleAndBoundary()
	{
		var feature = CreateFeature(
			[(0, 0), (0, 10), (10, 10), (10, 0), (0, 0)],
			[(4, 4), (4, 6), (6, 6), (6, 4), (4, 4)]);

		Assert.True(feature.Contains(2, 2));
		Assert.False(feature.Contains(5, 5));
		Assert.True(feature.Contains(0, 5));
	}

	[Fact]
	public void ContainsUnwrapsRingsAcrossTheDateLine()
	{
		var feature = CreateFeature([(10, 179), (10, -179), (12, -179), (12, 179), (10, 179)]);

		Assert.True(feature.Contains(11, 180));
		Assert.True(feature.Contains(11, -180));
		Assert.False(feature.Contains(11, 0));
	}

	private static PolygonFeature CreateFeature(params (int Latitude, int Longitude)[][] rings)
	{
		var arcs = rings.Select(ring => new TopologyArc
		{
			Type = TopologyArcType.Coastline,
			Arc = ring.Select((point, index) => index == 0
				? new IntVector(point.Latitude, point.Longitude)
				: new IntVector(point.Latitude - ring[index - 1].Latitude, point.Longitude - ring[index - 1].Longitude)).ToArray(),
		}).ToArray();
		var map = new TopologyMap
		{
			Scale = new(1, 1),
			Translate = new(0, 0),
			Arcs = arcs,
		};
		var lineFeatures = Enumerable.Range(0, arcs.Length).Select(i => new PolylineFeature(map, i)).ToArray();
		var polygon = new TopologyPolygon { Arcs = Enumerable.Range(0, rings.Length).Select(i => new[] { i }).ToArray() };
		return new PolygonFeature(map, lineFeatures, polygon);
	}
}
