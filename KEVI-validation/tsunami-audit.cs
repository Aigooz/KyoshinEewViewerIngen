using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

var dependencyDirectory = Path.Combine(Directory.GetCurrentDirectory(), "KEVI-validation", "bin", "HistoricalReplayCache", "Release", "net10.0");
AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
{
    var path = Path.Combine(dependencyDirectory, new AssemblyName(request.Name).Name + ".dll");
    return File.Exists(path) ? Assembly.LoadFrom(path) : null;
};
var assembly = Assembly.LoadFrom(Path.Combine(dependencyDirectory, "KyoshinEewViewer.dll"));
var service = assembly.GetType("KyoshinEewViewer.Series.KyoshinMonitor.Services.JmaTsunamiArchiveService", true)!;
var parseIndex = service.GetMethod("ParseIndex", BindingFlags.Static | BindingFlags.NonPublic)!;
var parseArchive = service.GetMethod("ParseArchive", BindingFlags.Static | BindingFlags.NonPublic)!;
var source = new Uri("https://www.data.jma.go.jp/eqev/data/tsunamihyoka/index.html");
using var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
var index = await client.GetStringAsync(source);
var candidates = (Array)parseIndex.Invoke(null, [index, source])!;
using var limiter = new SemaphoreSlim(4);
var results = await Task.WhenAll(candidates.Cast<object>().Select(async candidate =>
{
    await limiter.WaitAsync();
    var url = (Uri)Property(candidate, "Source")!;
    var title = (string)Property(candidate, "Title")!;
    try
    {
        var html = await client.GetStringAsync(url);
        var archive = parseArchive.Invoke(null, [html, url]);
        if (archive == null)
            return new AuditResult(url.AbsoluteUri, title, null, null, null, 0, 0, 0, 0, "RejectedByParser");
        var updates = ((Array)Property(archive, "Updates")!).Cast<object>().ToArray();
        int CountAreas(string name) => updates.Sum(update => (Property(update, name) as Array)?.Length ?? 0);
        var text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")).Normalize(System.Text.NormalizationForm.FormKC);
        var modernWarning = Regex.IsMatch(text, @"(?<!大)津波警報\s*[：:]");
        var modernMajor = Regex.IsMatch(text, @"大津波警報\s*[：:]");
        var major = CountAreas("MajorWarningAreas");
        var warning = CountAreas("WarningAreas");
        var advisory = CountAreas("AdvisoryAreas");
        var status = modernWarning && warning == 0 || modernMajor && major == 0
            ? "MissingModernWarningAreas" : major + warning + advisory == 0 ? "NoWarningAreas" : "AreasParsed";
        return new AuditResult(url.AbsoluteUri, title,
            ((DateTime)Property(archive, "OriginTime")!).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            (string?)Property(archive, "Place"), Convert.ToString(Property(archive, "Magnitude"), CultureInfo.InvariantCulture),
            updates.Length, major, warning, advisory, status);
    }
    catch (Exception exception)
    {
        return new AuditResult(url.AbsoluteUri, title, null, null, null, 0, 0, 0, 0,
            "Error: " + (exception.InnerException ?? exception).Message);
    }
    finally { limiter.Release(); }
}));
Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
foreach (var group in results.GroupBy(result => result.Status))
    Console.WriteLine($"{group.Key}: {group.Count()}");

static object? Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);

record AuditResult(string Source, string Title, string? Origin, string? Place, string? Magnitude,
    int Updates, int MajorAreas, int WarningAreas, int AdvisoryAreas, string Status);
