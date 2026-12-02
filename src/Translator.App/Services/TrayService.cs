using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Translator.App.ViewModels;
using WinForms = System.Windows.Forms;

namespace Translator.App.Services;

/// <summary>Notification-area icon. The WinForms NotifyIcon only provides the icon; the menu is a dark WPF ContextMenu.</summary>
public sealed class TrayService : IDisposable
{
    private readonly SessionViewModel _session;
    private readonly OverlayController _overlay;
    private WinForms.NotifyIcon? _icon;
    private ContextMenu? _menu;
    private MenuItem? _toggleItem, _overlayItem, _gamingItem;
    private bool _balloonShown;
    private bool _updateBalloonActive;

    public TrayService(SessionViewModel session, OverlayController overlay)
    {
        _session = session;
        _overlay = overlay;
    }

    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;
    /// <summary>The user clicked the "update available" balloon (the main window is shown first).</summary>
    public event EventHandler? UpdateBalloonClicked;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public void Initialize()
    {
        System.Drawing.Icon icon;
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            icon = res != null
                ? new System.Drawing.Icon(res.Stream, WinForms.SystemInformation.SmallIconSize)
                : System.Drawing.SystemIcons.Application;
        }
        catch (Exception ex)
        {
            Log.Warn("Tray icon resource not found", ex);
            icon = System.Drawing.SystemIcons.Application;
        }

        _icon = new WinForms.NotifyIcon { Icon = icon, Text = "AI Translator", Visible = true };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) ShowRequested?.Invoke(this, EventArgs.Empty);
            else if (e.Button == WinForms.MouseButtons.Right) ShowMenu();
        };
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (!_updateBalloonActive) return;
            _updateBalloonActive = false;
            ShowRequested?.Invoke(this, EventArgs.Empty);
            UpdateBalloonClicked?.Invoke(this, EventArgs.Empty);
        };
        _icon.BalloonTipClosed += (_, _) => _updateBalloonActive = false;
        BuildMenu();
        _session.PropertyChanged += OnSessionChanged;
        _overlay.PropertyChanged += (_, _) => UpdateMenu();
        UpdateMenu();
    }

    private void BuildMenu()
    {
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint, StaysOpen = false };
        MenuItem Item(string header, string glyph, Action click)
        {
            var mi = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph } };
            mi.Click += (_, _) => click();
            _menu!.Items.Add(mi);
            return mi;
        }

        Item("Показать окно", "", () => ShowRequested?.Invoke(this, EventArgs.Empty));
        _menu.Items.Add(new Separator());
        _toggleItem = Item("Начать перевод", "", () => _ = _session.ToggleAsync());
        _overlayItem = Item("Overlay", "", () => _overlay.Toggle());
        _gamingItem = Item("Gaming Mode", "", () => _overlay.ToggleGamingMode());
        _menu.Items.Add(new Separator());
        Item("Выход", "", () => ExitRequested?.Invoke(this, EventArgs.Empty));
    }

    private void ShowMenu()
    {
        if (_menu == null) return;
        UpdateMenu();
        // A WPF popup needs a foreground window of this process to close correctly when the user clicks elsewhere.
        var main = Application.Current.MainWindow;
        if (main != null)
        {
            var hwnd = new WindowInteropHelper(main).Handle;
            if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
        }
        _menu.IsOpen = true;
        _menu.Focus();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.State)) UpdateMenu();
    }

    private void UpdateMenu()
    {
        if (_toggleItem != null)
        {
            _toggleItem.Header = _session.IsRunning ? "Остановить перевод" : "Начать перевод";
            ((TextBlock)_toggleItem.Icon).Text = _session.IsRunning ? "" : "";
        }
        if (_overlayItem != null) _overlayItem.IsChecked = _overlay.IsVisible;
        if (_gamingItem != null) _gamingItem.IsChecked = _overlay.IsGamingMode;
        if (_icon != null)
        {
            var text = $"AI Translator — {_session.StateText}";
            _icon.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    public void NotifyMinimized()
    {
        if (_balloonShown || _icon == null) return;
        _balloonShown = true;
        _updateBalloonActive = false;
        try
        {
            _icon.ShowBalloonTip(3000, "AI Translator работает в фоне",
                "Приложение свёрнуто в трей. Перевод и горячие клавиши продолжают работать.", WinForms.ToolTipIcon.None);
        }
        catch (Exception ex) { Log.Warn("Balloon failed", ex); }
    }

    public void NotifyUpdate(string version)
    {
        if (_icon == null) return;
        try
        {
            _updateBalloonActive = true;
            _icon.ShowBalloonTip(8000, $"Доступна версия {version}",
                "Нажмите, чтобы открыть AI Translator и установить обновление.", WinForms.ToolTipIcon.Info);
        }
        catch (Exception ex) { Log.Warn("Update balloon failed", ex); }
    }

    public void Dispose()
    {
        if (_icon != null)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }
    }
}
