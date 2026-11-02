using KyoshinEewViewer.Series.Earthquake.Services;
using Xunit;

namespace KyoshinEewViewer.Tests.Earthquake;

public class InteractiveEarthquakeSimulatorTests
{
	[Fact]
	public void LandOrDeepEarthquakeDoesNotTriggerTsunami()
	{
		var land = InteractiveEarthquakeSimulator.Calculate(35, 139, 8, 20, true, true);
		var deep = InteractiveEarthquakeSimulator.Calculate(35, 139, 8, 100, true, false);

		Assert.False(land.TsunamiTriggered);
		Assert.False(deep.TsunamiTriggered);
		Assert.All(land.Sites, site => Assert.Null(site.WaveHeightMeters));
		Assert.Contains("陆地", land.TsunamiMessage);
		Assert.Contains("深度", deep.TsunamiMessage);
	}

	[Fact]
	public void ShallowOffshoreLargeReverseFaultProducesCoastalEstimates()
	{
		var result = InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 25, true, false);

		Assert.True(result.TsunamiTriggered);
		Assert.Contains(result.Sites, site => site.WaveHeightMeters is > 0 && site.TsunamiArrival.HasValue);
		Assert.All(result.Sites.Where(site => !InteractiveEarthquakeSimulator.PresetSites.Single(p => p.Name == site.Name).IsCoastal), site => Assert.Null(site.WaveHeightMeters));
		Assert.All(result.Sites.Where(site => site.WaveHeightMeters.HasValue), site => Assert.InRange(site.WaveHeightMeters!.Value, 0.01, 20));
	}

	[Fact]
	public void DistantPresetCoastsDoNotReceiveFabricatedMinimumWaveHeights()
	{
		var result = InteractiveEarthquakeSimulator.Calculate(0, -30, 8, 20, true, false);

		Assert.True(result.TsunamiTriggered);
		Assert.All(result.Sites.Where(site => InteractiveEarthquakeSimulator.PresetSites.Single(p => p.Name == site.Name).IsCoastal), site =>
		{
			Assert.Null(site.WaveHeightMeters);
			Assert.Null(site.TsunamiArrival);
		});
		Assert.Contains("没有达到可报告波高", result.TsunamiMessage);
	}

	[Fact]
	public void TsunamiThresholdsAreInclusiveAndLandCheckIsRequired()
	{
		Assert.True(InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 6.5, 70, true, false).TsunamiTriggered);
		Assert.False(InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 6.49, 20, true, false).TsunamiTriggered);
		Assert.False(InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 70.01, true, false).TsunamiTriggered);
		Assert.False(InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 20, false, false).TsunamiTriggered);
		Assert.False(InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 20, true).TsunamiTriggered);
	}

	[Fact]
	public void ContoursAreOrderedByIntensityAndShrinkOutward()
	{
		var result = InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 25, true, false);

		Assert.Equal(9, result.Contours.Count);
		Assert.All(result.Contours.Zip(result.Contours.Skip(1)), pair => Assert.True(pair.First.RadiusKm >= pair.Second.RadiusKm));
		Assert.All(result.Contours, contour => Assert.True(double.IsFinite(contour.RadiusKm)));
	}

	[Fact]
	public void SiteIntensityDecreasesWithDistanceAndTravelTimeIncreasesWithDepth()
	{
		var shallow = InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 10, false, false);
		var deep = InteractiveEarthquakeSimulator.Calculate(38.3, 142.4, 8, 100, false, false);
		var near = shallow.Sites.Single(site => site.Name == "仙台");
		var far = shallow.Sites.Single(site => site.Name == "大阪");
		var deepNear = deep.Sites.Single(site => site.Name == "仙台");

		Assert.True(near.Intensity > far.Intensity);
		Assert.InRange(near.Intensity!.Value, 0, 10);
		Assert.True(near.PArrival < near.SArrival);
		Assert.True(deepNear.PArrival > near.PArrival);
		Assert.Contains(shallow.Contours, contour => contour.Intensity == 5.5);
	}

	[Fact]
	public void IntensityUsesShakeMapWorden2012PgaConversion()
	{
		var site = InteractiveEarthquakeSimulator.PresetSites.Single(s => s.Name == "仙台");
		var result = InteractiveEarthquakeSimulator.Calculate(site.Latitude, site.Longitude, 8, 10, false, false);
		var intensity = result.Sites.Single(s => s.Name == site.Name).Intensity;

		// At the epicenter, Rrup is 10 km; expected value follows the ShakeMap WGRW12 PGA coefficients.
		Assert.InRange(intensity!.Value, 7.66, 7.67);
	}

	[Fact]
	public void RejectsInvalidCoordinates()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => InteractiveEarthquakeSimulator.Calculate(91, 0, 7, 10, false));
		Assert.Throws<ArgumentOutOfRangeException>(() => InteractiveEarthquakeSimulator.Calculate(0, 0, double.NaN, 10, false));
	}

	[Fact]
	public void SurfaceWavefrontRadiusRespectsHypocenterDepthAndVelocity()
	{
		Assert.Equal(0, InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(2, 6, 20));
		Assert.Equal(0, InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(20d / 6, 6, 20));
		Assert.Equal(20 * Math.Sqrt(3), InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(40d / 6, 6, 20), 5);
		Assert.Equal(0, InteractiveEarthquakeSimulator.SurfaceWavefrontRadiusKm(10, 0, 20));
	}
}
