using KyoshinEewViewer.Series.Earthquake.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length == 0)
	throw new ArgumentException("Usage: HistoricalReplayCache <HistoricalData directory> [--offline] [--noto-tsunami] [--waveforms]");
var directory = Path.GetFullPath(args[0]);
var offline = args.Contains("--offline");
var store = new HistoricalReplayDataStore(directory);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20));
var token = deadline.Token;
using var client = new HttpClient(offline ? new OfflineHandler() : new SocketsHttpHandler
{
	AutomaticDecompression = DecompressionMethods.All, MaxConnectionsPerServer = 8,
}) { Timeout = TimeSpan.FromMinutes(2) };

if (args.Contains("--noto-tsunami"))
{
	var noto = new HistoricalReplayHypocenter(new(2024, 1, 1, 16, 10, 22, 500), "石川県能登地方",
		new Location(37.495f, 137.27f), 7.6f, 16, JmaIntensity.Int7);
	var archive = await new JmaTsunamiArchiveService(client, dataStore: store).FindAsync(noto, token);
	Require(archive is { Updates.Length: 7 }, "Noto tsunami publications incomplete.");
	Require(store.Contains("20240101-1610/tsunami-v1.json.gz"), "Noto tsunami data was not saved.");
	using var blocked = new HttpClient(new OfflineHandler());
	var saved = await new JmaTsunamiArchiveService(blocked, dataStore: store).FindAsync(noto, token);
	Require(saved is { Updates.Length: 7 }, "Noto offline reload failed.");
	foreach (var update in saved!.Updates)
	{
		var state = HistoricalTsunamiTimeline.GetStateAtIndex(saved.Updates, Array.IndexOf(saved.Updates, update));
		Console.WriteLine($"{update.PublishedAt:yyyy-MM-dd HH:mm} JST: major={state.MajorWarningAreas.Length}, warning={state.WarningAreas.Length}, advisory={state.AdvisoryAreas.Length}, cleared={update.AllAreasCleared}");
	}
	Console.WriteLine("PASS: all seven Noto publications saved locally and reloaded without HTTP.");
	return;
}

if (args.Contains("--waveforms"))
{
	using var batchDeadline = new CancellationTokenSource(TimeSpan.FromHours(2));
	var batchToken = batchDeadline.Token;
	var batchWaveformService = new JmaStationWaveformService(client, dataStore: store);
	var directories = Directory.GetDirectories(directory).OrderBy(path => path, StringComparer.Ordinal).ToArray();
	var checkedCount = 0;
	foreach (var eventDirectory in directories)
	{
		var eventName = Path.GetFileName(eventDirectory);
		var storedArchive = await store.ReadAsync<StoredHistoricalData<JmaEewArchive>>(
			$"{eventName}/eew-v1.json.gz", batchToken);
		var batchEarthquake = storedArchive?.Earthquake;
		if (batchEarthquake == null)
		{
			var detailFile = Directory.GetFiles(eventDirectory, "earthquake-*.json.gz").FirstOrDefault();
			if (detailFile != null)
			{
				var detail = await store.ReadAsync<JmaEqdbData>($"{eventName}/{Path.GetFileName(detailFile)}", batchToken);
				var batchHypocenter = detail?.Res?.HypoCenters?.FirstOrDefault();
				if (batchHypocenter?.Location is { } location &&
					float.TryParse(batchHypocenter.Magnitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var magnitude) &&
					DateTime.TryParse(batchHypocenter.OccurrenceTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var occurrence))
				{
					var depth = batchHypocenter.DepthKm ?? -1;
					batchEarthquake = new(occurrence, batchHypocenter.Name, location, magnitude, depth, batchHypocenter.MaxIntensity);
				}
			}
		}
		if (batchEarthquake == null)
		{
			Console.WriteLine($"SKIP {eventName}: no cached earthquake metadata");
			continue;
		}

		checkedCount++;
		Console.WriteLine($"Checking {eventName}: {batchEarthquake.OccurrenceTime:yyyy-MM-dd HH:mm:ss} {batchEarthquake.Place} M{batchEarthquake.Magnitude:0.0}");
		try
		{
			var batchArchive = await batchWaveformService.FindAsync(batchEarthquake, new InlineProgress(), batchToken);
			if (batchArchive == null)
				Console.WriteLine("  No public JMA station waveforms found.");
			else
			{
				Require(batchArchive.Stations.All(s => s.PeakBins.Length > 0 && s.IntensityBins.Length > 0), "Waveform bins are incomplete.");
				Console.WriteLine($"  Saved {batchArchive.Stations.Length}/{batchArchive.PublishedStationCount} station waveforms.");
			}
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException)
		{
			Console.WriteLine($"  Could not complete this event: {ex.Message}");
		}
	}
	Require(checkedCount > 0, "No local earthquake metadata was found.");
	return;
}

