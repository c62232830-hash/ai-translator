using System.Windows.Threading;
using Translator.App.ViewModels;
using Translator.Core.Settings;

namespace Translator.App.Services;

[Flags]
public enum SettingsImpact { None = 0, Overlay = 1, Pipeline = 2, Hotkeys = 4 }

/// <summary>Debounced "save immediately" for settings edits (slider drags produce many changes),
/// then applies the change live: overlay re-layout, hotkey re-registration. The pipeline itself listens to
/// ISettingsService.Changed and restarts capture / reloads the model when needed.</summary>
public sealed class SettingsSaver
{
    private readonly ISettingsService _settings;
    private readonly OverlayController _overlay;
    private readonly ToastService _toast;
    private readonly IServiceProvider _services;
    private readonly DispatcherTimer _timer;
    private SettingsImpact _pending;

    public SettingsSaver(ISettingsService settings, OverlayController overlay, ToastService toast, IServiceProvider services)
    {
        _settings = settings;
        _overlay = overlay;
        _toast = toast;
        _services = services;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _timer.Tick += (_, _) => Flush();
    }

    public void Schedule(SettingsImpact impact = SettingsImpact.None)
    {
        _pending |= impact;
        _timer.Stop();
        _timer.Start();
    }

    public void Flush()
    {
        _timer.Stop();
        var impact = _pending;
        _pending = SettingsImpact.None;
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error("Settings save failed", ex);
            _toast.Error("Не удалось сохранить настройки: " + ex.Message);
            return;
        }

        if (impact.HasFlag(SettingsImpact.Overlay)) _overlay.ApplySettings();
        if (impact.HasFlag(SettingsImpact.Hotkeys))
            (_services.GetService(typeof(HotkeyCoordinator)) as HotkeyCoordinator)?.RegisterAll();
        if (impact.HasFlag(SettingsImpact.Pipeline) &&
            _services.GetService(typeof(SessionViewModel)) is SessionViewModel { IsRunning: true })
            _toast.Info("Изменения применены — захват перезапущен");
    }
}
