using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinMonitorLib;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class KyoshinMonitorDisplayTests
{
	[Fact]
	public void MissingReadingsRemainVisibleAsInvalidMarkersWhenEnabled()
	{
		Assert.True(KyoshinMonitorDisplay.ShouldRenderObservation(
			null, KyoshinMonitorDisplayMode.MeasuredAndForecast, -3, showInvalidPoints: true, isTemporarilyDisabled: false, hasAnyReadings: true));
		Assert.False(KyoshinMonitorDisplay.ShouldRenderObservation(
			null, KyoshinMonitorDisplayMode.MeasuredAndForecast, -3, showInvalidPoints: false, isTemporarilyDisabled: false, hasAnyReadings: true));
		Assert.True(KyoshinMonitorDisplay.ShouldRenderObservation(
			null, KyoshinMonitorDisplayMode.MeasuredAndForecast, -3, showInvalidPoints: false, isTemporarilyDisabled: false, hasAnyReadings: false));
	}

	[Fact]
	public void ObservationVisibilityRetainsModeAndThresholdRules()
	{
		Assert.False(KyoshinMonitorDisplay.ShouldRenderObservation(
			0.4, KyoshinMonitorDisplayMode.RealtimeIntensity, 0.5, showInvalidPoints: true, isTemporarilyDisabled: false, hasAnyReadings: true));
		Assert.False(KyoshinMonitorDisplay.ShouldRenderObservation(
			null, KyoshinMonitorDisplayMode.Pga, -3, showInvalidPoints: true, isTemporarilyDisabled: false, hasAnyReadings: true));
		Assert.False(KyoshinMonitorDisplay.ShouldRenderObservation(
			1, KyoshinMonitorDisplayMode.Forecast, -3, showInvalidPoints: true, isTemporarilyDisabled: false, hasAnyReadings: false));
		Assert.False(KyoshinMonitorDisplay.ShouldRenderObservation(
			1, KyoshinMonitorDisplayMode.RealtimeIntensity, -3, showInvalidPoints: false, isTemporarilyDisabled: true, hasAnyReadings: true));
	}

	[Fact]
	public void ObservedIntensitiesAreAggregatedByAreaAndIgnoreQuietOrUnknownReadings()
	{
		var intensities = KyoshinMonitorDisplay.GetMaximumIntensities([
			(100, JmaIntensity.Int2),
			(100, JmaIntensity.Int5Lower),
			(200, JmaIntensity.Int1),
			(300, JmaIntensity.Int0),
			(400, JmaIntensity.Unknown),
			((int?)null, JmaIntensity.Int7),
		]);

		Assert.Equal(2, intensities.Count);
		Assert.Equal(JmaIntensity.Int5Lower, intensities[100]);
		Assert.Equal(JmaIntensity.Int1, intensities[200]);
	}
}
