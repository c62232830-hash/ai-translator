using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Translator.Overlay;

/// <summary>
/// Normal-mode overlay: a frameless glass panel with the latest transcript lines. Never activates
/// (WS_EX_NOACTIVATE), hidden from Alt-Tab (WS_EX_TOOLWINDOW). Move/resize are done manually with
/// SetWindowPos because the system move/size loop does not repaint non-activating windows live.
/// </summary>
public partial class OverlayWindow : Window
{
    public static readonly DependencyProperty TranslationFontSizeProperty =
        DependencyProperty.Register(nameof(TranslationFontSize), typeof(double), typeof(OverlayWindow), new PropertyMetadata(20.0));
    public static readonly DependencyProperty OriginalFontSizeProperty =
        DependencyProperty.Register(nameof(OriginalFontSize), typeof(double), typeof(OverlayWindow), new PropertyMetadata(14.0));
    public static readonly DependencyProperty ShowOriginalProperty =
        DependencyProperty.Register(nameof(ShowOriginal), typeof(bool), typeof(OverlayWindow), new PropertyMetadata(true));
    public static readonly DependencyProperty IsPinnedProperty =
        DependencyProperty.Register(nameof(IsPinned), typeof(bool), typeof(OverlayWindow), new PropertyMetadata(true));
    public static readonly DependencyProperty PanelBackgroundProperty =
        DependencyProperty.Register(nameof(PanelBackground), typeof(Brush), typeof(OverlayWindow));
    public static readonly DependencyProperty PanelBorderProperty =
        DependencyProperty.Register(nameof(PanelBorder), typeof(Brush), typeof(OverlayWindow));

    private const double MinFont = 12, MaxFont = 64, FontStep = 2;
    private const double MinOpacity = 0.2, MaxOpacity = 1.0, OpacityStep = 0.1;

    [Flags]
    private enum Edge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    private readonly ISettingsService _settings;
    private readonly Action _requestSave;
    private readonly Action _hideRequested;
    private readonly Action _toggleOriginalRequested;
    private readonly ObservableCollection<TranscriptItemViewModel> _items = new();
    private bool _scrollPending;

    private IntPtr _hwnd;
    private int _maxLines = 6;
    private Edge _trackEdges;
    private UIElement? _trackElement;
    private NativeMethods.POINT _trackStartCursor;
    private NativeMethods.RECT _trackStartRect;

    internal OverlayWindow(ISettingsService settings, Action requestSave, Action hideRequested, Action toggleOriginalRequested)
    {
        _settings = settings;
        _requestSave = requestSave;
        _hideRequested = hideRequested;
        _toggleOriginalRequested = toggleOriginalRequested;
        InitializeComponent();
        LinesHost.ItemsSource = _items;
        ApplySettings(applyGeometry: true);
    }

    public double TranslationFontSize { get => (double)GetValue(TranslationFontSizeProperty); set => SetValue(TranslationFontSizeProperty, value); }
    public double OriginalFontSize { get => (double)GetValue(OriginalFontSizeProperty); set => SetValue(OriginalFontSizeProperty, value); }
    public bool ShowOriginal { get => (bool)GetValue(ShowOriginalProperty); set => SetValue(ShowOriginalProperty, value); }
    public bool IsPinned { get => (bool)GetValue(IsPinnedProperty); set => SetValue(IsPinnedProperty, value); }
    public Brush PanelBackground { get => (Brush)GetValue(PanelBackgroundProperty); set => SetValue(PanelBackgroundProperty, value); }
    public Brush PanelBorder { get => (Brush)GetValue(PanelBorderProperty); set => SetValue(PanelBorderProperty, value); }

    internal bool AllowClose { get; set; }

    // ------------------------------------------------------------------ settings

