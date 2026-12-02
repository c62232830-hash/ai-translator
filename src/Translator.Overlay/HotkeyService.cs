using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Translator.Overlay;

/// <summary>
/// System-wide hotkeys via RegisterHotKey on a message-only window. Only the exact combination is taken,
/// keyboard input is never hooked. Must be created on the WPF UI thread; callbacks run on that thread.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private sealed record Registration(int Id, ModifierKeys Modifiers, Key Key, Action Callback);

    private readonly HwndSource _source;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, Registration> _byName = new(StringComparer.OrdinalIgnoreCase);
    private int _nextId = 0x2000;
    private bool _disposed;

    public HotkeyService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        var parameters = new HwndSourceParameters("Translator.HotkeySink")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public bool Register(string name, string gesture, Action callback, out string? error)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!TryParse(gesture, out var modifiers, out var key))
        {
            error = "Некорректное сочетание клавиш";
            return false;
        }
        if (modifiers == ModifierKeys.None && !(key >= Key.F13 && key <= Key.F24))
        {
            error = "Добавьте модификатор (Ctrl, Alt, Shift или Win)";
            return false;
        }

        _byName.TryGetValue(name, out var existing);
        if (existing is not null && existing.Modifiers == modifiers && existing.Key == key)
        {
            _byName[name] = existing with { Callback = callback };
            error = null;
            return true;
        }

        foreach (var (otherName, reg) in _byName)
        {
            if (!string.Equals(otherName, name, StringComparison.OrdinalIgnoreCase) && reg.Modifiers == modifiers && reg.Key == key)
            {
                error = "Сочетание уже назначено на другое действие";
                return false;
            }
        }

        int id = _nextId++;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, (uint)modifiers | NativeMethods.MOD_NOREPEAT, vk))
        {
            int code = Marshal.GetLastWin32Error();
            error = code == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED || code == 0
                ? "Сочетание уже используется другой программой"
                : $"Не удалось зарегистрировать сочетание (код {code})";
            return false;
        }

        if (existing is not null) NativeMethods.UnregisterHotKey(_source.Handle, existing.Id);
        _byName[name] = new Registration(id, modifiers, key, callback);
        error = null;
        return true;
    }

    public void Unregister(string name)
    {
        if (_disposed) return;
        if (_byName.Remove(name, out var reg))
            NativeMethods.UnregisterHotKey(_source.Handle, reg.Id);
    }

    public void UnregisterAll()
    {
        if (_disposed) return;
        foreach (var reg in _byName.Values)
            NativeMethods.UnregisterHotKey(_source.Handle, reg.Id);
        _byName.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_HOTKEY) return IntPtr.Zero;
        int id = wParam.ToInt32();
        foreach (var reg in _byName.Values)
        {
            if (reg.Id != id) continue;
            var callback = reg.Callback;
            _dispatcher.BeginInvoke(callback);
            handled = true;
            break;
        }
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- parsing / formatting

    private static readonly Dictionary<string, Key> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = Key.Space, ["Пробел"] = Key.Space,
        ["Enter"] = Key.Enter, ["Return"] = Key.Enter,
        ["Tab"] = Key.Tab,
        ["Esc"] = Key.Escape, ["Escape"] = Key.Escape,
        ["Backspace"] = Key.Back, ["Back"] = Key.Back,
        ["Del"] = Key.Delete, ["Delete"] = Key.Delete,
        ["Ins"] = Key.Insert, ["Insert"] = Key.Insert,
        ["Home"] = Key.Home, ["End"] = Key.End,
        ["PgUp"] = Key.PageUp, ["PageUp"] = Key.PageUp,
        ["PgDn"] = Key.PageDown, ["PageDown"] = Key.PageDown,
        ["Up"] = Key.Up, ["Down"] = Key.Down, ["Left"] = Key.Left, ["Right"] = Key.Right,
        ["Pause"] = Key.Pause, ["Break"] = Key.Pause,
        ["PrintScreen"] = Key.PrintScreen, ["PrtSc"] = Key.PrintScreen,
        ["ScrollLock"] = Key.Scroll,
        ["Plus"] = Key.OemPlus, ["="] = Key.OemPlus,
        ["Minus"] = Key.OemMinus, ["-"] = Key.OemMinus,
        ["`"] = Key.OemTilde, ["~"] = Key.OemTilde, ["Tilde"] = Key.OemTilde,
        ["["] = Key.OemOpenBrackets, ["]"] = Key.OemCloseBrackets,
        [";"] = Key.OemSemicolon, ["'"] = Key.OemQuotes,
        [","] = Key.OemComma, ["."] = Key.OemPeriod,
        ["/"] = Key.OemQuestion, ["\\"] = Key.OemBackslash,
        ["Num*"] = Key.Multiply, ["Num+"] = Key.Add, ["Num-"] = Key.Subtract,
        ["Num/"] = Key.Divide, ["Num."] = Key.Decimal,
    };

    private static readonly Dictionary<Key, string> KeyNames = new()
    {
        [Key.Space] = "Space", [Key.Enter] = "Enter", [Key.Tab] = "Tab", [Key.Escape] = "Esc",
        [Key.Back] = "Backspace", [Key.Delete] = "Delete", [Key.Insert] = "Insert",
        [Key.Home] = "Home", [Key.End] = "End", [Key.PageUp] = "PageUp", [Key.PageDown] = "PageDown",
        [Key.Up] = "Up", [Key.Down] = "Down", [Key.Left] = "Left", [Key.Right] = "Right",
        [Key.Pause] = "Pause", [Key.PrintScreen] = "PrintScreen", [Key.Scroll] = "ScrollLock",
        [Key.OemPlus] = "Plus", [Key.OemMinus] = "Minus", [Key.OemTilde] = "`",
        [Key.OemOpenBrackets] = "[", [Key.OemCloseBrackets] = "]", [Key.OemSemicolon] = ";",
        [Key.OemQuotes] = "'", [Key.OemComma] = ",", [Key.OemPeriod] = ".", [Key.OemQuestion] = "/",
        [Key.OemBackslash] = "\\", [Key.Oem5] = "\\",
        [Key.Multiply] = "Num*", [Key.Add] = "Num+", [Key.Subtract] = "Num-", [Key.Divide] = "Num/", [Key.Decimal] = "Num.",
    };

    public static bool TryParse(string gesture, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(gesture)) return false;

        // "Ctrl++" means Ctrl + '+': protect a trailing literal plus before splitting.
        string text = gesture.Trim();
        string? trailingKey = null;
        if (text.EndsWith("++", StringComparison.Ordinal)) { trailingKey = "Plus"; text = text[..^2]; }

        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (trailingKey is not null) parts.Add(trailingKey);
        if (parts.Count == 0) return false;

        for (int i = 0; i < parts.Count - 1; i++)
        {
            var m = ParseModifier(parts[i]);
            if (m == ModifierKeys.None || (modifiers & m) != 0) return false;
            modifiers |= m;
        }

        if (!TryParseKey(parts[^1], out key)) return false;
        return !IsModifierKey(key) && key != Key.None;
    }

    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(5);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

        if (key == Key.None || IsModifierKey(key))
            return parts.Count == 0 ? string.Empty : string.Join("+", parts) + "+";

        parts.Add(KeyToString(key));
        return string.Join("+", parts);
    }

    private static ModifierKeys ParseModifier(string token) => token.ToLowerInvariant() switch
    {
        "ctrl" or "control" or "ctl" => ModifierKeys.Control,
        "alt" => ModifierKeys.Alt,
        "shift" => ModifierKeys.Shift,
        "win" or "windows" or "meta" or "super" => ModifierKeys.Windows,
        _ => ModifierKeys.None,
    };

    private static bool TryParseKey(string token, out Key key)
    {
        key = Key.None;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') { key = Key.A + (c - 'A'); return true; }
            if (c is >= '0' and <= '9') { key = Key.D0 + (c - '0'); return true; }
        }
        if (NamedKeys.TryGetValue(token, out key)) return true;

        if (token.Length >= 2 && (token[0] == 'F' || token[0] == 'f') && int.TryParse(token.AsSpan(1), out int f) && f is >= 1 and <= 24)
        {
            key = Key.F1 + (f - 1);
            return true;
        }
        if (token.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && token.Length == 4 && char.IsDigit(token[3]))
        {
            key = Key.NumPad0 + (token[3] - '0');
            return true;
        }
        if (Enum.TryParse(token, ignoreCase: true, out Key parsed) && !int.TryParse(token, out _))
        {
            key = parsed;
            return true;
        }
        return false;
    }

    private static string KeyToString(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Num" + (key - Key.NumPad0);
        if (key is >= Key.F1 and <= Key.F24) return "F" + (key - Key.F1 + 1);
        return KeyNames.TryGetValue(key, out var name) ? name : key.ToString();
    }

    private static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    public void Dispose()
    {
        if (_disposed) return;
        UnregisterAll();
        _disposed = true;
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
