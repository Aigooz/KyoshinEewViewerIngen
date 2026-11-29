using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinMonitorLib;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed record JmaEewArchive(Uri Source, Models.Eew[] Reports);
internal sealed record JmaEewArchiveCandidate(Uri Source, string EventId, DateTime Time, string Place, float? Magnitude);

internal sealed class JmaEewArchiveService(HttpClient client, Uri? archiveRoot = null, HistoricalReplayDataStore? dataStore = null)
{
	private readonly HistoricalReplayDataStore _dataStore = dataStore ?? (archiveRoot == null ? HistoricalReplayDataStore.Default : HistoricalReplayDataStore.Disabled);
	private readonly Uri _root = archiveRoot ?? new("https://www.data.jma.go.jp/eew/data/nc/");
	private readonly Dictionary<Uri, (DateTime Fetched, string Html)> _cache = [];
	private readonly SemaphoreSlim _gate = new(1, 1);
	private static readonly IReadOnlyDictionary<string, int> SubdivisionCodes =
		CsvDictionary.AreaForecastLocalE_AreaInformationCity_PointSeismicIntensity.Values
			.DistinctBy(a => a.SubdivisionCode)
			.ToDictionary(a => Normalize(a.SubdivisionName), a => a.SubdivisionCode, StringComparer.Ordinal);

