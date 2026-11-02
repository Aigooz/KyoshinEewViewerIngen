using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinMonitorLib;
using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class JmaStationWaveformTests
{
	private static readonly Uri Root = new("https://example.com/archive/");
	private static readonly Uri EventPage = new(Root, "noto/index.html");
	private static readonly DateTime Origin = new(2024, 1, 1, 16, 10, 22, 500);
	private static readonly HistoricalReplayHypocenter Earthquake = new(Origin, "石川県能登地方", new Location(37.5f, 137.2f), 7.6f, 16, JmaIntensity.Int7);
	private const string Index = "<a href='noto/index.html'>2024年１月１日16時10分 石川県能登地方の地震</a>";
	private const string Metadata = "<table><tr><td class='ept'>2024年1月1日 16時10分22.5秒</td><td class='epc'>石川県能登地方</td><td class='mag'>7.6</td></tr></table>";
	private const string Station = "<table><tr><td>石川県</td><td>輪島市門前町走出＊(注)</td><td><a href='data/station.csv'>CSV</a></td></tr></table>";
	private const string Header = """
		SITE CODE= TEST,38.1,142.8,24,9.0
		 LAT.= 37.25
		 LON.= 136.75
		 SAMPLING RATE= 100Hz
		 UNIT = gal(cm/s/s)
		INITIAL TIME = 2024 01 01 16 10 20
		 NS,EW,UD
		""";
	private static string Csv(int samples = 200) => Header + "\n" + string.Join("\n", Enumerable.Range(0, samples)
		.Select(i => i == 150 ? "30,40,0" : i < 10 ? "3,4,0" : "0,0,0"));
	private static StationWaveform Parse(string csv) => JmaStationWaveformService.ParseWaveform(csv, new(new(EventPage, "data/station.csv"), "Station", "Region", false));

	[Fact]
	public void IndexNormalizesDatesAndRejectsForeignAndUnrelatedLinks()
	{
		var index = JmaStationWaveformService.ParseIndex(Index + Index + """
			<a href='aftershock/index.html'>2024年1月1日16時12分 地震</a>
			<a href='legacy/index.htm'>2024年1月1日16時13分 古い拡張子の地震</a>
			<a href='https://other.example/noto/index.html'>2024年1月1日16時10分 地震</a>
			<a href='bad/index.html'>2024年2月31日16時10分 地震</a>
			<a href='/outside/index.html'>2024年1月1日16時10分 地震</a>
			""", new(Root, "index.html"));
		Assert.Equal(3, index.Length);
		Assert.Equal(new DateTime(2024, 1, 1, 16, 10, 0), index[0].Time);
		Assert.Equal(12, index[1].Time.Minute);
		Assert.EndsWith("legacy/index.htm", index[2].Source.AbsolutePath);
	}

	[Fact]
	public void MetadataDistinguishesAdjacentEventsAndSupportsLegacyMinutePrecision()
	{
		var metadata = JmaStationWaveformService.ParseEvent(Metadata)!;
		Assert.True(metadata.Matches(Earthquake));
		Assert.False(metadata.Matches(Earthquake with { OccurrenceTime = Origin.AddSeconds(-13) }));
		Assert.False(metadata.Matches(Earthquake with { Magnitude = 5.9f }));
		Assert.False(metadata.Matches(Earthquake with { Place = "福島県沖" }));
		var legacy = JmaStationWaveformService.ParseEvent("<h2>東北地方太平洋沖地震（2011年3月11日14時46分 北緯38度06.2分 深さ24km M9.0）</h2>")!;
		Assert.False(legacy.HasSeconds);
		Assert.True(legacy.Matches(Earthquake with { OccurrenceTime = new(2011, 3, 11, 14, 46, 18), Magnitude = 9f }));
		Assert.False(legacy.Matches(Earthquake with { OccurrenceTime = new(2011, 3, 11, 14, 47, 0), Magnitude = 9f }));
		Assert.Null(JmaStationWaveformService.ParseEvent("<h2>Invalid</h2>"));
	}

	[Fact]
	public void StationLinksPreserveOfficialTimingWarningsAndNames()
	{
		var link = Assert.Single(JmaStationWaveformService.ParseStationLinks(Station, EventPage));
		Assert.Equal("輪島市門前町走出＊(注)", link.Name);
		Assert.Equal("石川県", link.Region);
		Assert.True(link.HasTimingWarning);
		Assert.Equal(new Uri(EventPage, "data/station.csv"), link.Source);
	}

	[Fact]
	public void ThreeComponentPeaksUseStationCoordinatesAndNeverRevealFutureSamples()
	{
		var waveform = Parse(Csv());
		Assert.Equal(37.25f, waveform.Location.Latitude);
		Assert.Equal(136.75f, waveform.Location.Longitude);
		Assert.Equal(200, waveform.SampleCount);
		Assert.Equal(20, waveform.PeakBins.Length);
		Assert.Equal(50, waveform.PeakAcceleration);
		var start = waveform.StartTime;
		Assert.Null(waveform.GetPga(start.AddTicks(-1)));
		Assert.Null(waveform.GetPga(start.AddMilliseconds(99)));
		Assert.Equal(5d, waveform.GetPga(start.AddMilliseconds(100)));
		Assert.Equal(5d, waveform.GetPga(start.AddSeconds(1)));
		Assert.Equal(0d, waveform.GetPga(start.AddMilliseconds(1100)));
		Assert.Equal(0d, waveform.GetPga(start.AddMilliseconds(1599)));
		Assert.Equal(50d, waveform.GetPga(start.AddMilliseconds(1600)));
		Assert.Equal(50d, waveform.GetPga(waveform.EndTime));
		Assert.Null(waveform.GetPga(waveform.EndTime.AddTicks(1)));
		Assert.Equal(5d, waveform.GetPga(start.AddMilliseconds(100)));
		var partial = Parse(Csv(155));
		Assert.Equal(50d, partial.GetPga(partial.EndTime));
	}

	[Fact]
	public void CsvParserAcceptsQuotedNumericSamples()
	{
		var waveform = Parse(Csv().Replace("3,4,0", "\"3\",\"4\",\"0\"", StringComparison.Ordinal));

		Assert.Equal(5, waveform.GetPga(waveform.StartTime.AddMilliseconds(100)));
	}

	[Fact]
	public void CsvParserAcceptsJmaComponentAndSampleRowsWithTrailingEmptyColumns()
	{
		var csv = Csv().Replace("NS,EW,UD", "NS,EW,UD,,,,,", StringComparison.Ordinal)
			.Replace("3,4,0", "3,4,0,,,,,", StringComparison.Ordinal);
		var waveform = Parse(csv);

		Assert.Equal(5, waveform.GetPga(waveform.StartTime.AddMilliseconds(100)));
		Assert.Equal(50, waveform.PeakAcceleration);
	}

	[Fact]
	public void CsvParserRejectsUnexpectedNonEmptyExtraSampleColumns()
		=> Assert.Throws<FormatException>(() => Parse(Csv().Replace("3,4,0", "3,4,0,unexpected", StringComparison.Ordinal)));

	[Fact]
	public void CsvParserAcceptsLegacyMetadataPaddedWithEmptyColumns()
	{
		var paddedHeader = string.Join("\r\n", Header.Split('\n').Select(line => line.Contains('=') ? line.TrimEnd('\r') + ",," : line));
		var waveform = Parse(Csv().Replace(Header, paddedHeader, StringComparison.Ordinal));
		Assert.Equal(37.25f, waveform.Location.Latitude);
		Assert.Equal(136.75f, waveform.Location.Longitude);
		Assert.Equal(50, waveform.PeakAcceleration);
	}

	[Theory]
	[InlineData("00", 0)]
	[InlineData("25", 250)]
	[InlineData("99", 990)]
	public void CsvParserAcceptsLegacySeparateFractionalSeconds(string fraction, int milliseconds)
	{
		var waveform = Parse(Csv().Replace("INITIAL TIME = 2024 01 01 16 10 20", $"INITIAL TIME = 2024 01 01 16 10 20 {fraction},,"));
		Assert.Equal(new DateTime(2024, 1, 1, 16, 10, 20).AddMilliseconds(milliseconds), waveform.StartTime);
		Assert.Equal(50, waveform.PeakAcceleration);
	}

	[Theory]
	[InlineData("100Hz", "0Hz")]
	[InlineData("100Hz", "NaNHz")]
	[InlineData("100Hz", "2000Hz")]
	[InlineData("gal(cm/s/s)", "m/s")]
	[InlineData("37.25", "NaN")]
	[InlineData("136.75", "181")]
	[InlineData("3,4,0", "NaN,4,0")]
	[InlineData("3,4,0", "1,2")]
	public void RejectsMalformedUnitsRatesCoordinatesAndSamples(string from, string to)
		=> Assert.Throws<FormatException>(() => Parse(Csv().Replace(from, to)));

	[Fact]
	public void RejectsMissingAndInsufficientSamples()
	{
		Assert.Throws<FormatException>(() => Parse(Header));
		Assert.Throws<FormatException>(() => Parse(Csv(99)));
	}

	[Fact]
	public void ReferenceIntensityUsesCompletedBinsAndSupportsBackwardSeek()
	{
		var waveform = Parse(Csv()) with { IntensityBins = Enumerable.Range(0, 20).Select(i => (float)i / 10).ToArray() };
		Assert.Null(waveform.GetIntensity(waveform.StartTime.AddMilliseconds(99)));
		Assert.Equal(0d, waveform.GetIntensity(waveform.StartTime.AddMilliseconds(100)));
		Assert.Equal((double)1.9f, waveform.GetIntensity(waveform.EndTime));
		Assert.Null(waveform.GetIntensity(waveform.EndTime.AddTicks(1)));
		Assert.Equal(0d, waveform.GetIntensity(waveform.StartTime.AddMilliseconds(100)));
		Assert.Null((waveform with { IntensityBins = [float.NaN] }).GetIntensity(waveform.StartTime.AddMilliseconds(100)));
	}

	[Fact]
	public async Task DownloadsShiftJisDataAndCachesOnlyVerifiedEvents()
	{
		var requested = new ConcurrentBag<string>();
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		using var client = new HttpClient(new FixtureHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			requested.Add(path);
			return path switch
			{
				"/archive/index.html" => Html(Index),
				"/archive/noto/index.html" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.GetEncoding(932).GetBytes(Metadata + Station)) },
				"/archive/noto/data/station.csv" => Html(Csv()),
				_ => new(HttpStatusCode.NotFound),
			};
		}));
		var service = new JmaStationWaveformService(client, Root);
		var result = await service.FindAsync(Earthquake, null, CancellationToken.None);
		Assert.Equal(1, result!.PublishedStationCount);
		Assert.True(Assert.Single(result.Stations).HasTimingWarning);
		Assert.Equal(result, await service.FindAsync(Earthquake, null, CancellationToken.None));
		Assert.Null(await service.FindAsync(Earthquake with { Magnitude = 5.9f }, null, CancellationToken.None));
		Assert.Null(await service.FindAsync(Earthquake with { OccurrenceTime = Origin.AddMinutes(1) }, null, CancellationToken.None));
		Assert.Equal(3, requested.Count);
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.FindAsync(Earthquake, null, cancellation.Token));
	}

	[Fact]
	public async Task PartialDownloadsAreExplicitAndRetriedWithoutSimulatedFallback()
	{
		var csvRequests = 0;
		using var client = new HttpClient(new FixtureHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/archive/index.html" => Html(Index),
			"/archive/noto/index.html" => Html(Metadata + Station + Station.Replace("station.csv", "missing.csv")),
			"/archive/noto/data/station.csv" => CountCsv(),
			_ => new(HttpStatusCode.NotFound),
		}));
		var service = new JmaStationWaveformService(client, Root);
		var result = await service.FindAsync(Earthquake, null, CancellationToken.None);
		Assert.Equal(2, result!.PublishedStationCount);
		Assert.Single(result.Stations);
		Assert.NotNull(await service.FindAsync(Earthquake, null, CancellationToken.None));
		Assert.Equal(2, csvRequests);
		HttpResponseMessage CountCsv() { Interlocked.Increment(ref csvRequests); return Html(Csv()); }
	}

	[Fact]
	public async Task PartialDownloadsArePersistedAndOnlyMissingStationsAreRetried()
	{
		var directory = Path.Combine(Path.GetTempPath(), "kevi-waveforms-" + Guid.NewGuid().ToString("N"));
		var csvRequests = 0;
		var missingAvailable = false;
		try
		{
			var dataStore = new HistoricalReplayDataStore(directory);
			using var client = new HttpClient(new FixtureHandler(request => request.RequestUri!.AbsolutePath switch
			{
				"/archive/index.html" => Html(Index),
				"/archive/noto/index.html" => Html(Metadata + Station + Station.Replace("station.csv", "missing.csv")),
				"/archive/noto/data/station.csv" => CountCsv(),
				"/archive/noto/data/missing.csv" when missingAvailable => CountCsv("SECOND"),
				"/archive/noto/data/missing.csv" => CountMissing(),
				_ => new(HttpStatusCode.NotFound),
			}));
			var service = new JmaStationWaveformService(client, Root, dataStore);

			var partial = await service.FindAsync(Earthquake, null, CancellationToken.None);
			Assert.Single(partial!.Stations);
			Assert.Equal(2, partial.PublishedStationCount);
			Assert.Single((await dataStore.ReadEventAsync<StationWaveformArchive>(Earthquake, "waveforms-v1.json.gz", CancellationToken.None))!.Stations);

			var retried = await service.FindAsync(Earthquake, null, CancellationToken.None);
			Assert.Single(retried!.Stations);
			Assert.Equal(3, csvRequests);

			missingAvailable = true;
			var complete = await service.FindAsync(Earthquake, null, CancellationToken.None);
			Assert.Equal(2, complete!.Stations.Length);
			Assert.Equal(2, complete.PublishedStationCount);
			Assert.Equal(4, csvRequests);
		}
		finally
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}

		HttpResponseMessage CountCsv(string siteCode = "TEST")
		{
			Interlocked.Increment(ref csvRequests);
			return Html(Csv().Replace("SITE CODE= TEST", $"SITE CODE= {siteCode}", StringComparison.Ordinal));
		}

		HttpResponseMessage CountMissing()
		{
			Interlocked.Increment(ref csvRequests);
			return new(HttpStatusCode.NotFound);
		}
	}

	[Fact]
	public async Task LocalCsvImportsValidateMergeAndAllowLaterJmaCompletion()
	{
		var directory = Path.Combine(Path.GetTempPath(), "kevi-local-waveforms-" + Guid.NewGuid().ToString("N"));
		var files = Path.Combine(directory, "input");
		var dataStore = new HistoricalReplayDataStore(Path.Combine(directory, "cache"));
		Directory.CreateDirectory(files);
		var localCsv = Path.Combine(files, "local.csv");
		var duplicateCsv = Path.Combine(files, "duplicate.csv");
		var unrelatedCsv = Path.Combine(files, "unrelated.csv");
		var invalidCsv = Path.Combine(files, "invalid.csv");
		try
		{
			await File.WriteAllTextAsync(localCsv, Csv().Replace("SITE CODE= TEST", "SITE CODE= LOCAL", StringComparison.Ordinal));
			await File.WriteAllTextAsync(duplicateCsv, Csv().Replace("SITE CODE= TEST", "SITE CODE= LOCAL", StringComparison.Ordinal));
			await File.WriteAllTextAsync(unrelatedCsv, Csv().Replace("SITE CODE= TEST", "SITE CODE= LATE", StringComparison.Ordinal)
				.Replace("2024 01 01 16 10 20", "2024 01 01 18 10 20", StringComparison.Ordinal));
			await File.WriteAllTextAsync(invalidCsv, "not a JMA waveform");
			using var importClient = new HttpClient(new FixtureHandler(_ => throw new InvalidOperationException("Import must not use the network.")));
			var importer = new JmaStationWaveformService(importClient, dataStore: dataStore);

			var import = await importer.ImportLocalCsvFilesAsync(Earthquake,
				[localCsv, duplicateCsv, unrelatedCsv, invalidCsv], CancellationToken.None);
			Assert.Equal(new LocalWaveformImportResult(1, 1, 2, 4), import);

			var saved = await dataStore.ReadEventAsync<StationWaveformArchive>(Earthquake, "waveforms-v1.json.gz", CancellationToken.None);
			Assert.True(saved!.IsLocalImport);
			Assert.Equal(0, saved.PublishedStationCount);
			Assert.Equal(1, saved.LocalImportedStationCount);
			Assert.Equal("LOCAL", Assert.Single(saved.Stations).Code);

			using var jmaClient = new HttpClient(new FixtureHandler(request => request.RequestUri!.AbsolutePath switch
			{
				"/archive/index.html" => Html(Index),
				"/archive/noto/index.html" => Html(Metadata + Station),
				"/archive/noto/data/station.csv" => Html(Csv()),
				_ => new(HttpStatusCode.NotFound),
			}));
			var completed = await new JmaStationWaveformService(jmaClient, Root, dataStore)
				.FindAsync(Earthquake, null, CancellationToken.None);
			Assert.Equal(2, completed!.Stations.Length);
			Assert.Equal(1, completed.JmaStationCount);
			Assert.Equal(1, completed.LocalImportedStationCount);
			Assert.Contains(completed.Stations, s => s.Code == "LOCAL");
			Assert.Contains(completed.Stations, s => s.Code == "TEST");
			Assert.Equal(1, completed.PublishedStationCount);
		}
		finally
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public async Task LocalCsvImportReadsJmaSiteCodeAndNameFromShiftJisHeader()
	{
		var directory = Path.Combine(Path.GetTempPath(), "kevi-jma-site-identity-" + Guid.NewGuid().ToString("N"));
		var dataStore = new HistoricalReplayDataStore(Path.Combine(directory, "cache"));
		var path = Path.Combine(directory, "acc20240101000167016.csv");
		try
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			Directory.CreateDirectory(directory);
			var csv = Csv().Replace("SITE CODE= TEST", "SITE CODE= 67016輪島市門前町走出", StringComparison.Ordinal);
			await File.WriteAllBytesAsync(path, Encoding.GetEncoding(932).GetBytes(csv));
			using var client = new HttpClient(new FixtureHandler(_ => throw new InvalidOperationException("Import must not use the network.")));

			var result = await new JmaStationWaveformService(client, dataStore: dataStore)
				.ImportLocalCsvFilesAsync(Earthquake, [path], CancellationToken.None);
			var saved = await dataStore.ReadEventAsync<StationWaveformArchive>(Earthquake, "waveforms-v1.json.gz", CancellationToken.None);

			Assert.Equal(1, result.Imported);
			var station = Assert.Single(saved!.Stations);
			Assert.Equal("67016", station.Code);
			Assert.Equal("輪島市門前町走出", station.Name);
		}
		finally
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public async Task MissingDataAndNetworkErrorsAreDistinct()
	{
		using var client = new HttpClient(new FixtureHandler(_ => Html("<html></html>")));
		Assert.Null(await new JmaStationWaveformService(client, Root).FindAsync(Earthquake, null, CancellationToken.None));
		using var failed = new HttpClient(new FixtureHandler(_ => new(HttpStatusCode.ServiceUnavailable)));
		await Assert.ThrowsAsync<HttpRequestException>(() => new JmaStationWaveformService(failed, Root).FindAsync(Earthquake, null, CancellationToken.None));
	}

	[Fact]
	public void PgaColorsClampToLegendAndHandleInvalidValues()
	{
		Assert.Equal(KyoshinMonitorDisplay.GetPgaColor(0.01), KyoshinMonitorDisplay.GetPgaColor(0));
		Assert.Equal(KyoshinMonitorDisplay.GetPgaColor(0.01), KyoshinMonitorDisplay.GetPgaColor(double.NaN));
		Assert.Equal(KyoshinMonitorDisplay.GetPgaColor(1000), KyoshinMonitorDisplay.GetPgaColor(10000));
		Assert.NotEqual(KyoshinMonitorDisplay.GetPgaColor(1), KyoshinMonitorDisplay.GetPgaColor(10));
	}

	private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };
	private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> Task.FromResult(respond(request));
	}
}
