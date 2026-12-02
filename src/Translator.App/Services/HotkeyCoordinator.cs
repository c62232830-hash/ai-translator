using CommunityToolkit.Mvvm.ComponentModel;
using Translator.App.ViewModels;
using Translator.Core.Settings;
using Translator.Overlay;

namespace Translator.App.Services;

public sealed record HotkeyAction(string Name, string Title, string Description, Func<HotkeySettings, string> Get, Action<HotkeySettings, string> Set);

/// <summary>Registers the global hotkeys from HotkeySettings and routes them to the session / overlay.
/// Keeps per-action registration errors for the settings page.</summary>
public sealed partial class HotkeyCoordinator : ObservableObject
{
    private readonly HotkeyService _hotkeys;
    private readonly ISettingsService _settings;
    private readonly SessionViewModel _session;
    private readonly OverlayController _overlay;
    private bool _suspended;

    public static readonly IReadOnlyList<HotkeyAction> Actions =
    [
        new("ToggleTranslation", "Старт / стоп перевода", "Запуск и остановка распознавания", h => h.ToggleTranslation, (h, v) => h.ToggleTranslation = v),
        new("ToggleOverlay", "Показать / скрыть overlay", "Окно субтитров поверх других окон", h => h.ToggleOverlay, (h, v) => h.ToggleOverlay = v),
        new("ToggleGamingMode", "Gaming Mode", "Компактные субтитры для игр", h => h.ToggleGamingMode, (h, v) => h.ToggleGamingMode = v),
        new("ToggleOriginal", "Показать / скрыть оригинал", "Исходный текст в overlay", h => h.ToggleOriginal, (h, v) => h.ToggleOriginal = v),
        new("CopyLastTranslation", "Копировать последний перевод", "В буфер обмена", h => h.CopyLastTranslation, (h, v) => h.CopyLastTranslation = v),
    ];

    public HotkeyCoordinator(HotkeyService hotkeys, ISettingsService settings, SessionViewModel session, OverlayController overlay)
    {
        _hotkeys = hotkeys;
        _settings = settings;
        _session = session;
        _overlay = overlay;
    }

    public Dictionary<string, string?> Errors { get; } = [];

    /// <summary>Raised after (re)registration so pages can refresh error labels.</summary>
    public event EventHandler? Registered;

    public void RegisterAll()
    {
        if (_suspended) return;
        _hotkeys.UnregisterAll();
        Errors.Clear();
        var h = _settings.Current.Hotkeys;
        foreach (var a in Actions)
        {
            var gesture = a.Get(h);
            if (string.IsNullOrWhiteSpace(gesture)) { Errors[a.Name] = null; continue; }
            try
            {
                _hotkeys.Register(a.Name, gesture, CallbackFor(a.Name), out var error);
                Errors[a.Name] = error;
                if (error != null) Log.Warn($"Hotkey {a.Name} ({gesture}): {error}");
            }
            catch (Exception ex)
            {
                Errors[a.Name] = ex.Message;
                Log.Error($"Hotkey {a.Name} registration failed", ex);
            }
        }
        Registered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Temporarily releases all hotkeys (while the user is recording a new combination).</summary>
    public void Suspend()
    {
        _suspended = true;
        _hotkeys.UnregisterAll();
    }

    public void Resume()
    {
        _suspended = false;
        RegisterAll();
    }

    private Action CallbackFor(string name) => name switch
    {
        "ToggleTranslation" => () => _ = _session.ToggleAsync(),
        "ToggleOverlay" => () => _overlay.Toggle(),
        "ToggleGamingMode" => () => _overlay.ToggleGamingMode(),
        "ToggleOriginal" => () => _overlay.ToggleOriginal(),
        "CopyLastTranslation" => () => _ = _session.CopyLastAsync(),
        _ => () => { },
    };

    public void Dispose() => _hotkeys.Dispose();
}
