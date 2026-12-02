using CommunityToolkit.Mvvm.ComponentModel;
using Translator.Overlay;

namespace Translator.App.Services;

/// <summary>Thin observable facade over Translator.Overlay.OverlayService so views can bind to overlay state.
/// All overlay calls are guarded: an overlay failure must never take the main window down.</summary>
public sealed partial class OverlayController : ObservableObject
{
    private readonly OverlayService _overlay;
    private readonly ToastService _toast;

    public OverlayController(OverlayService overlay, ToastService toast)
    {
        _overlay = overlay;
        _toast = toast;
        _overlay.StateChanged += (_, _) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(Sync);
        Sync();
    }

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private bool _isGamingMode;

    public void Show() => Guard(() => _overlay.Show(), "показать overlay");
    public void Hide() => Guard(() => _overlay.Hide(), "скрыть overlay");
    public void Toggle() => Guard(() => _overlay.Toggle(), "переключить overlay");

    public void SetGamingMode(bool on) => Guard(() =>
    {
        _overlay.SetGamingMode(on);
        if (on && !_overlay.IsVisible) _overlay.Show();
    }, "переключить Gaming Mode");

    public void ToggleGamingMode() => Guard(() =>
    {
        _overlay.ToggleGamingMode();
        if (_overlay.IsGamingMode && !_overlay.IsVisible) _overlay.Show();
    }, "переключить Gaming Mode");

    public void ToggleOriginal() => Guard(() => _overlay.ToggleOriginal(), "переключить оригинал");
    public void ApplySettings() => Guard(() => _overlay.ApplySettings(), "применить настройки overlay");
    public void ResetPosition() => Guard(() => _overlay.ResetPosition(), "сбросить позицию overlay");

    private void Guard(Action action, string what)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Error($"Overlay: failed to {what}", ex);
            _toast.Error($"Не удалось {what}: {ex.Message}");
        }
        Sync();
    }

    private void Sync()
    {
        try
        {
            IsVisible = _overlay.IsVisible;
            IsGamingMode = _overlay.IsGamingMode;
        }
        catch (Exception ex) { Log.Warn("Overlay state sync failed", ex); }
    }
}
