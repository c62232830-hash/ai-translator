using System.IO;
using System.Windows.Threading;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Translator.Overlay;

/// <summary>
/// Owns the normal overlay window and the gaming subtitle window, feeds them transcript lines and keeps
/// them on top. Create and use on the WPF UI thread; pipeline events are marshalled automatically.
/// </summary>
public sealed class OverlayService : IDisposable
{
    private const int RecentCapacity = 40;
    private static readonly TimeSpan TopmostInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    private readonly ISettingsService _settings;
    private readonly ITranslationPipeline _pipeline;
    private readonly Dispatcher _dispatcher;
    private readonly List<TranscriptLine> _recent = new();
    private readonly DispatcherTimer _topmostTimer;
    private readonly DispatcherTimer _saveTimer;

    private OverlayWindow? _overlay;
    private SubtitleWindow? _subtitles;
    private bool _isVisible;
    private bool _isGamingMode;
    private bool _savingOwnChanges;
    private bool _disposed;

    public OverlayService(ISettingsService settings, ITranslationPipeline pipeline)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _dispatcher = Dispatcher.CurrentDispatcher;

        _topmostTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TopmostInterval };
        _topmostTimer.Tick += (_, _) => OnTopmostTick();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) => FlushSave();

        _pipeline.LineUpdated += OnLineUpdated;
        _settings.Changed += OnSettingsChanged;
    }

    public bool IsVisible => _isVisible;
    public bool IsGamingMode => _isGamingMode;

    /// <summary>Visibility or mode changed. Raised on the UI thread.</summary>
    public event EventHandler? StateChanged;

    public void Show() => OnUi(() =>
    {
        if (_disposed || _isVisible) return;
        _isVisible = true;
        ShowActiveWindow();
        UpdateTopmostTimer();
        RaiseStateChanged();
    });

    public void Hide() => OnUi(() =>
    {
        if (_disposed || !_isVisible) return;
        _isVisible = false;
        _overlay?.Hide();
        _subtitles?.Hide();
        UpdateTopmostTimer();
        RaiseStateChanged();
    });

    public void Toggle()
    {
        if (_isVisible) Hide(); else Show();
    }

    public void SetGamingMode(bool enabled) => OnUi(() =>
    {
        if (_disposed || _isGamingMode == enabled) return;
        if (_isVisible)
        {
            if (_isGamingMode) _subtitles?.Hide(); else _overlay?.Hide();
        }
        _isGamingMode = enabled;
        if (_isVisible) ShowActiveWindow();
        UpdateTopmostTimer();
        RaiseStateChanged();
    });

    public void ToggleGamingMode() => SetGamingMode(!_isGamingMode);

    /// <summary>Flips ShowOriginal of the active mode and saves.</summary>
    public void ToggleOriginal() => OnUi(() =>
    {
        if (_disposed) return;
        var s = _settings.Current;
        if (_isGamingMode) s.Gaming.ShowOriginal = !s.Gaming.ShowOriginal;
        else s.Overlay.ShowOriginal = !s.Overlay.ShowOriginal;
        ApplySettingsCore();
        SaveNow();
    });

    /// <summary>Re-reads overlay and gaming settings (opacity, font, position, ...) and applies them live.</summary>
    public void ApplySettings() => OnUi(() =>
    {
        if (!_disposed) ApplySettingsCore();
    });

    public void ResetPosition() => OnUi(() =>
    {
        if (_disposed) return;
        if (_isGamingMode)
        {
            _subtitles?.Reposition(force: true);
            return;
        }
        var o = _settings.Current.Overlay;
        o.Left = double.NaN;
        o.Top = double.NaN;
        if (_overlay is not null)
        {
            _overlay.PlaceDefault();
            o.Left = Math.Round(_overlay.Left);
            o.Top = Math.Round(_overlay.Top);
            o.Width = Math.Round(_overlay.Width);
            o.Height = Math.Round(_overlay.Height);
        }
        SaveNow();
    });

    // ------------------------------------------------------------------ internals

    private void ApplySettingsCore()
    {
        _overlay?.ApplySettings(applyGeometry: true);
        _subtitles?.ApplySettings();
        UpdateTopmostTimer();
    }

    private void ShowActiveWindow()
    {
        if (_isGamingMode)
        {
            var window = _subtitles ??= new SubtitleWindow(_settings);
            window.ApplySettings();
            window.Reset(_recent);
            window.Show();
            window.Reposition(force: true);
            window.AssertTopmost();
        }
        else
        {
            var window = _overlay ??= new OverlayWindow(_settings, RequestSave, Hide, ToggleOriginal);
            window.ApplySettings(applyGeometry: true);
            window.Reset(_recent);
            window.Show();
            window.AssertTopmost();
        }
    }

    private void OnLineUpdated(object? sender, TranscriptLine line)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () => HandleLine(line));
    }

    private void HandleLine(TranscriptLine line)
    {
        if (_disposed) return;

        int index = _recent.FindIndex(l => l.Id == line.Id);
        if (line.IsRemoved)
        {
            if (index >= 0) _recent.RemoveAt(index);
        }
        else if (index >= 0)
        {
            _recent[index] = line;
        }
        else
        {
            int insertAt = _recent.Count;
            while (insertAt > 0 && _recent[insertAt - 1].Id > line.Id) insertAt--;
            _recent.Insert(insertAt, line);
            if (_recent.Count > RecentCapacity) _recent.RemoveRange(0, _recent.Count - RecentCapacity);
        }

        if (!_isVisible) return;
        if (_isGamingMode) _subtitles?.Upsert(line);
        else _overlay?.Upsert(line);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || _savingOwnChanges) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_disposed) ApplySettingsCore();
        });
    }

    private void RequestSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushSave()
    {
        _saveTimer.Stop();
        SaveNow();
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        _savingOwnChanges = true;
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { _savingOwnChanges = false; }
    }

    private void UpdateTopmostTimer()
    {
        bool needed = _isVisible && (_isGamingMode || _settings.Current.Overlay.Topmost);
        if (needed && !_topmostTimer.IsEnabled) _topmostTimer.Start();
        else if (!needed && _topmostTimer.IsEnabled) _topmostTimer.Stop();
    }

    private void OnTopmostTick()
    {
        if (!_isVisible) return;
        if (_isGamingMode) _subtitles?.AssertTopmost();
        else _overlay?.AssertTopmost();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        OnUi(() =>
        {
            if (_disposed) return;
            _disposed = true;
            _pipeline.LineUpdated -= OnLineUpdated;
            _settings.Changed -= OnSettingsChanged;
            _topmostTimer.Stop();
            if (_saveTimer.IsEnabled)
            {
                _saveTimer.Stop();
                _savingOwnChanges = true;
                try { _settings.Save(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                finally { _savingOwnChanges = false; }
            }
            if (_overlay is not null)
            {
                _overlay.AllowClose = true;
                _overlay.Close();
                _overlay = null;
            }
            if (_subtitles is not null)
            {
                _subtitles.AllowClose = true;
                _subtitles.Close();
                _subtitles = null;
            }
            _isVisible = false;
        });
    }
}