var earthquakePath = HistoricalReplayDataStore.EarthquakePath(HistoricalReplayDataStore.TohokuEventId);
var details = await store.ReadAsync<JmaEqdbData>(earthquakePath, token);
if (details?.Res?.HypoCenters is not { Length: > 0 })
{
	using var content = new MultipartFormDataContent
	{
		{ new StringContent("event"), "mode" },
		{ new StringContent(HistoricalReplayDataStore.TohokuEventId), "id" },
	};
	using var response = await client.PostAsync("https://www.data.jma.go.jp/eqdb/data/shindo/api/", content, token);
	response.EnsureSuccessStatusCode();
	details = JsonSerializer.Deserialize<JmaEqdbData>(await response.Content.ReadAsStringAsync(token));
	Require(details?.Res?.HypoCenters is { Length: > 0 }, "Missing hypocenter.");
	Require(await store.WriteAsync(earthquakePath, details, token), "Could not save earthquake details.");
}
var hypo = details!.Res!.HypoCenters!.Single(h => h.Id == HistoricalReplayDataStore.TohokuEventId);
var earthquake = new HistoricalReplayHypocenter(
	DateTime.Parse(hypo.OccurrenceTime!, CultureInfo.InvariantCulture), hypo.Name, hypo.Location,
	float.Parse(hypo.Magnitude!, CultureInfo.InvariantCulture), hypo.DepthKm ?? -1, hypo.MaxIntensity);
Require(earthquake.Magnitude == 9.0f && earthquake.Intensity == JmaIntensity.Int7, "Wrong earthquake.");
Console.WriteLine($"Earthquake: {earthquake.OccurrenceTime:O} JST, M{earthquake.Magnitude:0.0}");

var eewService = new JmaEewArchiveService(client, dataStore: store);
var tsunamiService = new JmaTsunamiArchiveService(client, dataStore: store);
var waveformService = new JmaStationWaveformService(client, dataStore: store);
var eew = await store.ReadEventAsync<JmaEewArchive>(earthquake, "eew-v1.json.gz", token);
if (eew == null && !offline)
{
	var source = new Uri("https://www.data.jma.go.jp/eew/data/nc/pub_hist/2011/03/20110311144640/content/content_out.html");
	var reports = JmaEewArchiveService.ParseReports(await client.GetStringAsync(source, token), "20110311144640", earthquake);
	Require(reports.Length > 0, "EEW archive does not match the earthquake.");
	eew = new JmaEewArchive(source, reports);
	Require(await store.WriteEventAsync(earthquake, "eew-v1.json.gz", eew, token), "Could not save EEW.");
}
eew ??= await eewService.FindAsync(earthquake, token);
Require(eew is { Reports.Length: > 0 }, "EEW archive missing.");
Console.WriteLine($"EEW reports: {eew!.Reports.Length}");
var tsunami = await tsunamiService.FindAsync(earthquake, token);
Require(tsunami is { Updates.Length: > 0, Observations.Length: > 0, ObservationImages.Length: > 0 }, "Tsunami archive incomplete.");
var images = tsunami!.Updates.Select(u => u.MapUri).OfType<Uri>()
	.Concat(tsunami.ObservationImages.Select(i => i.Source)).Distinct().ToArray();
