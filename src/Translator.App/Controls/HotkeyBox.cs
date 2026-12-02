using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Translator.Overlay;

namespace Translator.App.Controls;

/// <summary>Click, then press a key combination. Esc cancels, Backspace/Delete clears.
/// Raises RecordingStarted/RecordingEnded so global hotkeys can be suspended while recording.</summary>
public sealed class HotkeyBox : Control
{
    static HotkeyBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HotkeyBox), new FrameworkPropertyMetadata(typeof(HotkeyBox)));
        FocusableProperty.OverrideMetadata(typeof(HotkeyBox), new FrameworkPropertyMetadata(true));
    }

    public static readonly DependencyProperty GestureProperty = DependencyProperty.Register(
        nameof(Gesture), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).UpdateDisplay()));

    private static readonly DependencyPropertyKey IsRecordingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsRecording), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(false));
    public static readonly DependencyProperty IsRecordingProperty = IsRecordingKey.DependencyProperty;

    private static readonly DependencyPropertyKey DisplayTextKey = DependencyProperty.RegisterReadOnly(
        nameof(DisplayText), typeof(string), typeof(HotkeyBox), new PropertyMetadata("Не назначено"));
    public static readonly DependencyProperty DisplayTextProperty = DisplayTextKey.DependencyProperty;

    public static readonly RoutedEvent RecordingStartedEvent = EventManager.RegisterRoutedEvent(
        nameof(RecordingStarted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HotkeyBox));
    public static readonly RoutedEvent RecordingEndedEvent = EventManager.RegisterRoutedEvent(
        nameof(RecordingEnded), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HotkeyBox));

    public string Gesture { get => (string)GetValue(GestureProperty); set => SetValue(GestureProperty, value); }
    public bool IsRecording => (bool)GetValue(IsRecordingProperty);
    public string DisplayText => (string)GetValue(DisplayTextProperty);

    public event RoutedEventHandler RecordingStarted { add => AddHandler(RecordingStartedEvent, value); remove => RemoveHandler(RecordingStartedEvent, value); }
    public event RoutedEventHandler RecordingEnded { add => AddHandler(RecordingEndedEvent, value); remove => RemoveHandler(RecordingEndedEvent, value); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsRecording) { Focus(); BeginRecording(); }
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (Mouse.LeftButton == MouseButtonState.Pressed) BeginRecording();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        EndRecording();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsRecording)
        {
            if (e.Key is Key.Enter or Key.Space) { BeginRecording(); e.Handled = true; }
            return;
        }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (key == Key.Escape && mods == ModifierKeys.None) { EndRecording(); return; }
        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None)
        {
            Gesture = "";
            EndRecording();
            return;
        }
        if (IsModifier(key))
        {
            SetValue(DisplayTextKey, mods == ModifierKeys.None ? "Нажмите сочетание…" : ModifiersText(mods) + "+…");
            return;
        }
        if (mods == ModifierKeys.None && !(key >= Key.F13 && key <= Key.F24))
        {
            SetValue(DisplayTextKey, "Нужен Ctrl, Alt, Shift или Win");
            return;
        }
        Gesture = HotkeyService.Format(mods, key);
        EndRecording();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Swallow Tab/Alt so they are recorded instead of moving focus / opening menus.
        if (IsRecording && (e.Key == Key.Tab || e.Key == Key.System))
        {
            OnKeyDown(e);
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private static string ModifiersText(ModifierKeys m)
    {
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return string.Join("+", parts);
    }

    private static bool IsModifier(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private void BeginRecording()
    {
        if (IsRecording) return;
        SetValue(IsRecordingKey, true);
        SetValue(DisplayTextKey, "Нажмите сочетание…");
        RaiseEvent(new RoutedEventArgs(RecordingStartedEvent, this));
    }

    private void EndRecording()
    {
        if (!IsRecording) return;
        SetValue(IsRecordingKey, false);
        UpdateDisplay();
        RaiseEvent(new RoutedEventArgs(RecordingEndedEvent, this));
        if (IsKeyboardFocused) Keyboard.ClearFocus();
    }

    private void UpdateDisplay()
    {
        if (IsRecording) return;
        SetValue(DisplayTextKey, string.IsNullOrWhiteSpace(Gesture) ? "Не назначено" : Gesture);
    }
}
