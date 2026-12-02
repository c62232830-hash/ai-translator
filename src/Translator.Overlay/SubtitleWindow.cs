using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Translator.Overlay;

/// <summary>
/// Gaming-mode subtitles: outlined, centered text near the edge of the monitor that hosts the foreground
/// window. Click-through (WS_EX_TRANSPARENT), never activates. Fixed-size window with bottom/top-anchored
/// content, so new lines never move the window; no timers run while idle except a one-shot fade timer.
/// </summary>
internal sealed class SubtitleWindow : Window
{
    private readonly ISettingsService _settings;
    private readonly StackPanel _stack;
    private readonly Dictionary<long, SubtitleLineView> _views = new();
    private readonly DispatcherTimer _fadeTimer;

    private IntPtr _hwnd;
    private IntPtr _monitor;
    private GamingSettings _applied = new();
    private Brush _backdrop = Brushes.Transparent;

    public SubtitleWindow(ISettingsService settings)
    {
        _settings = settings;
        Title = "Переводчик — субтитры";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        _stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        Content = _stack;

        _fadeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _fadeTimer.Tick += (_, _) => OnFadeTimer();

        ApplySettings();
    }

    internal bool AllowClose { get; set; }

    // ------------------------------------------------------------------ settings & placement

    public void ApplySettings()
    {
        var g = _settings.Current.Gaming;
        _applied = new GamingSettings
        {
            Position = g.Position == OverlayPosition.Custom ? OverlayPosition.BottomCenter : g.Position,
            FontSize = Math.Clamp(double.IsFinite(g.FontSize) ? g.FontSize : 26, 12, 96),
            Opacity = Math.Clamp(double.IsFinite(g.Opacity) ? g.Opacity : 0.75, 0, 1),
            ShowOriginal = g.ShowOriginal,
            ClickThrough = g.ClickThrough,
            MaxLines = Math.Clamp(g.MaxLines, 1, 10),
            FadeAfterSeconds = Math.Max(0, g.FadeAfterSeconds),
            OffsetY = double.IsFinite(g.OffsetY) ? Math.Max(0, g.OffsetY) : 120,
        };

        // Backdrop: translucent rounded plate behind each line; Opacity 0 = outline-only subtitles.
        byte alpha = (byte)Math.Round(_applied.Opacity * 0.7 * 255);
        _backdrop = alpha < 6 ? Brushes.Transparent : Frozen(new SolidColorBrush(Color.FromArgb(alpha, 0x08, 0x09, 0x0C)));

        _stack.VerticalAlignment = _applied.Position == OverlayPosition.TopCenter ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        foreach (var view in _views.Values) view.Apply(_applied, _backdrop, LineAlignment());
        TrimToMaxLines();

        if (_hwnd != IntPtr.Zero)
        {
            ApplyClickThrough();
            Reposition(force: true);
        }
        RescheduleFade();
    }

    private HorizontalAlignment LineAlignment() => _applied.Position switch
    {
        OverlayPosition.BottomLeft => HorizontalAlignment.Left,
        OverlayPosition.BottomRight => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center,
    };

    private void ApplyClickThrough()
    {
        const long clickThrough = NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED;
        if (_applied.ClickThrough)
            NativeMethods.UpdateExStyle(_hwnd, clickThrough, 0);
        else
            NativeMethods.UpdateExStyle(_hwnd, 0, NativeMethods.WS_EX_TRANSPARENT);
    }

