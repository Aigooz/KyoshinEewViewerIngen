using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class HistoricalReplayDataStoreTests : IDisposable
{
	private readonly string _directory = Path.Combine(Path.GetTempPath(), "kevi-historical-" + Guid.NewGuid().ToString("N"));
	private HistoricalReplayDataStore Store => new(_directory);
	private static readonly HistoricalReplayHypocenter Earthquake = new(
		new(2011, 3, 11, 14, 46, 18, 100), "Test", new Location(38.1033f, 142.86f), 9, 24, JmaIntensity.Int7);
	private static readonly Uri Source = new("https://www.data.jma.go.jp/test/index.html");
	private static StationWaveformArchive Waveforms => new(Source,
		[new StationWaveform(new(Source, "station.csv"), "TEST", "Station", "Region", Earthquake.Location!,
			Earthquake.OccurrenceTime, 100, 20, [0, 50], false) { IntensityBins = [float.NaN, 4.2f] }], 1);

	[Fact]
	public async Task FreshServicesLoadAllArchivesAndImagesWithoutHttp()
	{
		var token = CancellationToken.None;
		Assert.True(await Store.WriteEventAsync(Earthquake, "waveforms-v1.json.gz", Waveforms, token));
		var report = new Eew
		{
			Id = "20110311144640", Source = EewSource.JmaArchive, DisplaySource = "JMA",
			ReceiveTime = Earthquake.OccurrenceTime.AddSeconds(30), SerialNo = 1, IsFinal = false, IsWarning = true,
			Hypocenter = new() { OccurrenceTime = Earthquake.OccurrenceTime, Place = Earthquake.Place,
				Location = Earthquake.Location, Magnitude = 7.2f, Depth = 10, IsTemporary = false },
			IntensityForecastMap = new() { [200] = JmaIntensity.Int5Lower },
		};
		Assert.True(await Store.WriteEventAsync(Earthquake, "eew-v1.json.gz", new JmaEewArchive(Source, [report]), token));
		var tsunami = new JmaTsunamiArchive(Source, Earthquake.OccurrenceTime, Earthquake.Place!, 9,
			[new(Earthquake.OccurrenceTime.AddMinutes(3), "Warning", ["Area"], [], [], [], Source)],
			[new("Area", "10m", "8m")], [new("Chart", Source)], JmaTsunamiArchiveService.CurrentParserVersion);
		Assert.True(await Store.WriteEventAsync(Earthquake, "tsunami-v1.json.gz", tsunami, token));
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aHt8AAAAASUVORK5CYII=");
		Assert.True(await Store.WriteImageAsync(Earthquake, Source, png, token));
		using var client = new HttpClient(new OfflineHandler());
		var waveforms = await new JmaStationWaveformService(client, dataStore: Store).FindAsync(Earthquake, null, token);
		var station = Assert.Single(waveforms!.Stations);
		Assert.Equal(Earthquake.Location!.Latitude, station.Location.Latitude);
		Assert.Equal(Earthquake.Location.Longitude, station.Location.Longitude);
		Assert.True(float.IsNaN(station.IntensityBins[0]));
		Assert.Equal(4.2f, station.IntensityBins[1]);
		Assert.Equal(50f, station.PeakBins[1]);
		var eew = await new JmaEewArchiveService(client, dataStore: Store).FindAsync(Earthquake, token);
		Assert.Equal(report, Assert.Single(eew!.Reports) with { Hypocenter = report.Hypocenter, IntensityForecastMap = report.IntensityForecastMap });
		Assert.Equal(142.86f, eew.Reports[0].Hypocenter!.Location!.Longitude);
		Assert.Equal(JmaIntensity.Int5Lower, eew.Reports[0].IntensityForecastMap![200]);
		var service = new JmaTsunamiArchiveService(client, dataStore: Store);
		Assert.Single((await service.FindAsync(Earthquake, token))!.Updates);
		Assert.Equal(png, await service.FetchMapAsync(Source, token, Earthquake));
	}

	[Fact]
	public async Task RejectsWrongEventsAndDoesNotReuseIncompleteWaveforms()
	{
		await Store.WriteEventAsync(Earthquake, "waveforms-v1.json.gz", Waveforms with { PublishedStationCount = 2 }, CancellationToken.None);
		Assert.Null(await Store.ReadEventAsync<StationWaveformArchive>(Earthquake with { Magnitude = 5 }, "waveforms-v1.json.gz", CancellationToken.None));
		Assert.Null(await Store.ReadEventAsync<StationWaveformArchive>(Earthquake with { Place = "Other" }, "waveforms-v1.json.gz", CancellationToken.None));
		using var client = new HttpClient(new OfflineHandler());
		await Assert.ThrowsAsync<InvalidOperationException>(() => new JmaStationWaveformService(client, dataStore: Store).FindAsync(Earthquake, null, CancellationToken.None));
	}

	[Fact]
	public async Task CorruptDataIsIgnoredAndCancelledWritesLeaveNoTemporaryFiles()
	{
		Directory.CreateDirectory(_directory);
		await File.WriteAllTextAsync(Path.Combine(_directory, "broken.json.gz"), "not gzip");
		Assert.Null(await Store.ReadAsync<JmaEewArchive>("broken.json.gz", CancellationToken.None));
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.WriteAsync("cancelled.json.gz", Waveforms, cancellation.Token));
		Assert.False(Store.Contains("cancelled.json.gz"));
		Assert.Empty(Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.ReadAsync<JmaEewArchive>("broken.json.gz", cancellation.Token));
	}

	[Fact]
	public void RejectsPathsOutsideDataDirectory()
		=> Assert.Throws<ArgumentException>(() => Store.Contains("../outside.json.gz"));

	public void Dispose()
	{
		var path = Path.GetFullPath(_directory);
		if (path.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Directory.Exists(path))
			Directory.Delete(path, recursive: true);
	}

	private sealed class OfflineHandler : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> throw new InvalidOperationException("HTTP is forbidden during offline verification.");
	}
}
