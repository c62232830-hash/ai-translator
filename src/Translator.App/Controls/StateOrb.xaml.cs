using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Translator.Core.Pipeline;

namespace Translator.App.Controls;

/// <summary>The big animated start/stop button of the home page. Each pipeline state has its own look and motion:
/// calm breathing (idle), spinner (loading), level-reactive pulsing rings (listening), rotating dashes
/// (recognizing / translating), red retry (error).</summary>
public partial class StateOrb : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(PipelineState), typeof(StateOrb), new PropertyMetadata(PipelineState.Idle, (d, _) => ((StateOrb)d).ApplyState()));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(StateOrb), new PropertyMetadata(0.0, (d, e) => ((StateOrb)d).ApplyLevel((double)e.NewValue)));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(StateOrb));

    private readonly List<Storyboard> _running = [];
    private PipelineState? _applied;

    public StateOrb()
    {
        InitializeComponent();
        Loaded += (_, _) => { _applied = null; ApplyState(); };
        Unloaded += (_, _) => StopAll();
    }

    public PipelineState State { get => (PipelineState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    private void Core_Click(object sender, RoutedEventArgs e)
    {
        if (Command?.CanExecute(null) == true) Command.Execute(null);
    }

    private void ApplyLevel(double level)
    {
        if (State is not (PipelineState.Listening or PipelineState.Recognizing or PipelineState.Translating)) level = 0;
        double s = 1 + Math.Clamp(level, 0, 1) * 0.28;
        LevelScale.ScaleX = s;
        LevelScale.ScaleY = s;
    }

    private void ApplyState()
    {
        if (!IsLoaded || _applied == State) return;
        _applied = State;
        StopAll();
        ApplyLevel(Level);

        Color white = Colors.White;
        switch (State)
        {
            case PipelineState.Idle:
                SetCore(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xC9, 0xC9, 0xD1), "", Color.FromRgb(0x11, 0x11, 0x14), Color.FromArgb(0x40, 255, 255, 255));
                SetGlow(Color.FromArgb(0x26, 255, 255, 255));
                SetRings(Color.FromArgb(0x2E, 255, 255, 255));
                Fade(DashRing, 0); Fade(Spinner, 0);
                Start(Breathe(Glow, 0.55, 1.0, 3.2));
                break;

            case PipelineState.Loading:
                SetCore(Color.FromRgb(0x2C, 0x2C, 0x33), Color.FromRgb(0x15, 0x15, 0x19), "", white, Color.FromArgb(0x55, 255, 255, 255));
                SetGlow(Color.FromArgb(0x22, 255, 255, 255));
                SetRings(Color.FromArgb(0x1A, 255, 255, 255));
                Fade(DashRing, 0); Fade(Spinner, 1);
                Rotate(SpinRot, 0.9);
                Rotate((RotateTransform)GlyphRotation(), 1.6);
                break;

            case PipelineState.Listening:
            case PipelineState.Recognizing:
            case PipelineState.Translating:
            {
                var accent = State == PipelineState.Translating ? Color.FromRgb(0x7D, 0xB4, 0xFF)
                           : State == PipelineState.Recognizing ? Color.FromRgb(0xE6, 0xE6, 0xEE)
                           : Color.FromRgb(0x4A, 0xDE, 0x80);
                SetCore(Color.FromRgb(0x26, 0x26, 0x2C), Color.FromRgb(0x0E, 0x0E, 0x11), "", white, Color.FromArgb(0x99, 255, 255, 255));
                SetGlow(Color.FromArgb(0x30, accent.R, accent.G, accent.B));
                SetRings(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
                Fade(Spinner, 0);
                Start(Pulse(Ring1, 0.0));
                Start(Pulse(Ring2, 0.45));
                Start(Pulse(Ring3, 0.9));
                if (State == PipelineState.Listening)
                {
                    Fade(DashRing, 0);
                }
                else
                {
                    DashRing.Stroke = new SolidColorBrush(Color.FromArgb(0xC0, accent.R, accent.G, accent.B));
                    Fade(DashRing, 1);
                    Rotate(DashRot, State == PipelineState.Translating ? 2.4 : 5);
                }
                break;
            }

            case PipelineState.Error:
                SetCore(Color.FromRgb(0x3D, 0x16, 0x18), Color.FromRgb(0x1C, 0x0A, 0x0B), "", Color.FromRgb(0xFF, 0xB4, 0xB4), Color.FromArgb(0xAA, 0xF8, 0x71, 0x71));
                SetGlow(Color.FromArgb(0x38, 0xF8, 0x71, 0x71));
                SetRings(Color.FromArgb(0x30, 0xF8, 0x71, 0x71));
                Fade(DashRing, 0); Fade(Spinner, 0);
                Start(Shake());
                break;
        }
    }

    private Transform GlyphRotation()
    {
        if (Glyph.RenderTransform is not RotateTransform rt)
        {
            Glyph.RenderTransformOrigin = new Point(0.5, 0.5);
            rt = new RotateTransform();
            Glyph.RenderTransform = rt;
        }
        return rt;
    }

    private void SetCore(Color top, Color bottom, string glyph, Color glyphColor, Color stroke)
    {
        Animate(CoreTop, top);
        Animate(CoreBottom, bottom);
        CoreFill.Stroke = new SolidColorBrush(stroke);
        Glyph.Text = glyph;
        Glyph.Foreground = new SolidColorBrush(glyphColor);
        if (Glyph.RenderTransform is RotateTransform rt)
        {
            rt.BeginAnimation(RotateTransform.AngleProperty, null);
            rt.Angle = 0;
        }
    }

    private void SetGlow(Color c) => Animate(GlowStop, c);

    private void SetRings(Color c)
    {
        foreach (var r in new[] { Ring1, Ring2, Ring3 })
        {
            r.Stroke = new SolidColorBrush(c);
            r.BeginAnimation(OpacityProperty, null);
            r.Opacity = 1;
            if (r.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleX = st.ScaleY = 1;
            }
        }
    }

    private static void Animate(GradientStop stop, Color to) =>
        stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase() });

    private static void Fade(UIElement e, double to) =>
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(250)));

    private void Start(Storyboard sb)
    {
        sb.Begin(this, true);
        _running.Add(sb);
    }

    private void StopAll()
    {
        foreach (var sb in _running)
        {
            try { sb.Stop(this); sb.Remove(this); } catch { /* already removed */ }
        }
        _running.Clear();
        foreach (var r in _rotations) { r.BeginAnimation(RotateTransform.AngleProperty, null); r.Angle = 0; }
        _rotations.Clear();
        Glow.Opacity = 1;
    }

    private readonly List<RotateTransform> _rotations = [];

    private void Rotate(RotateTransform target, double seconds)
    {
        target.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever });
        _rotations.Add(target);
    }

    private static Storyboard Breathe(UIElement target, double from, double to, double seconds)
    {
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds / 2)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, new PropertyPath(OpacityProperty));
        sb.Children.Add(a);
        return sb;
    }

    private static Storyboard Pulse(Ellipse ring, double delay)
    {
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
        var dur = TimeSpan.FromSeconds(1.8);
        var ease = new SineEase { EasingMode = EasingMode.EaseOut };
        foreach (var prop in new[] { "RenderTransform.ScaleX", "RenderTransform.ScaleY" })
        {
            var a = new DoubleAnimation(0.96, 1.14, dur) { EasingFunction = ease };
            Storyboard.SetTarget(a, ring);
            Storyboard.SetTargetProperty(a, new PropertyPath(prop));
            sb.Children.Add(a);
        }
        var o = new DoubleAnimation(1, 0.15, dur) { EasingFunction = ease };
        Storyboard.SetTarget(o, ring);
        Storyboard.SetTargetProperty(o, new PropertyPath(OpacityProperty));
        sb.Children.Add(o);
        return sb;
    }

    private Storyboard Shake()
    {
        if (Core.RenderTransform is not TranslateTransform)
            Core.RenderTransform = new TranslateTransform();
        var sb = new Storyboard();
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
        double[] xs = [0, -8, 7, -5, 4, -2, 0];
        for (int i = 0; i < xs.Length; i++)
            a.KeyFrames.Add(new LinearDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 60))));
        Storyboard.SetTarget(a, Core);
        Storyboard.SetTargetProperty(a, new PropertyPath("RenderTransform.X"));
        sb.Children.Add(a);
        return sb;
    }
}
