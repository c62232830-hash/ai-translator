using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Translator.App.Services;
using Translator.App.ViewModels;
using Translator.App.Views;
using Translator.Core.History;
using Translator.Core.Pipeline;
using Translator.Core.Settings;
using Translator.Overlay;

namespace Translator.App;

public partial class App : Application
{
    private SingleInstance? _single;
    private ServiceProvider? _services;
    private MainWindow? _window;
    private bool _exiting;

    public static IServiceProvider Services => ((App)Current)._services ?? throw new InvalidOperationException("Services not ready");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new SingleInstance();
        if (!_single.IsFirstInstance)
        {
            _single.SignalFirstInstance();
            _single.Dispose();
            _single = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        Log.Cleanup();
        Log.Info($"=== AI Translator {typeof(App).Assembly.GetName().Version} starting ({Environment.OSVersion}) ===");

        try
        {
            _services = Composition.Build();
            var settings = _services.GetRequiredService<ISettingsService>();
            _services.GetRequiredService<RecognitionInfo>(); // capture GPU-at-startup before any settings edit

            try { await _services.GetRequiredService<IHistoryRepository>().InitializeAsync(); }
            catch (Exception ex)
            {
                Log.Error("History init failed", ex);
                _services.GetRequiredService<ToastService>().Error("История недоступна: " + ex.Message);
            }

            var main = _services.GetRequiredService<MainViewModel>();
            _window = new MainWindow(main, settings);
            MainWindow = _window;
            main.Navigation.Navigate(PageKey.Home);

            var tray = _services.GetRequiredService<TrayService>();
            tray.ShowRequested += (_, _) => ShowMainWindow();
            tray.ExitRequested += (_, _) => _ = ExitAsync();
            tray.Initialize();
            _window.CloseRequestedToTray += (_, _) => tray.NotifyMinimized();
            _window.ExitRequested += (_, _) => _ = ExitAsync();

            _services.GetRequiredService<HotkeyCoordinator>().RegisterAll();
            var hotkeyErrors = _services.GetRequiredService<HotkeyCoordinator>().Errors.Where(kv => kv.Value != null).ToList();

            if (settings.Current.General.ShowOverlayOnStart) _services.GetRequiredService<OverlayController>().Show();

            if (settings.Current.General.StartMinimizedToTray) tray.NotifyMinimized();
            else _window.Show();

            _single.ListenForActivation(() => Dispatcher.BeginInvoke(ShowMainWindow));

            // Background update check (silent on errors; banner + sidebar badge + tray balloon when found).
            _ = _services.GetRequiredService<UpdatesViewModel>().StartupCheckAsync(TimeSpan.FromSeconds(5));

            if (hotkeyErrors.Count > 0)
                _services.GetRequiredService<ToastService>().Warning(
                    $"Некоторые горячие клавиши заняты другими программами ({hotkeyErrors.Count}). Измените их в настройках.");

            var models = _services.GetRequiredService<ModelsViewModel>();
            if (!models.IsActiveInstalled)
            {
                if (!settings.Current.General.StartMinimizedToTray)
                    await Dispatcher.InvokeAsync(() => _services.GetRequiredService<OnboardingViewModel>().Open(), DispatcherPriority.Loaded);
            }
            else
            {
                // Preload the model in the background so the first start is instant.
                var pipeline = _services.GetRequiredService<ITranslationPipeline>();
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1200);
                    try { await pipeline.WarmUpAsync(); }
                    catch (Exception ex) { Log.Warn("Warm-up failed", ex); }
                });
            }

            if (ScreenshotTour.GetFolder(e.Args) is { } tourFolder)
            {
                if (!_window.IsVisible) _window.Show();
                await ScreenshotTour.RunAsync(_window, main, tourFolder);
                await ExitAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Fatal startup error", ex);
            MessageBox.Show("Не удалось запустить AI Translator:\n\n" + ex.Message + "\n\nПодробности в журнале:\n" + Log.CurrentFile,
                "AI Translator", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    public void ShowMainWindow()
    {
        if (_window == null || _exiting) return;
        _window.ShowFromTray();
    }

    public async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("Exit requested");
        try
        {
            if (_services != null)
            {
                _services.GetService<SettingsSaver>()?.Flush();
                _window?.SaveWindowState();
                _services.GetService<TrayService>()?.Dispose();
                try { _services.GetService<HotkeyService>()?.UnregisterAll(); } catch { }
                var pipeline = _services.GetService<ITranslationPipeline>();
                if (pipeline != null)
                {
                    var stop = Task.Run(async () =>
                    {
                        try { await pipeline.StopAsync(); } catch (Exception ex) { Log.Warn("Stop on exit failed", ex); }
                    });
                    await Task.WhenAny(stop, Task.Delay(3000));
                }
                try { _services.GetService<OverlayService>()?.Dispose(); } catch { }
                async Task DisposeAll()
                {
                    try { await _services.DisposeAsync(); } catch (Exception ex) { Log.Warn("Dispose on exit failed", ex); }
                }
                await Task.WhenAny(DisposeAll(), Task.Delay(3000));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Exit cleanup failed", ex);
        }
        finally
        {
            _window?.ForceClose();
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info($"=== exit ({e.ApplicationExitCode}) ===");
        _single?.Dispose();
        base.OnExit(e);
    }

    // ---------------- global exception handling ----------------

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // keep the app alive for recoverable errors
        try { _services?.GetService<ToastService>()?.Error(e.Exception.Message, "Непредвиденная ошибка"); } catch { }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error("Unobserved task exception", e.Exception);
        e.SetObserved();
        try { _services?.GetService<ToastService>()?.Error(e.Exception.InnerException?.Message ?? e.Exception.Message, "Ошибка фоновой операции"); } catch { }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Error($"Fatal unhandled exception (terminating={e.IsTerminating})", e.ExceptionObject as Exception);
    }
}
