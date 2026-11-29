using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.KyoshinMonitor;
using KyoshinMonitorLib;
using System.Net;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class JmaEewArchiveTests
{
	private static readonly DateTime Origin = new(2024, 1, 1, 16, 10, 22, 500);
	private static readonly HistoricalReplayHypocenter Earthquake = new(Origin, "石川県能登地方", new Location(37.5f, 137.2f), 7.6f, 16, JmaIntensity.Int7);
	private const string Summary = """
		<table id="hypocentral_element_list">
		<tr><td>令和 6年01月01日16時10分22.5秒</td><td>石川県能登地方</td><td>37</td><td>137</td><td>16km</td><td>7.6</td><td>７</td></tr>
		<tr><td>令和 6年01月01日16時10分9.5秒</td><td>石川県能登地方</td><td>37</td><td>137</td><td>10km</td><td>5.9</td><td>---</td></tr>
		</table>
		""";
	private const string Reports = """
		<table id="information_list">
		<tr class="eew_public_warning_row"><td>1</td><td>16時10分16.0秒</td><td>6.0</td><td>37.5</td><td>137.2</td><td>10km</td><td>5.5</td><td>※1</td></tr>
		<tr><td colspan="8"><table class="eew_estimate_intensity_lg_list">
		<tr><td rowspan="2">※1</td><td>震度５弱から５強程度</td><td>石川県能登</td></tr>
		<tr><td>長周期地震動階級４</td><td>石川県能登</td></tr>
		</table></td></tr>
		<tr><td>2</td><td>16時10分43.1秒</td><td>33.1</td><td>37.6</td><td>137.3</td><td>20km</td><td>6.6</td><td>※2</td></tr>
		<tr><td colspan="8"><table class="eew_estimate_intensity_lg_list">
		<tr><td>※2</td><td>震度６弱から６強程度</td><td>石川県能登、富山県東部</td></tr>
		</table></td></tr></table>
		""";

	[Fact(DisplayName = "公開アーカイブの入れ子テーブルを報数・小数秒・地域別予測震度に復元する")]
	public void ParsesNestedReportsWithoutTreatingLongPeriodClassAsIntensity()
	{
		var reports = JmaEewArchiveService.ParseReports(Summary + Reports, "20240101161010", Earthquake);
		Assert.Equal(2, reports.Length);
		Assert.Equal([1, 2], reports.Select(r => r.SerialNo));
		Assert.Equal(new DateTime(2024, 1, 1, 16, 10, 43, 100), reports[1].ReceiveTime);
		Assert.Equal(5.5f, reports[0].Hypocenter!.Magnitude);
		Assert.Equal(6.6f, reports[1].Hypocenter!.Magnitude);
		Assert.Equal(20, reports[1].Hypocenter!.Depth);
		Assert.Equal(new DateTime(2024, 1, 1, 16, 10, 9, 500), reports[0].Hypocenter!.OccurrenceTime);
		Assert.True(reports[0].ReceiveTime < Origin);
		Assert.All(reports, r => { Assert.True(r.IsWarning); Assert.False(r.IsFinal); });
		Assert.Equal(JmaIntensity.Int5Upper, reports[0].MaxIntensity);
		Assert.Equal(JmaIntensity.Int6Upper, reports[1].MaxIntensity);
		Assert.Single(reports[0].IntensityForecastMap!);
		Assert.Equal(JmaIntensity.Int5Upper, reports[0].IntensityForecastMap![390]);
		Assert.Equal(2, reports[1].IntensityForecastMap!.Count);
		Assert.Equal(JmaIntensity.Int6Upper, reports[1].IntensityForecastMap![380]);
		Assert.All(reports[1].IntensityForecastMap!.Values, i => Assert.Equal(JmaIntensity.Int6Upper, i));
	}

	[Fact(DisplayName = "古い別表参照形式と地域のない最大震度表記を解析する")]
	public void ParsesLegacyReferencesAndPlainMaximumIntensity()
	{
		var html = Summary + """
			<table id="information_list">
			<tr><td>1</td><td>16時10分30.0秒</td><td>20</td><td>37</td><td>137</td><td>10km</td><td>5</td><td>最大震度２程度以上</td></tr>
			<tr class="eew_public_warning_row"><td>2</td><td>16時10分32.0秒</td><td>22</td><td>37</td><td>137</td><td>10km</td><td>6</td><td>※1</td></tr>
			</table><table class="eew_estimate_intensity_list">
			<tr><td rowspan="2">※1</td><td>震度５弱程度</td><td>石川県能登</td></tr>
			<tr><td>震度４程度</td><td>富山県東部</td></tr></table>
			""";
		var reports = JmaEewArchiveService.ParseReports(html, "20240101161010", Earthquake);
		Assert.Equal(2, reports.Length);
		Assert.Equal(JmaIntensity.Int2, reports[0].MaxIntensity);
		Assert.True(reports[0].IsIntensityOver);
		Assert.False(reports[0].IsWarning);
		Assert.Null(reports[0].IntensityForecastMap);
		Assert.True(reports[1].IsWarning);
		Assert.Equal(2, reports[1].IntensityForecastMap!.Count);
		Assert.Equal(JmaIntensity.Int5Lower, reports[1].MaxIntensity);
	}

	[Fact(DisplayName = "同時刻の別地震や不正な表は再生対象にしない")]
	public void RejectsMismatchedEventsAndMalformedPages()
	{
		foreach (var earthquake in new[] { Earthquake with { Place = "福島県沖" }, Earthquake with { Magnitude = 4 }, Earthquake with { OccurrenceTime = Origin.AddSeconds(20) } })
			Assert.Empty(JmaEewArchiveService.ParseReports(Summary + Reports, "20240101161010", earthquake));
		Assert.Empty(JmaEewArchiveService.ParseReports(Summary, "20240101161010", Earthquake));
		Assert.Empty(JmaEewArchiveService.ParseReports(Summary + Reports, "invalid", Earthquake));
	}

	[Fact(DisplayName = "午前0時をまたいだ発表時刻を翌日として復元する")]
	public void HandlesMidnightRollover()
	{
		var origin = new DateTime(2024, 1, 1, 23, 59, 58);
		var html = Summary.Replace("16時10分22.5秒", "23時59分58.0秒") + Reports
			.Replace("16時10分16.0秒", "23時59分59.5秒").Replace("16時10分43.1秒", "00時00分02.1秒");
		var reports = JmaEewArchiveService.ParseReports(html, "20240101235958", Earthquake with { OccurrenceTime = origin });
		Assert.Equal(2, reports.Length);
		Assert.Equal(new DateTime(2024, 1, 2, 0, 0, 2, 100), reports[1].ReceiveTime);
	}

	[Fact(DisplayName = "秒のない発震時刻を同じ分の地震と照合し波面にはカタログの秒を使用する")]
	public void SupportsMinutePrecisionSummaryAndYearBoundary()
	{
		var html = Summary.Replace("16時10分22.5秒", "16時10分") + Reports;
		var reports = JmaEewArchiveService.ParseReports(html, "20240101161010", Earthquake);
		Assert.Equal(2, reports.Length);
		Assert.Equal(Origin, reports[1].Hypocenter!.OccurrenceTime);
		Assert.Empty(JmaEewArchiveService.ParseReports(html, "20240101161010", Earthquake with { OccurrenceTime = Origin.AddMinutes(1) }));

		var yearEnd = new DateTime(2023, 12, 31, 23, 59, 59);
		html = Summary.Replace("01月01日16時10分22.5秒", "12月31日23時59分59.0秒") + Reports
			.Replace("16時10分16.0秒", "00時00分01.0秒").Replace("16時10分43.1秒", "00時00分05.0秒");
		reports = JmaEewArchiveService.ParseReports(html, "20240101000000", Earthquake with { OccurrenceTime = yearEnd });
		Assert.Equal(2, reports.Length);
		Assert.All(reports, r => Assert.Equal(yearEnd, r.Hypocenter!.OccurrenceTime));
	}

	[Fact(DisplayName = "シーク時にはその時点の最新報のみを復元し未来・期限切れの報を表示しない")]
	public void SeekSnapshotsRestoreOnlyReportsAvailableAtTheTargetTime()
	{
		var reports = JmaEewArchiveService.ParseReports(Summary + Reports, "20240101161010", Earthquake);
		Assert.Empty(JmaEewArchiveService.GetSnapshot(reports, reports[0].ReceiveTime.AddTicks(-1)));
		Assert.Equal(1, Assert.Single(JmaEewArchiveService.GetSnapshot(reports, Origin)).SerialNo);
		Assert.Equal(2, Assert.Single(JmaEewArchiveService.GetSnapshot(reports, reports[1].ReceiveTime)).SerialNo);
		Assert.Empty(JmaEewArchiveService.GetSnapshot(reports, reports[1].ReceiveTime.AddMinutes(3)));
		Assert.Equal(1, Assert.Single(JmaEewArchiveService.GetSnapshot(reports, Origin)).SerialNo);
	}

	[Fact(DisplayName = "シーク時には予報と警報電文を別々に復元し取消報を優先する")]
	public void SeekSnapshotsKeepForecastAndWarningTracksSeparately()
	{
		var forecast = JmaEewArchiveService.ParseReports(Summary + Reports, "20240101161010", Earthquake)[0];
		var warning = forecast with
		{
			ReceiveTime = forecast.ReceiveTime.AddSeconds(10),
			SerialNo = 1,
			IsWarning = true,
			IsWarningTelegram = true,
			WarningAreas = new()
			{
				DisplaySource = "warning",
				SerialNo = 1,
				Codes = [200],
				Names = ["warning"],
				IsWarningTelegram = true,
			},
		};
		var cancelledWarning = warning with
		{
			ReceiveTime = warning.ReceiveTime.AddSeconds(10),
			IsCancelled = true,
			IsTrueCancelled = true,
		};

		var snapshot = JmaEewArchiveService.GetSnapshot([forecast, warning, cancelledWarning], cancelledWarning.ReceiveTime);
		Assert.Equal(2, snapshot.Length);
		Assert.Contains(snapshot, report => !report.IsWarningTelegram && !report.IsCancelled);
		var restoredWarning = Assert.Single(snapshot, report => report.IsWarningTelegram);
		Assert.True(restoredWarning.IsCancelled);
		Assert.True(restoredWarning.IsTrueCancelled);
	}

	[Fact(DisplayName = "強震モニタの時系列EEWを復元し未来・期限切れ・訓練データを除外する")]
	public void ParsesHistoricalMonitorReportsWithoutAcceptingStaleOrFutureData()
	{
		const string json = """
			{"report_id":"20261025150429","report_num":"4","origin_time":"20261025150420",
			"report_time":"2026/10/25 15:05:17","region_name":"福島県沖","latitude":"37.8","longitude":"141.8",
			"depth":"40km","magunitude":"4.1","calcintensity":"2","is_final":true,"is_cancel":false,"isTraining":false,"alertflg":"予報"}
			""";
		var time = new DateTime(2026, 10, 25, 15, 5, 18);
		var report = ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json, time);
		Assert.NotNull(report);
		Assert.Equal(time, report.ReceiveTime);
		Assert.Equal(4, report.SerialNo);
		Assert.True(report.IsFinal);
		Assert.False(report.IsCancelled);
		Assert.Equal(4.1f, report.Hypocenter!.Magnitude);
		Assert.Equal(40, report.Hypocenter.Depth);
		Assert.Equal(JmaIntensity.Int2, report.MaxIntensity);
		Assert.Equal(141.8f, report.Hypocenter.Location!.Longitude);
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json, time.AddSeconds(-2)));
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json, time.AddMinutes(4)));
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json.Replace("\"isTraining\":false", "\"isTraining\":true"), time));
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json.Replace("\"isTraining\":false", "\"is_training\":true"), time));
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json.Replace("\"isTraining\":false", "\"is_training\":\"true\""), time));
		Assert.NotNull(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json.Replace("\"isTraining\":false", "\"is_training\":false"), time));
		Assert.Null(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport("{}", time));
		Assert.True(ReplayFileEarthquakeInformationHost.ParseHistoricalKyoshinReport(json.Replace("\"is_cancel\":false", "\"is_cancel\":true"), time)!.IsTrueCancelled);
	}

	[Fact(DisplayName = "予報・警報一覧を検証し旧URLへフォールバックして取得結果を再利用する")]
	public async Task ProviderMatchesBothIndexesAndCachesVerifiedArchive()
	{
		var requested = new List<string>();
		using var client = new HttpClient(new FixtureHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			requested.Add(path);
			return path switch
			{
				"/pub_hist/index.html" => Html("""
					<table><tr><td>2024/01/01 16:10</td><td>石川県能登地方</td><td>7.6</td><td>7</td>
					<td><a href="./2024/01/20240101161010/reachtime/reachtime.html">O</a></td></tr></table>
					"""),
				"/fc_hist/index.html" => Html("<table></table>"),
				"/pub_hist/2024/01/20240101161010/content/content_out.html" => Html(Summary + Reports),
				_ => new(HttpStatusCode.NotFound),
			};
		}));
		var service = new JmaEewArchiveService(client, new Uri("https://examplecom/"));
		var result = await service.FindAsync(Earthquake, CancellationToken.None);
		Assert.Equal(2, result!.Reports.Length);
		Assert.EndsWith("/content/content_out.html", result.Source.AbsolutePath);
		Assert.NotNull(await service.FindAsync(Earthquake, CancellationToken.None));
		Assert.Equal(5, requested.Count);
		Assert.Null(await service.FindAsync(Earthquake with { Place = "別の地震" }, CancellationToken.None));
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.FindAsync(Earthquake, cancellation.Token));
	}

	[Fact(DisplayName = "通信失敗と該当アーカイブなしを区別する")]
	public async Task ProviderDoesNotTreatNetworkFailureAsAnEmptyArchive()
	{
		using var client = new HttpClient(new FixtureHandler(_ => new(HttpStatusCode.ServiceUnavailable)));
		var service = new JmaEewArchiveService(client, new Uri("https://examplecom/"));
		await Assert.ThrowsAsync<HttpRequestException>(() => service.FindAsync(Earthquake, CancellationToken.None));

		using var partiallyAvailable = new HttpClient(new FixtureHandler(request => request.RequestUri!.AbsolutePath.StartsWith("/pub_hist/")
			? new(HttpStatusCode.ServiceUnavailable) : Html("<table></table>")));
		service = new JmaEewArchiveService(partiallyAvailable, new Uri("https://examplecom/"));
		await Assert.ThrowsAsync<HttpRequestException>(() => service.FindAsync(Earthquake, CancellationToken.None));
	}

	[Fact(DisplayName = "实时接收的EEW档案无需网络即可回放")]
	public async Task ProviderUsesRealtimeArchiveWithoutHttp()
	{
		var directory = Path.Combine(Path.GetTempPath(), "kevi-eew-realtime-" + Guid.NewGuid().ToString("N"));
		try
		{
			var dataStore = new HistoricalReplayDataStore(directory);
			var report = new Eew
			{
				Id = "20240101161022", Source = EewSource.Dmdata, DisplaySource = "realtime",
				ReceiveTime = Earthquake.OccurrenceTime.AddSeconds(10), SerialNo = 1, IsFinal = false, IsWarning = false,
				Hypocenter = new()
				{
					OccurrenceTime = Earthquake.OccurrenceTime,
					Place = Earthquake.Place,
					Location = Earthquake.Location,
					Magnitude = Earthquake.Magnitude,
					Depth = Earthquake.Depth,
					IsTemporary = false,
				},
			};
			Assert.True(await dataStore.WriteRealtimeEewArchiveAsync(Earthquake, new JmaEewArchive(new("app://realtime-eew/test"), [report]), CancellationToken.None));
			using var client = new HttpClient(new FixtureHandler(_ => throw new InvalidOperationException("HTTP is forbidden.")));

			var archive = await new JmaEewArchiveService(client, dataStore: dataStore).FindAsync(Earthquake, CancellationToken.None);

			Assert.Equal(report.Id, Assert.Single(archive!.Reports).Id);
		}
		finally
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}
	}

	private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };
	private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> Task.FromResult(respond(request));
	}
}