foreach (var image in images)
{
	var bytes = await tsunamiService.FetchMapAsync(image, token, earthquake);
	Require(bytes is { Length: > 0 }, $"Tsunami image missing: {image}");
	Require(await store.ReadImageAsync(earthquake, image, token) is { Length: > 0 }, $"Tsunami image was not saved: {image}");
}
Console.WriteLine($"Tsunami: {tsunami.Updates.Length} updates, {tsunami.Observations.Length} observations, {images.Length} images");
var progress = new InlineProgress();
StationWaveformArchive? waveforms = null;
for (var attempt = 0; attempt < (offline ? 1 : 3); attempt++)
{
	waveforms = await waveformService.FindAsync(earthquake, progress, token);
	if (waveforms != null && waveforms.Stations.Length == waveforms.PublishedStationCount)
		break;
	Console.WriteLine($"Partial waveforms, retry {attempt + 1}: {waveforms?.Stations.Length}/{waveforms?.PublishedStationCount}");
}
Require(waveforms is { Stations.Length: > 0 } && waveforms.Stations.Length == waveforms.PublishedStationCount, "Waveform archive incomplete.");
Require(waveforms!.Stations.All(s => s.PeakBins.Length > 0 && s.IntensityBins.Length > 0), "Missing waveform bins.");
Console.WriteLine($"Waveforms: {waveforms.Stations.Length}/{waveforms.PublishedStationCount} stations");

// Fresh services and an HTTP handler that throws prove that no process-memory cache is required.
using var blockedClient = new HttpClient(new OfflineHandler());
var savedEew = await new JmaEewArchiveService(blockedClient, dataStore: store).FindAsync(earthquake, token);
var savedTsunami = await new JmaTsunamiArchiveService(blockedClient, dataStore: store).FindAsync(earthquake, token);
var savedWaveforms = await new JmaStationWaveformService(blockedClient, dataStore: store).FindAsync(earthquake, null, token);
Require(savedEew?.Reports.Length == eew.Reports.Length && savedTsunami?.Updates.Length == tsunami.Updates.Length &&
	savedWaveforms?.Stations.Length == waveforms.Stations.Length, "Offline reload mismatch.");
foreach (var image in images)
	Require(await new JmaTsunamiArchiveService(blockedClient, dataStore: store).FetchMapAsync(image, token, earthquake) is { Length: > 0 }, "Offline image missing.");
if (!offline)
{
	var files = Directory.GetFiles(Path.Combine(directory, "20110311-tohoku"), "*", SearchOption.AllDirectories)
		.Where(path => !path.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase))
		.Select(path => new { Path = Path.GetRelativePath(directory, path), Bytes = new FileInfo(path).Length,
			Sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray();
	var manifest = new
	{
		SchemaVersion = 1, SavedAt = DateTimeOffset.UtcNow, TimeZone = "Asia/Tokyo", Earthquake = earthquake,
		EventId = HistoricalReplayDataStore.TohokuEventId, EewReports = eew.Reports.Length,
		Stations = waveforms.Stations.Length, PublishedStations = waveforms.PublishedStationCount,
		TsunamiUpdates = tsunami.Updates.Length, TsunamiObservations = tsunami.Observations.Length, TsunamiImages = images.Length,
		Sources = new[] { "https://www.data.jma.go.jp/eqdb/data/shindo/api/", eew.Source.AbsoluteUri, tsunami.Source.AbsoluteUri, waveforms.Source.AbsoluteUri },
		WaveformFormat = "10 Hz PGA peaks and causal reference intensity bins; not official JMA measured intensity. Raw CSV files are not retained.",
		Files = files,
	};
	await File.WriteAllTextAsync(Path.Combine(directory, "20110311-tohoku", "manifest.json"),
		JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), token);
}
Console.WriteLine("PASS: earthquake details, EEW, waveforms and all tsunami images reload without HTTP.");

static void Require(bool condition, string message)
{
	if (!condition) throw new InvalidDataException(message);
}

sealed class OfflineHandler : HttpMessageHandler
{
	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		=> throw new InvalidOperationException($"Offline verification attempted HTTP: {request.RequestUri}");
}

sealed class InlineProgress : IProgress<(int Completed, int Total)>
{
	public void Report((int Completed, int Total) value)
	{
		if (value.Completed % 20 == 0 || value.Completed == value.Total)
			Console.WriteLine($"Station waveforms: {value.Completed}/{value.Total}");
	}
}