    internal void ApplySettings(bool applyGeometry)
    {
        var o = _settings.Current.Overlay;
        double font = Math.Clamp(double.IsFinite(o.FontSize) ? o.FontSize : 20, MinFont, MaxFont);
        TranslationFontSize = font;
        OriginalFontSize = Math.Round(Math.Max(11, font * 0.68), 1);
        ShowOriginal = o.ShowOriginal;
        IsPinned = o.Topmost;
        Topmost = o.Topmost;
        PinGlyph.Text = o.Topmost ? "" : "";

        double opacity = Math.Clamp(double.IsFinite(o.Opacity) ? o.Opacity : 0.85, MinOpacity, MaxOpacity);
        PanelBackground = Frozen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), 0x12, 0x13, 0x18)));
        PanelBorder = Frozen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(0x18 + opacity * 0x18), 0xFF, 0xFF, 0xFF)));

        _maxLines = Math.Clamp(o.MaxLines, 1, 50);
        TrimToMaxLines();

        if (applyGeometry) ApplyGeometry(o);
    }

    private void ApplyGeometry(OverlaySettings o)
    {
        double width = double.IsFinite(o.Width) && o.Width >= MinWidth ? o.Width : 760;
        double height = double.IsFinite(o.Height) && o.Height >= MinHeight ? o.Height : 220;
        if (!Width.Equals(width)) Width = width;
        if (!Height.Equals(height)) Height = height;

        if (double.IsFinite(o.Left) && double.IsFinite(o.Top))
        {
            if (!Left.Equals(o.Left)) Left = o.Left;
            if (!Top.Equals(o.Top)) Top = o.Top;
            if (_hwnd != IntPtr.Zero) EnsureOnScreen();
        }
        else
        {
            PlaceDefault();
        }
    }

    /// <summary>Bottom-center of the primary work area.</summary>
    internal void PlaceDefault()
    {
        var wa = SystemParameters.WorkArea;
        double width = Math.Min(double.IsFinite(Width) ? Width : 760, wa.Width - 32);
        double height = Math.Min(double.IsFinite(Height) ? Height : 220, wa.Height - 32);
        Width = width;
        Height = height;
        Left = Math.Round(wa.Left + (wa.Width - width) / 2);
        Top = Math.Round(wa.Bottom - height - 40);
    }

    /// <summary>If the window is not meaningfully visible on any monitor, move it to the default spot.</summary>
    private void EnsureOnScreen()
    {
        if (!NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        IntPtr monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONULL);
        if (!NativeMethods.TryGetMonitorInfo(monitor, out var info))
        {
            PlaceDefault();
            return;
        }
        var wa = info.rcWork;
        int visibleW = Math.Min(rect.Right, wa.Right) - Math.Max(rect.Left, wa.Left);
        int visibleH = Math.Min(rect.Bottom, wa.Bottom) - Math.Max(rect.Top, wa.Top);
        if (visibleW < 80 || visibleH < 48) PlaceDefault();
    }

    private void PersistGeometry()
    {
        var o = _settings.Current.Overlay;
        o.Left = Math.Round(Left);
        o.Top = Math.Round(Top);
        o.Width = Math.Round(ActualWidth);
        o.Height = Math.Round(ActualHeight);
        _requestSave();
    }

    // ------------------------------------------------------------------ lines

    internal void Upsert(TranscriptLine line)
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].Id != line.Id) continue;
            if (line.IsRemoved)
            {
                _items.RemoveAt(i);
                UpdateCurrentMarkers();
            }
            else
            {
                _items[i].Update(line);
            }
            ScrollToEndSoon();
            return;
        }
        if (line.IsRemoved) return;

        // Unknown id: drop stale lines older than everything shown when the view is already full.
        if (_items.Count >= _maxLines && _items.Count > 0 && line.Id < _items[0].Id) return;

        int insertAt = _items.Count;
        while (insertAt > 0 && _items[insertAt - 1].Id > line.Id) insertAt--;
        _items.Insert(insertAt, new TranscriptItemViewModel(line));
        TrimToMaxLines();
        UpdateCurrentMarkers();
        ScrollToEndSoon();
    }

    internal void Reset(IEnumerable<TranscriptLine> lines)
    {
        _items.Clear();
        foreach (var line in lines.Where(l => !l.IsRemoved).OrderBy(l => l.Id).TakeLast(_maxLines))
            _items.Add(new TranscriptItemViewModel(line));
        UpdateCurrentMarkers();
        ScrollToEndSoon();
    }

    private void TrimToMaxLines()
    {
        bool changed = false;
        while (_items.Count > _maxLines)
        {
            _items.RemoveAt(0);
            changed = true;
        }
        if (changed) UpdateCurrentMarkers();
    }

    private void UpdateCurrentMarkers()
    {
        for (int i = 0; i < _items.Count; i++)
            _items[i].IsCurrent = i == _items.Count - 1;
        EmptyHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollToEndSoon()
    {
        if (_scrollPending) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _scrollPending = false;
            Scroller.ScrollToEnd();
        });
    }

    // ------------------------------------------------------------------ window plumbing

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.UpdateExStyle(_hwnd,
            NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE,
            NativeMethods.WS_EX_APPWINDOW);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        EnsureOnScreen();
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            _hideRequested();
        }
        base.OnClosing(e);
    }

    internal void AssertTopmost()
    {
        if (IsPinned && IsVisible) NativeMethods.AssertTopmost(_hwnd);
    }

    // ------------------------------------------------------------------ manual move / resize

    private void OnPanelMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1) return;
        BeginTracking((UIElement)sender, Edge.Move, e);
    }

    private void OnResizeMouseDown(object sender, MouseButtonEventArgs e)
    {
        var element = (FrameworkElement)sender;
        var tag = (string)element.Tag;
        Edge edges = Edge.None;
        if (tag.Contains('L')) edges |= Edge.Left;
        if (tag.Contains('R')) edges |= Edge.Right;
        if (tag.Contains('T')) edges |= Edge.Top;
        if (tag.Contains('B')) edges |= Edge.Bottom;
        BeginTracking(element, edges, e);
    }

    private void BeginTracking(UIElement element, Edge edges, MouseButtonEventArgs e)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetCursorPos(out _trackStartCursor) || !NativeMethods.GetWindowRect(_hwnd, out _trackStartRect)) return;
        _trackEdges = edges;
        _trackElement = element;
        element.CaptureMouse();
        e.Handled = true;
    }

    private void OnTrackMouseMove(object sender, MouseEventArgs e)
    {
        if (_trackElement is null || !ReferenceEquals(sender, _trackElement)) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndTracking();
            return;
        }
        if (!NativeMethods.GetCursorPos(out var cursor)) return;
        int dx = cursor.X - _trackStartCursor.X;
        int dy = cursor.Y - _trackStartCursor.Y;
        var r = _trackStartRect;

        const uint flags = NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
        if (_trackEdges == Edge.Move)
        {
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, r.Left + dx, r.Top + dy, 0, 0, flags | NativeMethods.SWP_NOSIZE);
            return;
        }

        var scale = DeviceScale();
        int minW = (int)Math.Ceiling(MinWidth * scale.X);
        int minH = (int)Math.Ceiling(MinHeight * scale.Y);
        int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        if (_trackEdges.HasFlag(Edge.Left)) left = Math.Min(r.Left + dx, r.Right - minW);
        if (_trackEdges.HasFlag(Edge.Right)) right = Math.Max(r.Right + dx, r.Left + minW);
        if (_trackEdges.HasFlag(Edge.Top)) top = Math.Min(r.Top + dy, r.Bottom - minH);
        if (_trackEdges.HasFlag(Edge.Bottom)) bottom = Math.Max(r.Bottom + dy, r.Top + minH);
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, left, top, right - left, bottom - top, flags);
    }

    private void OnTrackMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_trackElement is null || !ReferenceEquals(sender, _trackElement)) return;
        e.Handled = true;
        EndTracking();
    }

    private void OnTrackLostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _trackElement)) EndTracking();
    }

    private void EndTracking()
    {
        var element = _trackElement;
        if (element is null) return;
        _trackElement = null;
        _trackEdges = Edge.None;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
        PersistGeometry();
    }

    private Vector DeviceScale()
    {
        var source = PresentationSource.FromVisual(this);
        var m = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        return new Vector(m.M11, m.M22);
    }

    // ------------------------------------------------------------------ toolbar

    private void OnFontSmaller(object sender, RoutedEventArgs e) => ChangeFont(-FontStep);
    private void OnFontLarger(object sender, RoutedEventArgs e) => ChangeFont(FontStep);

    private void ChangeFont(double delta)
    {
        var o = _settings.Current.Overlay;
        o.FontSize = Math.Clamp(Math.Round(TranslationFontSize + delta), MinFont, MaxFont);
        ApplySettings(applyGeometry: false);
        ScrollToEndSoon();
        _requestSave();
    }

    private void OnOpacityLower(object sender, RoutedEventArgs e) => ChangeOpacity(-OpacityStep);
    private void OnOpacityHigher(object sender, RoutedEventArgs e) => ChangeOpacity(OpacityStep);

    private void ChangeOpacity(double delta)
    {
        var o = _settings.Current.Overlay;
        o.Opacity = Math.Round(Math.Clamp(o.Opacity + delta, MinOpacity, MaxOpacity), 2);
        ApplySettings(applyGeometry: false);
        _requestSave();
    }

    private void OnToggleOriginal(object sender, RoutedEventArgs e) => _toggleOriginalRequested();

    private void OnTogglePin(object sender, RoutedEventArgs e)
    {
        var o = _settings.Current.Overlay;
        o.Topmost = !o.Topmost;
        ApplySettings(applyGeometry: false);
        if (!o.Topmost && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        _requestSave();
    }

    private void OnClose(object sender, RoutedEventArgs e) => _hideRequested();

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
