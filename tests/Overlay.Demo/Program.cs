using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Translator.Overlay;

namespace Overlay.Demo;

/// <summary>
/// Usage: Overlay.Demo [--auto &lt;outDir&gt;]
///   --auto: scripted run — normal overlay, PNG render, gaming mode, PNG render, hotkey checks, report.txt, exit.
///   default: interactive; Ctrl+Shift+F12 toggles gaming mode, Ctrl+Shift+F11 toggles original, Ctrl+Shift+F10 exits.
/// </summary>
internal static class Program
{
    private static readonly StringBuilder Report = new();

    [STAThread]
    private static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string? outDir = args.Length >= 2 && args[0] == "--auto" ? args[1] : null;
        app.Startup += (_, _) => Start(app, outDir);
        app.Run();
    }

    private static void Start(Application app, string? outDir)
    {
        var settings = new FakeSettingsService();
        var pipeline = new FakePipeline(outDir is null ? 900 : 260);
        var overlay = new OverlayService(settings, pipeline);
        var hotkeys = new HotkeyService();
        overlay.StateChanged += (_, _) => Log($"StateChanged: visible={overlay.IsVisible} gaming={overlay.IsGamingMode} uiThread={app.Dispatcher.CheckAccess()}");

        CheckHotkeys(hotkeys, overlay, app);
        overlay.Show();

        if (outDir is null) return;
        Directory.CreateDirectory(outDir);

        var steps = new Queue<(TimeSpan Delay, Action Action)>();
        steps.Enqueue((TimeSpan.FromSeconds(4.0), () => pipeline.Pause()));
        steps.Enqueue((TimeSpan.FromSeconds(1.0), () =>
        {
            CheckStyles("normal", FindWindow(app, "OverlayWindow"));
            Render(FindWindow(app, "OverlayWindow"), Path.Combine(outDir, "overlay-normal.png"), gaming: false);
            Log("Rendered overlay-normal.png");
            pipeline.Resume(260);
        }));
        steps.Enqueue((TimeSpan.FromSeconds(6), () =>
        {
            overlay.ToggleOriginal();
            Log($"ToggleOriginal -> Overlay.ShowOriginal={settings.Current.Overlay.ShowOriginal}, saves={settings.SaveCount}");
            overlay.ToggleOriginal();
            overlay.SetGamingMode(true);
        }));
        steps.Enqueue((TimeSpan.FromSeconds(1.0), () =>
        {
            var w = FindWindow(app, "SubtitleWindow");
            CheckStyles("gaming", w);
            Render(w, Path.Combine(outDir, "overlay-gaming.png"), gaming: true);
            Log("Rendered overlay-gaming.png");
        }));
        steps.Enqueue((TimeSpan.FromSeconds(6), () =>
        {
            settings.Current.Gaming.ShowOriginal = true;
            settings.Current.Gaming.Opacity = 0;
            overlay.ApplySettings();
            pipeline.Pause();
        }));
        steps.Enqueue((TimeSpan.FromSeconds(0.8), () =>
        {
            Render(FindWindow(app, "SubtitleWindow"), Path.Combine(outDir, "overlay-gaming-outline.png"), gaming: true);
            Log("Rendered overlay-gaming-outline.png");
            settings.Current.Gaming.FadeAfterSeconds = 1;
            overlay.ApplySettings();
        }));
        steps.Enqueue((TimeSpan.FromSeconds(3), () =>
        {
            var w = FindWindow(app, "SubtitleWindow");
            int lines = w?.Content is System.Windows.Controls.Panel p ? p.Children.Count : -1;
            Log($"Lines after fade (expect 0): {lines}");
            overlay.SetGamingMode(false);
        }));
        steps.Enqueue((TimeSpan.FromSeconds(4), () =>
        {
            overlay.Dispose();
            hotkeys.Dispose();
            pipeline.DisposeAsync();
            File.WriteAllText(Path.Combine(outDir, "report.txt"), Report.ToString());
            app.Shutdown();
        }));
        RunSteps(app.Dispatcher, steps);
    }

    private static void RunSteps(Dispatcher dispatcher, Queue<(TimeSpan Delay, Action Action)> steps)
    {
        if (steps.Count == 0) return;
        var (delay, action) = steps.Dequeue();
        var timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { action(); }
            catch (Exception ex) { Log("STEP FAILED: " + ex); }
            RunSteps(dispatcher, steps);
        };
        timer.Start();
    }

    private static void CheckHotkeys(HotkeyService hotkeys, OverlayService overlay, Application app)
    {
        bool ok = hotkeys.Register("gaming", "Ctrl+Shift+F12", overlay.ToggleGamingMode, out var error);
        Log($"Register Ctrl+Shift+F12: {ok} {error}");
        ok = hotkeys.Register("gaming", "Ctrl+Shift+F12", overlay.ToggleGamingMode, out error);
        Log($"Re-register same name/gesture: {ok} {error}");
        ok = hotkeys.Register("dup", "Ctrl+Shift+F12", () => { }, out error);
        Log($"Same combo under other name (expect False): {ok} {error}");
        ok = hotkeys.Register("original", "Ctrl+Shift+F11", overlay.ToggleOriginal, out error);
        Log($"Register Ctrl+Shift+F11: {ok} {error}");
        ok = hotkeys.Register("exit", "Ctrl+Shift+F10", () => { overlay.Dispose(); hotkeys.Dispose(); app.Shutdown(); }, out error);
        Log($"Register Ctrl+Shift+F10: {ok} {error}");
        ok = hotkeys.Register("bad", "Ctrl+Shift+", () => { }, out error);
        Log($"Invalid gesture (expect False): {ok} {error}");
        ok = hotkeys.Register("bare", "T", () => { }, out error);
        Log($"No modifier (expect False): {ok} {error}");

        foreach (var g in new[] { "Ctrl+Shift+T", "ctrl + alt + f5", "Win+Shift+S", "Ctrl+Shift+F12", "Alt+1", "Ctrl+Num5", "Ctrl+Shift+Plus", "Ctrl++", "Ctrl+`", "Shift+Alt+PageDown", "Ctrl+Shift+F24", "Ctrl+Space" })
        {
            bool parsed = HotkeyService.TryParse(g, out var m, out var k);
            string formatted = parsed ? HotkeyService.Format(m, k) : "-";
            bool round = parsed && HotkeyService.TryParse(formatted, out var m2, out var k2) && m2 == m && k2 == k;
            Log($"Parse '{g}' -> {parsed} [{m}|{k}] format='{formatted}' roundtrip={round}");
        }
        Log($"Format(Ctrl|Shift, LeftShift)='{HotkeyService.Format(ModifierKeys.Control | ModifierKeys.Shift, Key.LeftShift)}'");
        foreach (var g in new[] { "", "Ctrl", "Ctrl+Ctrl+A", "Foo+A", "Ctrl+Shift+F25" })
            Log($"Parse invalid '{g}' -> {HotkeyService.TryParse(g, out _, out _)}");
    }

    private static Window? FindWindow(Application app, string typeName) =>
        app.Windows.Cast<Window>().FirstOrDefault(w => w.GetType().Name == typeName);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    private static void CheckStyles(string label, Window? window)
    {
        if (window is null) { Log($"{label}: window not found"); return; }
        var hwnd = new WindowInteropHelper(window).Handle;
        long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
        Log($"{label}: visible={window.IsVisible} topmost={window.Topmost} rect=({window.Left:0},{window.Top:0},{window.ActualWidth:0}x{window.ActualHeight:0}) " +
            $"NOACTIVATE={(ex & 0x08000000) != 0} TOOLWINDOW={(ex & 0x80) != 0} TRANSPARENT={(ex & 0x20) != 0} LAYERED={(ex & 0x80000) != 0} TOPMOST={(ex & 0x8) != 0} isActive={window.IsActive}");
    }

    /// <summary>Renders the (transparent) window over a busy "game-like" backdrop to judge readability.</summary>
    private static void Render(Window? window, string path, bool gaming)
    {
        if (window is null) { Log("Render: no window"); return; }
        FrameworkElement content = window;
        var dpi = VisualTreeHelper.GetDpi(window);
        int w = (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(content);

        int pad = (int)(40 * dpi.DpiScaleX);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var size = new Rect(0, 0, (w + 2 * pad) / dpi.DpiScaleX, (h + 2 * pad) / dpi.DpiScaleY);
            var bg = new LinearGradientBrush(
                gaming ? Color.FromRgb(0x9C, 0xC8, 0xE8) : Color.FromRgb(0x23, 0x3A, 0x5E),
                gaming ? Color.FromRgb(0x5B, 0x7A, 0x3A) : Color.FromRgb(0x6B, 0x3D, 0x6E), 90);
            dc.DrawRectangle(bg, null, size);
            // Busy bright stripes to stress readability.
            for (int i = 0; i < 14; i++)
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x50, 255, 255, (byte)(i * 18))), null,
                    new Rect(i * size.Width / 14, size.Height * (i % 3) / 4, size.Width / 28, size.Height));
            dc.DrawImage(rtb, new Rect(pad / dpi.DpiScaleX, pad / dpi.DpiScaleY, content.ActualWidth, content.ActualHeight));
        }
        var final = new RenderTargetBitmap(w + 2 * pad, h + 2 * pad, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        final.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static void Log(string text)
    {
        Report.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {text}");
    }
}