    /// <summary>Moves the window to the monitor of the foreground window (if it changed, or when forced).</summary>
    public void Reposition(bool force)
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        IntPtr monitor = NativeMethods.MonitorFromWindow(foreground == IntPtr.Zero ? _hwnd : foreground, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        if (!force && monitor == _monitor) return;
        if (!NativeMethods.TryGetMonitorInfo(monitor, out var info)) return;
        _monitor = monitor;

        // Full monitor bounds: borderless-fullscreen games cover the taskbar area too.
        var area = info.rcMonitor;
        double monitorScale = NativeMethods.GetMonitorScale(monitor);
        var wpf = DeviceScale();

        double lineHeight = _applied.FontSize * 1.42 * (_applied.ShowOriginal ? 1.75 : 1.0);
        double heightDip = Math.Min(area.Height / monitorScale * 0.6, _applied.MaxLines * (lineHeight * 2 + 18) + 16);
        double widthFraction = LineAlignment() == HorizontalAlignment.Center ? 0.84 : 0.6;
        int widthPx = (int)Math.Round(area.Width * widthFraction);
        int heightPx = (int)Math.Round(heightDip * monitorScale);
        int marginX = (int)Math.Round(40 * monitorScale);
        int offsetY = (int)Math.Round(_applied.OffsetY * monitorScale);

        int x = LineAlignment() switch
        {
            HorizontalAlignment.Left => area.Left + marginX,
            HorizontalAlignment.Right => area.Right - marginX - widthPx,
            _ => area.Left + (area.Width - widthPx) / 2,
        };
        int y = _applied.Position == OverlayPosition.TopCenter
            ? area.Top + offsetY
            : area.Bottom - offsetY - heightPx;
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - heightPx));

        // Keep WPF's DIP size consistent with the pixel rect for the current DPI context.
        Width = widthPx / wpf.X;
        Height = heightPx / wpf.Y;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, y, widthPx, heightPx,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    internal void AssertTopmost()
    {
        if (!IsVisible) return;
        Reposition(force: false);
        NativeMethods.AssertTopmost(_hwnd);
    }

    private Vector DeviceScale()
    {
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        return new Vector(m.M11 > 0 ? m.M11 : 1, m.M22 > 0 ? m.M22 : 1);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.UpdateExStyle(_hwnd,
            NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE,
            NativeMethods.WS_EX_APPWINDOW);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplyClickThrough();
        Reposition(force: true);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Reposition(force: true));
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
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _fadeTimer.Stop();
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ lines

    public void Upsert(TranscriptLine line)
    {
        if (line.IsRemoved)
        {
            if (_views.Remove(line.Id, out var removed)) _stack.Children.Remove(removed);
            RescheduleFade();
            return;
        }

        if (_views.TryGetValue(line.Id, out var view))
        {
            view.Update(line);
        }
        else
        {
            if (_views.Count >= _applied.MaxLines && _views.Count > 0 && line.Id < _views.Keys.Min()) return;
            view = new SubtitleLineView(line.Id);
            view.Apply(_applied, _backdrop, LineAlignment());
            view.Update(line);
            int index = 0;
            while (index < _stack.Children.Count && ((SubtitleLineView)_stack.Children[index]).Id < line.Id) index++;
            _stack.Children.Insert(index, view);
            _views[line.Id] = view;
            view.AnimateIn();
            TrimToMaxLines();
        }
        RescheduleFade();
    }

    public void Reset(IEnumerable<TranscriptLine> lines)
    {
        _stack.Children.Clear();
        _views.Clear();
        var cutoff = DateTime.UtcNow - TimeSpan.FromSeconds(_applied.FadeAfterSeconds);
        foreach (var line in lines.Where(l => !l.IsRemoved).OrderBy(l => l.Id).TakeLast(_applied.MaxLines))
        {
            if (_applied.FadeAfterSeconds > 0 && line.TimestampUtc < cutoff) continue;
            var view = new SubtitleLineView(line.Id);
            view.Apply(_applied, _backdrop, LineAlignment());
            view.Update(line);
            _stack.Children.Add(view);
            _views[line.Id] = view;
        }
        RescheduleFade();
    }

    private void TrimToMaxLines()
    {
        while (_stack.Children.Count > _applied.MaxLines)
        {
            var oldest = (SubtitleLineView)_stack.Children[0];
            _stack.Children.RemoveAt(0);
            _views.Remove(oldest.Id);
        }
    }

    // ------------------------------------------------------------------ fading (one-shot timer, idle = no timer)

    private void RescheduleFade()
    {
        _fadeTimer.Stop();
        if (_applied.FadeAfterSeconds <= 0 || _views.Count == 0) return;

        var fadeAfter = TimeSpan.FromSeconds(_applied.FadeAfterSeconds);
        DateTime? next = null;
        foreach (var view in _views.Values)
        {
            if (view.IsFading) continue;
            var due = view.LastUpdatedUtc + fadeAfter;
            if (next is null || due < next) next = due;
        }
        if (next is null) return;

        var delay = next.Value - DateTime.UtcNow;
        _fadeTimer.Interval = delay < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : delay;
        _fadeTimer.Start();
    }

    private void OnFadeTimer()
    {
        _fadeTimer.Stop();
        var now = DateTime.UtcNow;
        var fadeAfter = TimeSpan.FromSeconds(_applied.FadeAfterSeconds);
        foreach (var view in _views.Values.ToList())
        {
            if (view.IsFading || now - view.LastUpdatedUtc < fadeAfter) continue;
            view.FadeOut(() =>
            {
                if (_views.TryGetValue(view.Id, out var current) && ReferenceEquals(current, view) && view.IsFading)
                {
                    _views.Remove(view.Id);
                    _stack.Children.Remove(view);
                }
            });
        }
        RescheduleFade();
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    // ------------------------------------------------------------------ line view

    private sealed class SubtitleLineView : Border
    {
        private static readonly Brush OriginalFill = Frozen(new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)));
        private static readonly Brush LowConfidenceFill = Frozen(new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xEE)));
        private static readonly Brush OutlineBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xF0, 0x00, 0x00, 0x00)));

        private readonly OutlinedTextBlock _original;
        private readonly OutlinedTextBlock _translation;
        private bool _showOriginal;

        public SubtitleLineView(long id)
        {
            Id = id;
            CornerRadius = new CornerRadius(10);
            Margin = new Thickness(0, 3, 0, 3);
            _original = new OutlinedTextBlock { Fill = OriginalFill, Stroke = OutlineBrush, ShadowOpacity = 0.4, FontWeight = FontWeights.Medium };
            _translation = new OutlinedTextBlock { Fill = Brushes.White, Stroke = OutlineBrush, ShadowOpacity = 0.55, FontWeight = FontWeights.SemiBold };
            var panel = new StackPanel();
            panel.Children.Add(_original);
            panel.Children.Add(_translation);
            Child = panel;
            CacheMode = new BitmapCache { EnableClearType = false, SnapsToDevicePixels = true };
        }

        public long Id { get; }
        public DateTime LastUpdatedUtc { get; private set; } = DateTime.UtcNow;
        public bool IsFading { get; private set; }

        public void Apply(GamingSettings g, Brush backdrop, HorizontalAlignment alignment)
        {
            _showOriginal = g.ShowOriginal;
            Background = backdrop;
            bool hasBackdrop = !ReferenceEquals(backdrop, Brushes.Transparent);
            Padding = hasBackdrop ? new Thickness(g.FontSize * 0.55, g.FontSize * 0.12, g.FontSize * 0.55, g.FontSize * 0.18) : new Thickness(0);
            HorizontalAlignment = alignment;
            var textAlignment = alignment switch
            {
                HorizontalAlignment.Left => TextAlignment.Left,
                HorizontalAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Center,
            };
            _translation.FontSize = g.FontSize;
            _translation.StrokeThickness = Math.Max(2.5, Math.Round(g.FontSize * 0.17, 1));
            _translation.TextAlignment = textAlignment;
            _translation.HorizontalAlignment = alignment;
            _original.FontSize = Math.Max(11, Math.Round(g.FontSize * 0.66, 1));
            _original.StrokeThickness = Math.Max(2, Math.Round(g.FontSize * 0.12, 1));
            _original.TextAlignment = textAlignment;
            _original.HorizontalAlignment = alignment;
            UpdateOriginalVisibility();
        }

        public void Update(TranscriptLine line)
        {
            bool hasTranslation = !string.IsNullOrWhiteSpace(line.Translation);
            string main = hasTranslation ? line.Translation!.Trim() : line.Original.Trim();
            string original = hasTranslation ? line.Original.Trim() : string.Empty;

            if (_translation.Text != main) _translation.Text = main;
            if (_original.Text != original) _original.Text = original;
            var fill = line.IsLowConfidence ? LowConfidenceFill : Brushes.White;
            if (!ReferenceEquals(_translation.Fill, fill)) _translation.Fill = fill;
            var style = line.IsLowConfidence ? FontStyles.Italic : FontStyles.Normal;
            if (_translation.FontStyle != style) _translation.FontStyle = style;
            UpdateOriginalVisibility();

            LastUpdatedUtc = DateTime.UtcNow;
            if (IsFading)
            {
                IsFading = false;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
            }
        }

        private void UpdateOriginalVisibility()
        {
            var visibility = _showOriginal && !string.IsNullOrEmpty(_original.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_original.Visibility != visibility) _original.Visibility = visibility;
        }

        public void AnimateIn()
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
            Opacity = 1;
        }

        public void FadeOut(Action completed)
        {
            IsFading = true;
            var animation = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(650))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            };
            animation.Completed += (_, _) => completed();
            BeginAnimation(OpacityProperty, animation);
        }
    }
}
