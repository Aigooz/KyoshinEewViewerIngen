using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Win32;
using FluentAvalonia.Styling;
using KyoshinEewViewer;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Localization;
using KyoshinEewViewer.Series.Earthquake;
using KyoshinEewViewer.UiTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
        => AppBuilder.Configure<DateCheckApp>().UsePlatformDetect().UseKeviFonts().UseSkia().UseHarfBuzz()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .AfterSetup(builder => Dispatcher.UIThread.Post(() => _ = CheckAsync()))
            .StartWithClassicDesktopLifetime(args);

    private static async Task CheckAsync()
    {
        var lifetime = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        try
        {
            foreach (var (language, width) in new[] { ("zh-Hans", 640), ("zh-Hans", 1280), ("ja", 800) })
            {
                LocalizationCulture.SetLanguage(language);
                var services = new ServiceCollection();
                var config = new KyoshinEewViewerConfiguration();
                config.Update.Enable = false;
                services.AddSingleton(config);
                services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(_ => { }));
                services.AddKyoshinEewViewer();
                using var provider = services.BuildServiceProvider();
                ServiceLocator.SetProvider(provider);
                var series = provider.GetRequiredService<EarthquakeSeries>();
                series.IsHistoricalDatabase = true;
                series.IsHistoryShown = true;
                series.IsLoading = false;
                series.HistoricalStartDate = new DateTimeOffset(2026, 7, 25, 0, 0, 0, TimeSpan.FromHours(9));
                series.HistoricalEndDate = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(9));
                var view = new EarthquakeView { DataContext = series };
                using var bindings = new BindingErrorRecorder();
                var range = view.FindControl<Grid>("HistoricalDateRangeGrid")!;
                var start = view.FindControl<CalendarDatePicker>("HistoricalStartDatePicker")!;
                var end = view.FindControl<CalendarDatePicker>("HistoricalEndDatePicker")!;
                Avalonia.Controls.Calendar? calendar = null;
                start.TemplateApplied += (_, e) => calendar = e.NameScope.Find<Avalonia.Controls.Calendar>("PART_Calendar");
                var window = new Window { Width = width, Height = 700, Content = view, ShowInTaskbar = false };
                window.Show();
                await Task.Delay(400);
                Require(Math.Abs(range.Bounds.Width - 250) <= 1 && range.Bounds.Height == 72, $"Compact range: {range.Bounds}");
                Require(start.Bounds.X == end.Bounds.X && start.Bounds.Width == end.Bounds.Width, "Aligned date fields");
                foreach (var picker in new[] { start, end })
                {
                    Require(picker.Bounds.Height == 32 && picker.Bounds.Width is >= 150 and <= 210, $"Date size: {picker.Bounds}");
                    Inside(picker, range);
                    Inside(picker.GetVisualDescendants().OfType<TextBox>().Single(), picker);
                    Inside(picker.GetVisualDescendants().OfType<Button>().Single(), picker);
                    Require(picker.Text == picker.SelectedDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "ISO date text");
                }
                Capture($"date-layout-{language}-{width}.png", window);

                start.GetVisualDescendants().OfType<TextBox>().Single().Focus();
                start.Text = "2024-02-29";
                end.GetVisualDescendants().OfType<TextBox>().Single().Focus();
                await Task.Delay(100);
                Require(series.HistoricalStartDate!.Value.Date == new DateTime(2024, 2, 29), "Typed leap-day updates source");
                start.GetVisualDescendants().OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(200);
                Require(start.IsDropDownOpen, "Calendar button opens popup");
                Require(calendar != null, "Calendar template part exists");
                calendar!.SelectedDate = new DateTime(2024, 3, 10);
                start.IsDropDownOpen = false;
                await Task.Delay(100);
                Require(series.HistoricalStartDate!.Value.Date == new DateTime(2024, 3, 10), "Calendar selection updates source");
                foreach (var (command, months) in new[]
                {
                    (series.SetHistoricalRangeThreeMonthsCommand, 3),
                    (series.SetHistoricalRangeOneYearCommand, 12),
                    (series.SetHistoricalRangeFiveYearsCommand, 60),
                })
                {
                    command.Execute(null);
                    await Task.Delay(50);
                    Require(start.SelectedDate == series.HistoricalEndDate!.Value.Date.AddMonths(-months), $"Preset {months} months");
                }
                series.HistoricalStartDate = new DateTimeOffset(2021, 10, 25, 0, 0, 0, TimeSpan.FromHours(9));
                series.HistoricalEndDate = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(9));
                await Task.Delay(100);
                Require(start.Text == "2021-10-25" && end.Text == "2026-10-25", "Preset-like source updates refresh fields without timezone shifts");
                end.SelectedDate = null;
                Require(series.HistoricalEndDate is null, "Cleared date updates source");
                Require(bindings.Errors.Length == 0, $"Binding errors: {string.Join(Environment.NewLine, bindings.Errors)}");
                window.Hide();
                window.Close();
                Console.WriteLine($"PASS {language} {width}: layout, typing, calendar, source updates, null date");
            }
            lifetime.Shutdown(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            lifetime.Shutdown(1);
        }
    }

    private static void Capture(string filename, Window window)
    {
        var handle = window.TryGetPlatformHandle()!.Handle;
        GetWindowRect(handle, out var rect);
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var dc = GetDC(handle);
        var memory = CreateCompatibleDC(dc);
        var nativeBitmap = CreateCompatibleBitmap(dc, width, height);
        var previous = SelectObject(memory, nativeBitmap);
        try
        {
            Require(PrintWindow(handle, memory, 2), "Native window capture");
            SelectObject(memory, previous);
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            Require(GetDIBits(dc, nativeBitmap, 0, (uint)height, bitmap.GetPixels(), ref header, 0) != 0, "Read native capture");
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var output = File.Create(Path.Combine(AppContext.BaseDirectory, filename));
            data.SaveTo(output);
            var range = window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "HistoricalDateRangeGrid");
            var position = range.PointToScreen(default);
            var scale = window.RenderScaling;
            using var cropped = new SKBitmap((int)Math.Ceiling(range.Bounds.Width * scale), (int)Math.Ceiling(range.Bounds.Height * scale));
            using var canvas = new SKCanvas(cropped);
            canvas.DrawBitmap(bitmap, -(position.X - rect.Left), -(position.Y - rect.Top));
            using var rangeImage = SKImage.FromBitmap(cropped);
            using var rangeData = rangeImage.Encode(SKEncodedImageFormat.Png, 90);
            using var rangeOutput = File.Create(Path.Combine(AppContext.BaseDirectory, filename.Replace("date-layout", "date-range")));
            rangeData.SaveTo(rangeOutput);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(nativeBitmap);
            DeleteDC(memory);
            ReleaseDC(handle, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr handle, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr handle);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr handle, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapHeader info, uint usage);

    private static void Inside(Control child, Control parent)
    {
        var point = child.TranslatePoint(default, parent)!.Value;
        Require(point.X >= -0.01 && point.Y >= -0.01 &&
            point.X + child.Bounds.Width <= parent.Bounds.Width + 0.01 &&
            point.Y + child.Bounds.Height <= parent.Bounds.Height + 0.01,
            $"{child.Name} is outside {parent.Name}: {point}, {child.Bounds}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

internal sealed class DateCheckApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new StyleInclude(new Uri("avares://KyoshinEewViewer.Core/")) { Source = new Uri("avares://KyoshinEewViewer.Core/Common.axaml") });
        Styles.Add(new KyoshinEewViewerWindowTheme());
        Styles.Add(new KyoshinEewViewerIntensityTheme());
        Styles.Add(new FluentAvaloniaTheme { UseSystemFontOnWindows = false });
        Resources.MergedDictionaries.Add(WindowTheme.DefaultThemes.Single(theme => theme.Name == "Quarog").CreateResourceDictionary());
        RequestedThemeVariant = ThemeVariant.Dark;
        KyoshinEewViewerApp.Application = this;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnFrameworkInitializationCompleted();
    }
}
