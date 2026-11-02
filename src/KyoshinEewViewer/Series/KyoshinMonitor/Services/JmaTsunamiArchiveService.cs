using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal sealed record JmaTsunamiEventCandidate(Uri Source, string Title);
internal sealed record JmaTsunamiArchive(Uri Source, DateTime OriginTime, string Place, float? Magnitude,
	HistoricalTsunamiUpdate[] Updates, HistoricalTsunamiObservation[] Observations, HistoricalTsunamiArchiveImage[] ObservationImages,
	int ParserVersion = 0);

internal sealed class JmaTsunamiArchiveService(HttpClient client, Uri? indexUri = null, HistoricalReplayDataStore? dataStore = null)
{
	private readonly HistoricalReplayDataStore _dataStore = dataStore ?? (indexUri == null ? HistoricalReplayDataStore.Default : HistoricalReplayDataStore.Disabled);
	private static readonly Uri DefaultIndexUri = new("https://www.data.jma.go.jp/eqev/data/tsunamihyoka/index.html");
	private readonly Uri _indexUri = indexUri ?? DefaultIndexUri;
	internal const int CurrentParserVersion = 2;
	private const string MajorLabel = @"(?:津波警報\s*\(大津波\)|大津波警報)";
	private const string WarningLabel = @"(?<!大)(?:津波警報\s*\(津波\)|津波警報(?!\s*\())";
	private const string LevelLabels = @"大津波警報|津波警報|津波注意報|津波予報|→";

	public async Task<JmaTsunamiArchive?> FindAsync(HistoricalReplayHypocenter earthquake, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (await _dataStore.ReadEventAsync<JmaTsunamiArchive>(earthquake, "tsunami-v1.json.gz", cancellationToken) is { Updates.Length: > 0 } local && Matches(local, earthquake))
		{
			if (local.ParserVersion >= CurrentParserVersion)
				return local;
			// The verified 3.11 offline bundle has complete publication lists; migrate it without HTTP.
			if (HistoricalReplayDataStore.EventDirectory(earthquake.OccurrenceTime) == "20110311-tohoku" &&
				local.Updates.Length == 12 && local.Observations.Length == 66)
			{
				local = local with { ParserVersion = CurrentParserVersion, Updates = local.Updates.Select(update =>
					update with { IsFullSnapshot = IsSnapshotSummary(update.Summary) }).ToArray() };
				await _dataStore.WriteEventAsync(earthquake, "tsunami-v1.json.gz", local, cancellationToken);
				return local;
			}
		}
		if (BundledHistoricalTsunamiArchives.Find(earthquake) is { } bundled)
		{
			await _dataStore.WriteEventAsync(earthquake, "tsunami-v1.json.gz", bundled, cancellationToken);
			return bundled;
		}
		var index = await FetchTextAsync(_indexUri, cancellationToken);
		if (index == null)
			return null;

		var datePrefix = earthquake.OccurrenceTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
		var candidates = ParseIndex(index, _indexUri)
			.Where(candidate => candidate.Source.AbsolutePath.Contains(datePrefix, StringComparison.OrdinalIgnoreCase))
			.Take(8)
			.ToArray();
		foreach (var candidate in candidates)
		{
			var html = await FetchTextAsync(candidate.Source, cancellationToken);
			if (html == null)
				continue;
			var archive = ParseArchive(html, candidate.Source);
			if (archive != null && Matches(archive, earthquake))
			{
				await _dataStore.WriteEventAsync(earthquake, "tsunami-v1.json.gz", archive, cancellationToken);
				return archive;
			}
		}
		return null;
	}

