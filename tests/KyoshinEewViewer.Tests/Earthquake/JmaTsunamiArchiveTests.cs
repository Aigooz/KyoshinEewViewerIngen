using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinEewViewer.Series.Tsunami.Models;
using KyoshinMonitorLib;
using System.Net;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class JmaTsunamiArchiveTests
{
	private static readonly Uri Root = new("https://example.com/eqev/data/tsunamihyoka/");
	private static readonly Uri EventPage = new(Root, "20110311Tohokuchihoutaiheiyouoki/index.html");
	private static readonly HistoricalReplayHypocenter TohokuEarthquake = new(
		new(2011, 3, 11, 14, 46, 0), "三陸沖", new Location(38.1f, 142.8f), 9.0f, 24, JmaIntensity.Int7);

	private const string Index = "<a href='20110311Tohokuchihoutaiheiyouoki/index.html'>2011年3月11日 東北地方太平洋沖地震</a>";

	[Fact]
	public void FormatsArchiveForecastHeightsAlongsideMatchingReplayAreas()
	{
		var observations = new[]
		{
			new HistoricalTsunamiObservation("宮城県", "大津波(10m以上)", "8.6m以上※1"),
			new HistoricalTsunamiObservation("岩手県", "大津波(10m以上)", "8.5m以上※1"),
		};

		Assert.Equal("宮城県（10m以上）、福島県",
			ReplayFileEarthquakeInformationHost.FormatHistoricalTsunamiAreas(["宮城県", "福島県"], observations));
	}

	[Fact]
	public void LeavesAreasUnchangedWhenArchiveHasNoForecastForThem()
	{
		Assert.Equal("宮城県、岩手県", ReplayFileEarthquakeInformationHost.FormatHistoricalTsunamiAreas(
			["宮城県", "岩手県"], [new("宮城県", "", "8.6m以上") ]));
	}

	[Fact]
	public void BuildsAllActiveTsunamiAreasInSeverityOrderWithArchiveForecastHeights()
	{
		var observations = new[]
		{
			new HistoricalTsunamiObservation("宮城県", "大津波(10m以上)", "8.6m以上"),
			new HistoricalTsunamiObservation("静岡県", "津波注意(0.5m)", "観測されず"),
		};
		var state = new HistoricalTsunamiState(
			["宮城県"], ["北海道太平洋沿岸中部"], ["静岡県"], ["沖縄本島地方"]);

		var areas = ReplayFileEarthquakeInformationHost.BuildHistoricalTsunamiAreas(state, observations);

		Assert.Equal(["宮城県", "北海道太平洋沿岸中部", "静岡県", "沖縄本島地方"], areas.Select(area => area.Area));
		Assert.Equal(["10m以上", "", "0.5m", ""], areas.Select(area => area.Forecast));
		Assert.Equal([TsunamiLevel.MajorWarning, TsunamiLevel.Warning, TsunamiLevel.Advisory, TsunamiLevel.Forecast],
			areas.Select(area => area.Level));
	}

	private const string EventPageHtml = """
		<a id="jishin"></a><h2>地震の概要</h2>
		<table class="data mtx">
		  <tr><th>発震時刻</th><th>震央</th><th>緯度</th><th>経度</th><th>深さ</th><th>M</th><th>Mw</th></tr>
		  <tr><td>2011年３月11日 14時46分</td><td>三陸沖</td><td>北緯38度</td><td>東経142度</td><td>24km</td><td>9.0 *</td><td>9.0</td></tr>
		</table>
		<a id="warn"></a><h2>発表した津波警報・注意報の概要</h2>
		<table class="data mtx">
		  <tr><th colspan="2">発表時刻</th><th>概要</th><th>発表予報区</th></tr>
		  <tr><td>３月11日</td><td>14時49分</td><td>津波警報・注意報発表</td><td>
		    <span>津波警報（大津波）：　岩手県、宮城県、福島県<br /></span>
		    <span>津波警報（津波）：　北海道太平洋沿岸中部、青森県太平洋沿岸<br /></span>
		    津波注意報：　千葉県内房、静岡県<br />
		    →<a href="04_03_00_20110311145000.png">津波警報・注意報発表予報区（地図、png形式）</a>
		  </td></tr>
		  <tr><td></td><td>15時14分</td><td>津波警報・注意報発表</td><td>
		    <span>津波警報（大津波）：　青森県太平洋沿岸、岩手県<br /></span>
		    津波注意報：　北海道日本海沿岸南部<br />
		    →<a href="04_03_00_20110311151411.png">予報区図</a>
		  </td></tr>
		  <tr><td>３月12日</td><td>03時20分</td><td>津波警報・注意報発表</td><td>
		    津波警報（大津波）：　岩手県<br />
		    →<a href="04_03_00_20110312032000.png">予報区図</a>
		  </td></tr>
		  <tr><td></td><td>03時30分</td><td>津波警報（大津波）解除</td><td>津波警報（大津波）解除：岩手県</td></tr>
		  <tr><td>３月13日</td><td>17時58分</td><td>津波注意報解除</td><td><span></span>全ての予報区</td></tr>
		</table>
		<a id="kansoku"></a><h2>津波の観測</h2>
		<table class="data mtx">
		  <tr><th>津波予報区</th><th>予測</th><th>観測最大</th></tr>
		  <tr><td>北海道太平洋沿岸東部</td><td>大津波（6m）</td><td>286cm</td></tr>
		  <tr><td>宮城県</td><td>大津波（10m以上）</td><td>8.6m以上※1</td></tr>
		  <tr><td>秋田県</td><td>津波注意（0.5m）</td><td>観測されず（潮位データ欠測）</td></tr>
		</table>
		<img alt="震央分布図" src="./epicenter.png" />
		<img alt="日本国内の検潮所で観測した津波の最大の高さの分布" src="tsunami_height3.png" />
		<img alt="検潮所の潮位記録" src="hakei1.png" />
		<img alt="日本国内の主な検潮所の潮位記録" src="hakei2.png" />
		""";

	[Fact]
	public void ParsesTohokuArchiveUpdatesObservationsAndAllRelevantCharts()
	{
		var archive = JmaTsunamiArchiveService.ParseArchive(EventPageHtml, EventPage)!;

		Assert.NotNull(archive);
		Assert.Equal(new DateTime(2011, 3, 11, 14, 46, 0), archive.OriginTime);
		Assert.Equal("三陸沖", archive.Place);
		Assert.Equal(9.0f, archive.Magnitude);
		Assert.Equal(5, archive.Updates.Length);

		var first = archive.Updates[0];
		Assert.Equal(new DateTime(2011, 3, 11, 14, 49, 0), first.PublishedAt);
		Assert.Equal(["岩手県", "宮城県", "福島県"], first.MajorWarningAreas);
		Assert.Equal(["北海道太平洋沿岸中部", "青森県太平洋沿岸"], first.WarningAreas);
		Assert.Equal(["千葉県内房", "静岡県"], first.AdvisoryAreas);
		Assert.Equal(new Uri(EventPage, "04_03_00_20110311145000.png"), first.MapUri);

		Assert.Equal(new DateTime(2011, 3, 12, 3, 20, 0), archive.Updates[2].PublishedAt);
		var levelCleared = archive.Updates[3];
		Assert.Equal(["岩手県"], levelCleared.MajorWarningAreasCleared);
		Assert.Null(levelCleared.MajorWarningAreas);

		var cleared = archive.Updates[4];
		Assert.Equal(new DateTime(2011, 3, 13, 17, 58, 0), cleared.PublishedAt);
		Assert.True(cleared.AllAreasCleared);
		Assert.Null(cleared.MajorWarningAreas);
		Assert.Null(cleared.WarningAreas);
		Assert.Null(cleared.AdvisoryAreas);

		Assert.Equal(3, archive.Observations.Length);
		Assert.Equal("大津波(6m)", archive.Observations[0].Forecast);
		Assert.Equal("286cm", archive.Observations[0].ObservedHeight);
		Assert.Equal("観測されず(潮位データ欠測)", archive.Observations[2].ObservedHeight);
		Assert.Equal(3, archive.ObservationImages.Length);
		Assert.Contains(archive.ObservationImages, image => image.Title.Contains("最大の高さの分布", StringComparison.Ordinal));
		Assert.Contains(archive.ObservationImages, image => image.Title == "検潮所の潮位記録");
		Assert.Contains(archive.ObservationImages, image => image.Title == "日本国内の主な検潮所の潮位記録");
		Assert.DoesNotContain(archive.ObservationImages, image => image.Title == "震央分布図");
		Assert.All(archive.ObservationImages, image =>
		{
			Assert.Equal(EventPage.Host, image.Source.Host);
			Assert.StartsWith("/eqev/data/tsunamihyoka/20110311Tohokuchihoutaiheiyouoki/", image.Source.AbsolutePath, StringComparison.Ordinal);
		});
	}

	[Fact]
	public async Task FindsMatchingArchiveFromJmaIndexAndRejectsUnrelatedEvents()
	{
		using var client = new HttpClient(new FixtureHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/eqev/data/tsunamihyoka/index.html" => Html(Index),
			"/eqev/data/tsunamihyoka/20110311Tohokuchihoutaiheiyouoki/index.html" => Html(EventPageHtml),
			_ => new(HttpStatusCode.NotFound),
		}));
		var service = new JmaTsunamiArchiveService(client, new Uri(Root, "index.html"));

		var archive = await service.FindAsync(TohokuEarthquake, CancellationToken.None);
		Assert.NotNull(archive);
		Assert.Equal(5, archive.Updates.Length);
		Assert.Null(await service.FindAsync(TohokuEarthquake with { OccurrenceTime = TohokuEarthquake.OccurrenceTime.AddMinutes(1) }, CancellationToken.None));
	}

	[Fact]
	public void RejectsPagesWithoutEarthquakeAndTsunamiWarningSections()
		=> Assert.Null(JmaTsunamiArchiveService.ParseArchive("<html><h1>津波について</h1></html>", EventPage));

	[Theory]
	[InlineData("<p><a id='jishin'></a></p>", "<p><a id='warn'></a></p>")]
	[InlineData("<a name='jishin'></a>", "<a name='warn'></a>")]
	public void AcceptsNestedAndLegacyAnchorsAndSixColumnForeignEarthquakes(string eventAnchor, string warningAnchor)
	{
		var html = eventAnchor + """
			<table class='data'><tr><td>2023年12月２日23時37分</td><td>フィリピン付近</td>
			<td>北緯</td><td>東経</td><td>深さ</td><td>Mw7.5</td></tr></table>
			""" + warningAnchor + """
			<table class='data'><tr><td>12月２日</td><td>23時56分</td><td>津波注意報発表</td>
			<td>津波注意報：静岡県、宮古島・八重山地方</td></tr>
			<tr><td>12月３日</td><td>７時０分</td><td>津波注意報発表（津波注意報を一部解除）</td><td>津波注意報：静岡県</td></tr>
			<tr><td></td><td>９時０分</td><td>津波注意報解除</td><td>上記全ての予報区</td></tr></table>
			""";
		var archive = JmaTsunamiArchiveService.ParseArchive(html, EventPage)!;
		Assert.NotNull(archive);
		Assert.Equal(7.5f, archive.Magnitude);
		Assert.Equal(new DateTime(2023, 12, 3, 7, 0, 0), archive.Updates[1].PublishedAt);
		Assert.Equal(["静岡県"], HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 1).AdvisoryAreas);
		Assert.True(archive.Updates[^1].AllAreasCleared);
	}

	[Fact]
	public void ParsesModernLabelsWithBrSeparatorsAndDoesNotTreatPublicationAsAllClear()
	{
		var html = EventPageHtml.Replace("津波警報（大津波）：", "大津波警報：", StringComparison.Ordinal)
			.Replace("津波警報（津波）：", "津波警報：", StringComparison.Ordinal)
			.Replace("<br /></span>\n", "<br /></span>", StringComparison.Ordinal);
		var archive = JmaTsunamiArchiveService.ParseArchive(html, EventPage)!;
		Assert.Equal(["岩手県", "宮城県", "福島県"], archive.Updates[0].MajorWarningAreas!);
		Assert.Equal(["北海道太平洋沿岸中部", "青森県太平洋沿岸"], archive.Updates[0].WarningAreas!);
		Assert.False(archive.Updates[0].AllAreasCleared);
		Assert.True(archive.Updates[0].IsFullSnapshot);
	}

	[Fact]
	public void ReadsUnlabelledAdvisoriesAndKeepsExplicitAreaAdditionsAsDeltas()
	{
		var table = new AngleSharp.Html.Parser.HtmlParser().ParseDocument("""
			<table><tr><td>１月４日</td><td>10時08分</td><td>津波注意報発表</td><td>発表予報区：静岡県、伊豆諸島<br>→<a href='map.png'>地図</a></td></tr>
			<tr><td></td><td>10時31分</td><td>津波注意報を切り替え（津波注意報の追加）</td><td>津波注意報を追加で発表した予報区：宮崎県、奄美諸島・トカラ列島</td></tr>
			<tr><td></td><td>15時45分</td><td>全ての津波注意報解除</td><td></td></tr></table>
			""").QuerySelector("table")!;
		var updates = JmaTsunamiArchiveService.ParseUpdates(table, 2009, EventPage);
		Assert.Equal(3, updates.Length);
		Assert.False(updates[1].IsFullSnapshot);
		var state = HistoricalTsunamiTimeline.GetStateAtIndex(updates, 1);
		Assert.Equal(4, state.AdvisoryAreas.Length);
		Assert.Contains("奄美群島・トカラ列島", state.AdvisoryAreas);
		Assert.True(updates[^1].AllAreasCleared);
	}

	[Fact]
	public void IndexDoesNotIncludeItsOwnFragmentLinks()
	{
		var candidates = JmaTsunamiArchiveService.ParseIndex(Index + "<a href='#nheader'>上へ</a>", new Uri(Root, "index.html"));
		Assert.Single(candidates);
	}

	[Fact]
	public void AcceptsShortAdvisorySummaryAndRowspannedDatesWithoutInventingMapLinks()
	{
		var table = new AngleSharp.Html.Parser.HtmlParser().ParseDocument("""
			<table><tr><td rowspan='2'>10月４日</td><td>22時32分</td><td>注意報発表</td><td>宮古島・八重山地方<br>→<a href='map.png'>地図</a></td></tr>
			<tr><td>23時15分</td><td>津波注意報解除</td><td>全ての予報区</td></tr></table>
			""").QuerySelector("table")!;
		var updates = JmaTsunamiArchiveService.ParseUpdates(table, 2010, EventPage);
		Assert.Equal(2, updates.Length);
		Assert.Equal(["宮古島・八重山地方"], updates[0].AdvisoryAreas!);
		Assert.Equal(new DateTime(2010, 10, 4, 23, 15, 0), updates[1].PublishedAt);
		Assert.True(updates[1].AllAreasCleared);
		Assert.Null(updates[1].MapUri);
	}

	[Fact]
	public async Task NotoTimelineIsAvailableWithoutHttpAndMatchesOnlyTheMainshock()
	{
		var earthquake = new HistoricalReplayHypocenter(new(2024, 1, 1, 16, 10, 22), "石川県能登地方",
			new Location(37.5f, 137.3f), 7.6f, 16, JmaIntensity.Int7);
		using var client = new HttpClient(new FixtureHandler(_ => throw new InvalidOperationException("HTTP forbidden")));
		var archive = (await new JmaTsunamiArchiveService(client, dataStore: HistoricalReplayDataStore.Disabled)
			.FindAsync(earthquake, CancellationToken.None))!;
		Assert.Equal(7, archive.Updates.Length);
		Assert.Equal(new DateTime(2024, 1, 1, 16, 12, 0), archive.Updates[0].PublishedAt);
		Assert.Equal(-1, HistoricalTsunamiTimeline.GetUpdateIndexAtTime(archive.Updates, new(2024, 1, 1, 16, 11, 59)));
		var firstIndex = HistoricalTsunamiTimeline.GetUpdateIndexAtTime(archive.Updates, new(2024, 1, 1, 16, 13, 20));
		var first = HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, firstIndex);
		Assert.Empty(first.MajorWarningAreas);
		Assert.Equal(5, first.WarningAreas.Length);
		Assert.Equal(11, first.AdvisoryAreas.Length);
		Assert.Equal(["石川県能登"], HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 1).MajorWarningAreas);
		Assert.Equal(8, HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 2).WarningAreas.Length);
		Assert.Equal(21, HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 3).AdvisoryAreas.Length);
		Assert.Equal(19, HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 4).AdvisoryAreas.Length);
		Assert.Equal(17, HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 5).AdvisoryAreas.Length);
		Assert.Empty(HistoricalTsunamiTimeline.GetStateAtIndex(archive.Updates, 6).AdvisoryAreas);
		Assert.NotNull(HistoricalTsunamiTimeline.ToMapInfo(first));
		Assert.Null(BundledHistoricalTsunamiArchives.Find(earthquake with { OccurrenceTime = earthquake.OccurrenceTime.AddMinutes(-4) }));
		Assert.Null(BundledHistoricalTsunamiArchives.Find(earthquake with { Magnitude = 5.7f }));
	}

	[Fact]
	public async Task ReplacesLegacyBrokenCacheAndThenReloadsWithoutHttp()
	{
		var path = Path.Combine(Path.GetTempPath(), "kevi-tsunami-" + Guid.NewGuid().ToString("N"));
		try
		{
			var store = new HistoricalReplayDataStore(path);
			var old = JmaTsunamiArchiveService.ParseArchive(EventPageHtml, EventPage)! with { ParserVersion = 0, Updates = [] };
			await store.WriteEventAsync(TohokuEarthquake, "tsunami-v1.json.gz", old, CancellationToken.None);
			using var client = new HttpClient(new FixtureHandler(request => Html(request.RequestUri!.AbsolutePath.EndsWith("tsunamihyoka/index.html", StringComparison.Ordinal) ? Index : EventPageHtml)));
			var updated = await new JmaTsunamiArchiveService(client, new Uri(Root, "index.html"), store).FindAsync(TohokuEarthquake, CancellationToken.None);
			Assert.Equal(JmaTsunamiArchiveService.CurrentParserVersion, updated!.ParserVersion);
			using var offline = new HttpClient(new FixtureHandler(_ => throw new InvalidOperationException("HTTP forbidden")));
			var reloaded = await new JmaTsunamiArchiveService(offline, new Uri(Root, "index.html"), store).FindAsync(TohokuEarthquake, CancellationToken.None);
			Assert.Equal(5, reloaded!.Updates.Length);
		}
		finally
		{
			if (Directory.Exists(path)) Directory.Delete(path, true);
		}
	}

	private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

	private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> Task.FromResult(respond(request));
	}
}