	public async Task<JmaEewArchive?> FindAsync(HistoricalReplayHypocenter earthquake, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			if (await _dataStore.ReadEventAsync<JmaEewArchive>(earthquake, "eew-v1.json.gz", cancellationToken) is { Reports.Length: > 0 } local)
				return local;
			if (await _dataStore.ReadRealtimeEewArchiveAsync(earthquake, cancellationToken) is { Reports.Length: > 0 } realtime)
				return realtime;
			var candidates = new List<JmaEewArchiveCandidate>();
			Exception? failure = null;
			var successfulIndexes = 0;
			foreach (var path in new[] { "pub_hist/index.html", "fc_hist/index.html" })
			{
				try
				{
					var uri = new Uri(_root, path);
					var html = await FetchAsync(uri, cancellationToken);
					if (html == null)
						continue;
					successfulIndexes++;
					candidates.AddRange(ParseIndex(html, uri));
				}
				catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
				{
					failure = ex;
				}
			}
			if (successfulIndexes == 0 && failure != null)
				throw new HttpRequestException("気象庁の過去の緊急地震速報一覧を取得できませんでした。", failure);

			var matches = candidates
				.Where(c => Math.Abs((c.Time - earthquake.OccurrenceTime).TotalSeconds) < 65)
				.Where(c => string.IsNullOrWhiteSpace(earthquake.Place) || Normalize(c.Place) == Normalize(earthquake.Place))
				.Where(c => c.Magnitude == null || earthquake.Magnitude == null || Math.Abs(c.Magnitude.Value - earthquake.Magnitude.Value) <= 0.6)
				.OrderBy(c => Math.Abs((c.Time - earthquake.OccurrenceTime).TotalSeconds))
				.DistinctBy(c => c.Source).Take(4);
			foreach (var candidate in matches)
			{
				var source = candidate.Source;
				var html = await FetchAsync(source, cancellationToken);
				if (html == null && source.AbsolutePath.EndsWith("/fc/index.html", StringComparison.Ordinal))
				{
					source = new Uri(source, "../content/content_out.html");
					html = await FetchAsync(source, cancellationToken);
				}
				if (html == null)
					continue;
				var reports = ParseReports(html, candidate.EventId, earthquake);
				if (reports.Length > 0)
				{
					var archive = new JmaEewArchive(source, reports);
					await _dataStore.WriteEventAsync(earthquake, "eew-v1.json.gz", archive, cancellationToken);
					return archive;
				}
			}
			if (failure != null)
				throw new HttpRequestException("気象庁の過去の緊急地震速報一覧を取得できませんでした。", failure);
			return null;
		}
		finally { _gate.Release(); }
	}

	private async Task<string?> FetchAsync(Uri uri, CancellationToken cancellationToken)
	{
		if (_cache.TryGetValue(uri, out var cached) && DateTime.UtcNow - cached.Fetched < TimeSpan.FromMinutes(10))
			return cached.Html;
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(8));
		using var response = await client.GetAsync(uri, timeout.Token);
		if (response.StatusCode == HttpStatusCode.NotFound)
			return null;
		response.EnsureSuccessStatusCode();
		var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
		var encoding = response.Content.Headers.ContentType?.CharSet?.Trim('"');
		var html = (string.IsNullOrEmpty(encoding) ? Encoding.UTF8 : Encoding.GetEncoding(encoding)).GetString(bytes);
		if (_cache.Count >= 12)
			_cache.Remove(_cache.MinBy(p => p.Value.Fetched).Key);
		_cache[uri] = (DateTime.UtcNow, html);
		return html;
	}

	internal static JmaEewArchiveCandidate[] ParseIndex(string html, Uri source)
	{
		var document = new HtmlParser().ParseDocument(html);
		var results = new List<JmaEewArchiveCandidate>();
		foreach (var row in document.QuerySelectorAll("tr"))
		{
			var cells = Cells(row);
			if (cells.Length < 4 || !DateTime.TryParseExact(Text(cells[0]), "yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
				continue;
			foreach (var link in row.QuerySelectorAll("a[href]"))
			{
				var href = link.GetAttribute("href")!;
				var id = Regex.Match(href, @"/(\d{14})/").Groups[1].Value;
				if (id.Length != 14 || !Uri.TryCreate(source, href, out var uri) || uri.Host != source.Host)
					continue;
				if (uri.AbsolutePath.EndsWith("/reachtime/reachtime.html", StringComparison.Ordinal))
					uri = new Uri(uri, "../fc/index.html");
				else if (!uri.AbsolutePath.EndsWith("/index.html", StringComparison.Ordinal))
					continue;
				results.Add(new(uri, id, time, Text(cells[1]), Number(Text(cells[2]))));
			}
		}
		return results.DistinctBy(c => c.Source).ToArray();
	}

	internal static Models.Eew[] ParseReports(string html, string eventId, HistoricalReplayHypocenter earthquake)
	{
		if (!DateTime.TryParseExact(eventId, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var detection))
			return [];
		var document = new HtmlParser().ParseDocument(html);
		var table = document.QuerySelector("#information_list");
		if (table == null)
			return [];
		var origins = new List<DateTime>();
		var matched = false;
		foreach (var row in document.QuerySelectorAll("#hypocentral_element_list tr"))
		{
			var cells = Cells(row);
			if (cells.Length < 7 || !TryOrigin(Text(cells[0]), detection, out var origin, out var hasSeconds))
				continue;
			var matchesTime = hasSeconds
				? Math.Abs((origin - earthquake.OccurrenceTime).TotalSeconds) <= (earthquake.OccurrenceTime.Second == 0 ? 60 : 2)
				: origin.Ticks / TimeSpan.TicksPerMinute == earthquake.OccurrenceTime.Ticks / TimeSpan.TicksPerMinute;
			origins.Add(!hasSeconds && matchesTime ? earthquake.OccurrenceTime : origin);
			if (matchesTime &&
				(string.IsNullOrWhiteSpace(earthquake.Place) || Normalize(Text(cells[1])) == Normalize(earthquake.Place)) &&
				(Number(Text(cells[5])) is not { } magnitude || earthquake.Magnitude == null || Math.Abs(magnitude - earthquake.Magnitude.Value) <= 0.6))
				matched = true;
		}
		if (!matched)
			return [];

		var reports = new List<Models.Eew>();
		var legacyDetails = new Dictionary<string, List<IElement>>();
		foreach (var detailTable in document.QuerySelectorAll("table.eew_estimate_intensity_list"))
		{
			string? reference = null;
			foreach (var areaRow in detailTable.QuerySelectorAll("tr"))
			{
				var areaCells = Cells(areaRow);
				if (areaCells.Length >= 3 && Text(areaCells[0]).StartsWith('※'))
					reference = Text(areaCells[0]);
				if (reference == null)
					continue;
				if (!legacyDetails.TryGetValue(reference, out var rows))
					legacyDetails[reference] = rows = [];
				rows.Add(areaRow);
			}
		}
		var previousTime = detection;
		var warning = false;
		foreach (var row in table.QuerySelectorAll("tr").Where(r => r.Closest("table") == table))
		{
			var cells = Cells(row);
			if (cells.Length != 8 || !int.TryParse(Text(cells[0]), out var serial) || serial <= 0 ||
				!TryClock(Text(cells[1]), out var clock))
				continue;
			var time = previousTime.Date + clock;
			if (time < previousTime.AddHours(-12))
				time = time.AddDays(1);
			if (time < previousTime)
				continue;
			previousTime = time;
			var map = new Dictionary<int, JmaIntensity>();
			var maximum = ParseIntensity(Text(cells[7]));
			var detail = row.NextElementSibling;
			IEnumerable<IElement> detailRows = detail?.QuerySelector("table") is { } nested
				? nested.QuerySelectorAll("tr")
				: legacyDetails.GetValueOrDefault(Text(cells[7])) ?? [];
			foreach (var areaRow in detailRows)
			{
				var areaCells = Cells(areaRow);
				if (areaCells.Length < 2)
					continue;
				var intensity = ParseIntensity(Text(areaCells[^2]));
				if (intensity == JmaIntensity.Unknown)
					continue;
				maximum = (JmaIntensity)Math.Max((int)maximum, (int)intensity);
				foreach (var name in Text(areaCells[^1]).Split(['、', ',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
					if (SubdivisionCodes.TryGetValue(Normalize(name), out var code))
						map[code] = map.TryGetValue(code, out var existing) ? (JmaIntensity)Math.Max((int)existing, (int)intensity) : intensity;
			}
			warning |= row.ClassList.Contains("eew_public_warning_row");
			var latitude = Number(Text(cells[3]));
			var longitude = Number(Text(cells[4]));
			var depth = Number(Text(cells[5]).Replace("km", ""));
			// 公開表には各報の発震時刻がないため、波面計算には検証済みの地震カタログ時刻を使う。
			var originTime = origins.Where(o => o <= time).OrderBy(o => Math.Abs((o - earthquake.OccurrenceTime).TotalSeconds)).FirstOrDefault();
			reports.Add(new Models.Eew
			{
				Id = eventId, Source = EewSource.JmaArchive, DisplaySource = "JMA / 気象庁 公開アーカイブ",
				ReceiveTime = time, SerialNo = serial, IsFinal = false, IsWarning = warning,
				MaxIntensity = maximum, IsIntensityOver = Text(cells[7]).Contains("以上"),
				Hypocenter = new EewHypocenter
				{
					OccurrenceTime = originTime == default ? detection : originTime,
					Place = earthquake.Place,
					Location = latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 ? new Location(latitude.Value, longitude.Value) : null,
					Depth = depth is >= 0 ? (int)depth.Value : -1,
					Magnitude = Number(Text(cells[6])), IsTemporary = false,
				},
				IntensityForecastMap = map.Count > 0 ? map : null,
			});
		}
		return reports.OrderBy(r => r.ReceiveTime).ToArray();
	}

	private static IElement[] Cells(IElement row) => row.Children.Where(c => c.LocalName is "td" or "th").ToArray();
	private static string Text(IElement element) => Regex.Replace(element.TextContent.Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim();
	private static string Normalize(string text) => text.Normalize(NormalizationForm.FormKC).Trim(' ', '(', ')');
	private static float? Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;

	private static bool TryClock(string text, out TimeSpan time)
	{
		var match = Regex.Match(text, @"(\d+)時(\d+)分(\d+(?:\.\d+)?)秒");
		time = default;
		if (!match.Success || !int.TryParse(match.Groups[1].Value, out var hour) || hour > 23 ||
			!int.TryParse(match.Groups[2].Value, out var minute) || minute > 59 || Number(match.Groups[3].Value) is not { } second || second >= 60)
			return false;
		time = TimeSpan.FromHours(hour) + TimeSpan.FromMinutes(minute) + TimeSpan.FromMilliseconds(Math.Round(second * 1000));
		return true;
	}

	private static bool TryOrigin(string text, DateTime detection, out DateTime time, out bool hasSeconds)
	{
		time = default;
		hasSeconds = text.Contains('秒');
		var match = Regex.Match(text, @"(\d+)月(\d+)日");
		if (!hasSeconds)
			text += "00秒";
		if (!match.Success || !TryClock(text, out var clock) ||
			!int.TryParse(match.Groups[1].Value, out var month) || month is < 1 or > 12 ||
			!int.TryParse(match.Groups[2].Value, out var day) || day < 1 || day > DateTime.DaysInMonth(detection.Year, month))
			return false;
		time = new DateTime(detection.Year, month, day) + clock;
		if (time > detection.AddDays(1))
			time = time.AddYears(-1);
		else if (time < detection.AddDays(-364))
			time = time.AddYears(1);
		return true;
	}

	internal static JmaIntensity ParseIntensity(string text)
	{
		text = text.Normalize(NormalizationForm.FormKC);
		if (!text.Contains("震度"))
			return JmaIntensity.Unknown;
		var matches = Regex.Matches(text, @"[0-7](?:弱|強)?");
		return matches.Select(m => m.Value switch
		{
			"0" => JmaIntensity.Int0, "1" => JmaIntensity.Int1, "2" => JmaIntensity.Int2,
			"3" => JmaIntensity.Int3, "4" => JmaIntensity.Int4, "5弱" => JmaIntensity.Int5Lower,
			"5強" => JmaIntensity.Int5Upper, "6弱" => JmaIntensity.Int6Lower,
			"6強" => JmaIntensity.Int6Upper, "7" => JmaIntensity.Int7, _ => JmaIntensity.Unknown,
		}).DefaultIfEmpty(JmaIntensity.Unknown).Max();
	}

	internal static Models.Eew[] GetSnapshot(IEnumerable<Models.Eew> reports, DateTime time)
		=> reports.Where(r => r.ReceiveTime <= time).GroupBy(r => (r.Id, r.IsWarningTelegram))
			.Select(g => g
				.OrderBy(r => r.ReceiveTime)
				.ThenBy(r => r.SerialNo)
				.ThenBy(r => r.IsCancelled)
				.ThenBy(r => r.IsTrueCancelled)
				.Last())
			.Where(r => time - r.ReceiveTime < TimeSpan.FromMinutes(3)).ToArray();
}