	internal async Task<byte[]?> FetchMapAsync(Uri uri, CancellationToken cancellationToken, HistoricalReplayHypocenter? earthquake = null)
	{
		if (uri.Host != _indexUri.Host || uri.Scheme != Uri.UriSchemeHttps)
			return null;
		if (earthquake != null && await _dataStore.ReadImageAsync(earthquake, uri, cancellationToken) is { } local)
			return local;
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		if (response.StatusCode == HttpStatusCode.NotFound)
			return null;
		response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength is > 8 * 1024 * 1024)
			return null;
		var data = await response.Content.ReadAsByteArrayAsync(timeout.Token);
		if (earthquake != null && data.Length <= 8 * 1024 * 1024)
			await _dataStore.WriteImageAsync(earthquake, uri, data, cancellationToken);
		return data.Length <= 8 * 1024 * 1024 ? data : null;
	}

	internal static JmaTsunamiEventCandidate[] ParseIndex(string html, Uri source)
	{
		var document = new HtmlParser().ParseDocument(html);
		return document.QuerySelectorAll("a[href]")
			.Select(link => Uri.TryCreate(source, link.GetAttribute("href"), out var uri) ?
				new JmaTsunamiEventCandidate(uri, Normalize(link.TextContent)) : null)
			.OfType<JmaTsunamiEventCandidate>()
			.Where(candidate => candidate.Source.Host == source.Host &&
				candidate.Source.AbsolutePath != source.AbsolutePath &&
				candidate.Source.AbsolutePath.StartsWith(new Uri(source, ".").AbsolutePath, StringComparison.Ordinal) &&
				candidate.Source.AbsolutePath.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
			.DistinctBy(candidate => candidate.Source)
			.ToArray();
	}

	internal static JmaTsunamiArchive? ParseArchive(string html, Uri source)
	{
		var document = new HtmlParser().ParseDocument(html);
		var eventTable = FindSectionTable(document, "jishin");
		var eventCells = eventTable?.QuerySelectorAll("tr").Select(row => row.QuerySelectorAll("td"))
			.FirstOrDefault(cells => cells.Length >= 6 && TryParseOrigin(cells[0].TextContent, out _));
		if (eventCells == null || !TryParseOrigin(eventCells[0].TextContent, out var origin))
			return null;

		var place = Normalize(eventCells[1].TextContent);
		var magnitudeText = Regex.Match(Normalize(eventCells[5].TextContent), @"\d+(?:\.\d+)?").Value;
		float? magnitude = float.TryParse(magnitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMagnitude)
			? parsedMagnitude : null;

		var warningTable = FindSectionTable(document, "warn");
		if (warningTable == null)
			return null;
		var updates = ParseUpdates(warningTable, origin.Year, source).ToArray();
		var observations = ParseObservations(FindSectionTable(document, "kansoku"));
		var observationImages = document.QuerySelectorAll("img[src]")
			.Select(image => (Image: image, Title: Normalize(image.GetAttribute("alt"))))
			.Where(item => item.Title.Contains("津波", StringComparison.Ordinal) || item.Title.Contains("潮位", StringComparison.Ordinal) || item.Title.Contains("検潮所", StringComparison.Ordinal))
			.Select(item => Uri.TryCreate(source, item.Image.GetAttribute("src"), out var uri) && uri.Host == source.Host && uri.Scheme == Uri.UriSchemeHttps
				? new HistoricalTsunamiArchiveImage(item.Title, uri) : null)
			.OfType<HistoricalTsunamiArchiveImage>()
			.DistinctBy(image => image.Source)
			.Take(4)
			.ToArray();
		return updates.Length == 0 ? null : new(source, origin, place, magnitude, updates, observations, observationImages, CurrentParserVersion);
	}

	private static IElement? FindSectionTable(IDocument document, string section)
	{
		var found = false;
		foreach (var element in document.QuerySelectorAll("[id], a[name], table.data"))
		{
			if (element.Id == section || element.GetAttribute("name") == section)
				found = true;
			else if (found && element.Matches("table.data"))
				return element;
		}
		return null;
	}

	internal static HistoricalTsunamiObservation[] ParseObservations(AngleSharp.Dom.IElement? table)
	{
		if (table == null)
			return [];
		return table.QuerySelectorAll("tr")
			.Select(row => row.QuerySelectorAll("td"))
			.Where(cells => cells.Length >= 3)
			.Select(cells => new HistoricalTsunamiObservation(
				Normalize(cells[0].TextContent), Normalize(cells[1].TextContent), Normalize(cells[2].TextContent)))
			.Where(item => item.Area.Length > 0 && item.ObservedHeight.Length > 0)
			.ToArray();
	}

	internal static HistoricalTsunamiUpdate[] ParseUpdates(AngleSharp.Dom.IElement table, int year, Uri source)
	{
		var updates = new System.Collections.Generic.List<HistoricalTsunamiUpdate>();
		var currentDate = new DateTime(year, 1, 1);
		foreach (var row in table.QuerySelectorAll("tr"))
		{
			var cells = row.QuerySelectorAll("td");
			if (cells.Length < 3)
				continue;

			var timeIndex = Regex.IsMatch(Normalize(cells[0].TextContent), @"\d{1,2}時") ? 0 : 1;
			if (cells.Length < timeIndex + 3)
				continue;
			var dateText = timeIndex == 0 ? "" : Normalize(cells[0].TextContent);
			var timeText = Normalize(cells[timeIndex].TextContent);
			var dateMatch = Regex.Match(dateText, @"(?:(\d{1,2})月)?\s*(\d{1,2})日");
			var timeMatch = Regex.Match(timeText, @"(\d{1,2})時\s*(\d{1,2})分");
			if (!timeMatch.Success)
				continue;

			if (dateMatch.Success)
			{
				var month = dateMatch.Groups[1].Success ? int.Parse(dateMatch.Groups[1].Value, CultureInfo.InvariantCulture) : currentDate.Month;
				var day = int.Parse(dateMatch.Groups[2].Value, CultureInfo.InvariantCulture);
				var eventYear = currentDate.Year + (month < currentDate.Month ? 1 : 0);
				currentDate = new DateTime(eventYear, month, day);
			}
			var publishedAt = currentDate.AddHours(int.Parse(timeMatch.Groups[1].Value, CultureInfo.InvariantCulture))
				.AddMinutes(int.Parse(timeMatch.Groups[2].Value, CultureInfo.InvariantCulture));
			var detail = cells[^1];
			var text = Normalize(TextWithBreaks(detail));
			var summary = Normalize(cells[timeIndex + 1].TextContent);
			var mapLink = detail.QuerySelector("a[href$='.png'], a[href$='.PNG']");
			Uri? mapUri = mapLink != null && Uri.TryCreate(source, mapLink.GetAttribute("href"), out var parsedMap) &&
				parsedMap.Host == source.Host && parsedMap.Scheme == Uri.UriSchemeHttps
				? parsedMap : null;
			var allAreasCleared = summary.Contains("解除", StringComparison.Ordinal) &&
				(text.Contains("全ての予報区", StringComparison.Ordinal) || summary.StartsWith("全ての", StringComparison.Ordinal));
			var major = ExtractAreas(text, MajorLabel + @"\s*[：:]", LevelLabels);
			var warning = ExtractAreas(text, WarningLabel + @"\s*[：:]", LevelLabels);
			var advisory = ExtractAreas(text, @"津波注意報\s*[：:]", LevelLabels);
			var forecast = ExtractAreas(text, @"津波予報\s*[：:]", LevelLabels);
			// Some advisory-only archives omit the level label, or describe only newly added areas.
			if (major == null && warning == null && advisory == null && forecast == null && !summary.Contains("解除", StringComparison.Ordinal))
			{
				var areaText = text.Split('→')[0];
				var colon = areaText.LastIndexOf(':');
				if (colon >= 0) areaText = areaText[(colon + 1)..];
				var areas = SplitAreas(areaText);
				if (areas.Length > 0 && areas.All(area => CsvDictionary.AreaTsunami.Values.Contains(area)))
				{
					if (summary.Contains("注意報", StringComparison.Ordinal)) advisory = areas;
					else if (summary.Contains("津波予報", StringComparison.Ordinal)) forecast = areas;
				}
			}
			if (!allAreasCleared && major == null && warning == null && advisory == null && forecast == null &&
				!summary.Contains("解除", StringComparison.Ordinal))
				continue;
			updates.Add(new HistoricalTsunamiUpdate(
				publishedAt,
				summary, major, warning, advisory, forecast,
				mapUri,
				allAreasCleared,
				ExtractClearedAreas(text, MajorLabel + @"\s*(?:を\s*)?解除", LevelLabels),
				ExtractClearedAreas(text, WarningLabel + @"\s*(?:を\s*)?解除", LevelLabels),
				ExtractClearedAreas(text, @"津波注意報\s*(?:を\s*)?解除", LevelLabels),
				ExtractClearedAreas(text, @"津波予報\s*(?:を\s*)?解除", LevelLabels),
				(major != null || warning != null || advisory != null || forecast != null) && IsSnapshotSummary(summary)));
		}
		return updates.ToArray();
	}

	private static bool IsSnapshotSummary(string summary)
		=> (summary.Contains("発表", StringComparison.Ordinal) || summary.Contains("切り替え", StringComparison.Ordinal)) &&
			!summary.Contains("追加", StringComparison.Ordinal);

	private static string TextWithBreaks(INode node)
		=> node is IElement { LocalName: "br" } ? " " : node is IText text ? text.Data :
			string.Concat(node.ChildNodes.Select(TextWithBreaks));

	internal static bool Matches(JmaTsunamiArchive archive, HistoricalReplayHypocenter earthquake)
	{
		if (archive.OriginTime.Ticks / TimeSpan.TicksPerMinute != earthquake.OccurrenceTime.Ticks / TimeSpan.TicksPerMinute)
			return false;
		if (archive.Magnitude is { } archiveMagnitude && earthquake.Magnitude is { } eventMagnitude && Math.Abs(archiveMagnitude - eventMagnitude) > 0.5f)
			return false;
		if (string.IsNullOrWhiteSpace(archive.Place) || string.IsNullOrWhiteSpace(earthquake.Place))
			return true;
		var archivePlace = Normalize(archive.Place);
		var earthquakePlace = Normalize(earthquake.Place);
		return archivePlace == earthquakePlace || archivePlace.Contains(earthquakePlace, StringComparison.Ordinal) ||
			earthquakePlace.Contains(archivePlace, StringComparison.Ordinal);
	}

	private async Task<string?> FetchTextAsync(Uri uri, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		if (response.StatusCode == HttpStatusCode.NotFound)
			return null;
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadAsStringAsync(timeout.Token);
	}

	private static bool TryParseOrigin(string text, out DateTime time)
	{
		var match = Regex.Match(Normalize(text), @"(\d{4})年\s*(\d{1,2})月\s*(\d{1,2})日\s*(\d{1,2})時\s*(\d{1,2})分(?:\s*(\d{1,2}(?:\.\d+)?)秒)?");
		time = default;
		if (!match.Success || !DateTime.TryParseExact(string.Join("-", match.Groups.Cast<Group>().Skip(1).Take(5)
			.Select(group => int.Parse(group.Value, CultureInfo.InvariantCulture).ToString("D2", CultureInfo.InvariantCulture))),
			"yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
			return false;
		if (match.Groups[6].Success)
			time = time.AddSeconds(double.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture));
		return true;
	}

	private static string[]? ExtractAreas(string text, string label, string stopLabels)
	{
		var match = Regex.Match(text, $@"{label}\s*(.*?)(?={stopLabels}|$)");
		if (!match.Success)
			return null;
		return SplitAreas(match.Groups[1].Value);
	}

	private static string[]? ExtractClearedAreas(string text, string label, string stopLabels)
	{
		var match = Regex.Match(text, $@"{label}\s*(?:[：:]\s*)?(.*?)(?={stopLabels}|$)");
		if (!match.Success)
			return null;
		var value = match.Groups[1].Value.Trim();
		if (value.Length == 0 || value == "全ての予報区")
			return [];
		return SplitAreas(value);
	}

	private static string[] SplitAreas(string value)
		=> value.Split(['、', ',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
			.Select(area => area.Trim(' ', '　', '・', '。', ';', '；'))
			.Select(area => area.Replace("奄美諸島・トカラ列島", "奄美群島・トカラ列島", StringComparison.Ordinal))
			.Where(area => area.Length > 0 && area != "全ての予報区")
			.Distinct(StringComparer.Ordinal)
			.ToArray();

	private static string Normalize(string? value)
		=> Regex.Replace((value ?? "").Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim();
}
