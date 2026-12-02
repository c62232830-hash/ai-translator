using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Translator.App.ViewModels;

namespace Translator.App.Services;

/// <summary>Diagnostics: <c>Translator.exe --screenshot-tour &lt;folder&gt;</c> renders every page at 1280x800 and 900x600
/// to PNG files (RenderTargetBitmap, so it never captures other windows) and exits. Used for visual QA.</summary>
public static class ScreenshotTour
{
    public static string? GetFolder(string[] args)
    {
        int i = Array.IndexOf(args, "--screenshot-tour");
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static async Task RunAsync(Window window, MainViewModel vm, string folder)
    {
        Directory.CreateDirectory(folder);
        (int W, int H)[] sizes = [(1280, 800), (900, 600)];
        foreach (var (w, h) in sizes)
        {
            window.WindowState = WindowState.Normal;
            window.Width = w;
            window.Height = h;
            await Task.Delay(700);
            foreach (var item in vm.NavItems)
            {
                vm.Navigation.Navigate(item.Key);
                await Task.Delay(1100); // let the page transition finish
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Save(window, Path.Combine(folder, $"{item.Key.ToString().ToLowerInvariant()}-{w}x{h}.png"));
            }
        }
        // Update banner (sample data, nothing is downloaded) at both sizes, with release notes expanded.
        var sample = new Translator.Updates.UpdateInfo(new Version(1, 1, 0), "v1.1.0",
            "## Что нового\n- **Gemini**: контекстный перевод сленга\n- Быстрее запуск модели на GPU\n- Исправлено мерцание субтитров в Gaming Mode",
            DateTimeOffset.Now.AddDays(-1), new Uri("https://example.invalid/setup.exe"), 87_400_000, null,
            new Uri("https://github.com/c62232830-hash/ai-translator/releases"));
        vm.Navigation.Navigate(PageKey.About);
        foreach (var (w, h) in sizes)
        {
            window.Width = w;
            window.Height = h;
            vm.Updates.ShowPreview(sample, expandNotes: w > 1000);
            await Task.Delay(900);
            Save(window, Path.Combine(folder, $"update-banner-{w}x{h}.png"));
        }
        vm.Updates.ClearPreview();

        // Onboarding dialog and a confirm dialog for completeness.
        vm.Onboarding.Open();
        await Task.Delay(900);
        Save(window, Path.Combine(folder, "onboarding-900x600.png"));
        vm.Onboarding.IsOpen = false;
        _ = vm.Dialogs.ConfirmAsync("Очистить всю историю?", "Будут безвозвратно удалены все сохранённые переводы. Это действие нельзя отменить.", "Очистить всё", danger: true);
        await Task.Delay(700);
        Save(window, Path.Combine(folder, "dialog-900x600.png"));
        vm.Dialogs.Current?.CancelCommand.Execute(null);
        Log.Info($"Screenshot tour saved to {folder}");
    }

    private static void Save(Window window, string path)
    {
        if (window.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        int pw = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        int ph = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            // The DWM backdrop is not part of the WPF visual tree: paint the fallback gradient underneath.
            dc.DrawRectangle((Brush)window.FindResource("WindowFallbackBrush"), null, bounds);
            dc.DrawRectangle(new VisualBrush(root), null, bounds);
        }
        var rtb = new RenderTargetBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
