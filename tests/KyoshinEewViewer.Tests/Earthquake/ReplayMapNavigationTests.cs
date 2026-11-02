using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinMonitorLib;

namespace KyoshinEewViewer.Tests.Earthquake;

public class ReplayMapNavigationTests
{
	[Theory(DisplayName = "速報がない再生区間では震源付近を緯度・経度の順で表示する")]
	[InlineData(37.5f, 137.2f)]
	[InlineData(38.1f, 142.9f)]
	[InlineData(-41.3f, 174.8f)]
	public void EmptyReplayFocusesOnHistoricalHypocenter(float latitude, float longitude)
	{
		var host = new TestHost();
		var location = new Location(latitude, longitude);
		host.UpdateFocus(location);

		var bound = Assert.IsType<Avalonia.Rect>(host.MapNavigationRequest?.Bound);
		Assert.Equal(latitude, bound.Center.X, 4);
		Assert.Equal(longitude, bound.Center.Y, 4);
		Assert.Equal(4, bound.Width);
		Assert.Equal(4, bound.Height);
		Assert.Null(host.MapNavigationRequest?.MustBound);
	}

	[Fact(DisplayName = "速報受信中は速報の震源を追従し巻き戻し後は過去の震源に戻る")]
	public void ReplayFollowsReportsAndRestoresHistoricalFocusWhenReportsAreCleared()
	{
		var host = new TestHost();
		var historicalLocation = new Location(37.5f, 137.2f);
		var reportedLocation = new Location(36.9f, 136.8f);
		host.Eews = [new Eew
		{
			Id = "replay-event", Source = EewSource.JmaArchive, DisplaySource = "replay",
			ReceiveTime = host.CurrentTime, SerialNo = 1, IsFinal = false, IsWarning = false,
			Hypocenter = new EewHypocenter
			{
				OccurrenceTime = host.CurrentTime, Place = null, Location = reportedLocation,
				Magnitude = 6, Depth = 10, IsTemporary = false,
			},
		}];
		host.UpdateFocus(historicalLocation);

		var reportedBound = Assert.IsType<Avalonia.Rect>(host.MapNavigationRequest?.Bound);
		Assert.Equal(reportedLocation.Latitude, reportedBound.Center.X, 4);
		Assert.Equal(reportedLocation.Longitude, reportedBound.Center.Y, 4);

		host.Eews = [];
		host.UpdateFocus(historicalLocation);
		var restoredBound = Assert.IsType<Avalonia.Rect>(host.MapNavigationRequest?.Bound);
		Assert.Equal(historicalLocation.Latitude, restoredBound.Center.X, 4);
		Assert.Equal(historicalLocation.Longitude, restoredBound.Center.Y, 4);

		host.UpdateFocus(null);
		Assert.Null(host.MapNavigationRequest);
	}

	private sealed class TestHost() : EarthquakeInformationHost(true, new KyoshinEewViewerConfiguration())
	{
		public override DateTime CurrentTime => new(2024, 1, 1, 16, 10, 30);
		public void UpdateFocus(Location? fallbackLocation) => UpateFocusPoint(CurrentTime, fallbackLocation);
	}
}
