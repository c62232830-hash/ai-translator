using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Translator.App.Services;

public enum BackdropKind { None = 1, Mica = 2, Acrylic = 3, MicaAlt = 4 }

/// <summary>Windows 11 DWM effects: dark title area, rounded corners and Mica/Acrylic system backdrop.
/// On Windows 10 (or when DWM refuses) returns false so the caller can use a solid gradient.</summary>
public static class WindowEffects
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>With the frame extended into the client area DWM paints its own caption buttons behind our translucent
    /// title bar. Removing WS_SYSMENU hides them (we draw our own buttons; Alt+F4 is handled by the window).</summary>
    public static void HideSystemCaptionButtons(Window window)
    {
        const int GWL_STYLE = -16;
        const long WS_SYSMENU = 0x00080000;
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style & ~WS_SYSMENU));
    }

    public static bool IsWindows11OrNewer => Environment.OSVersion.Version.Build >= 22000;
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    public static void ApplyDarkChrome(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        int on = 1;
        if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
        if (IsWindows11OrNewer)
        {
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            int border = 0x00302C2C; // COLORREF 0x00BBGGRR: subtle dark border
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
    }

    /// <summary>Applies the backdrop; the window must have a transparent background for it to show through.</summary>
    public static bool TryApplyBackdrop(Window window, BackdropKind kind)
    {
        try
        {
            if (!SupportsSystemBackdrop) return false;
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            var src = HwndSource.FromHwnd(hwnd);
            if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            int value = (int)kind;
            return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref value, sizeof(int)) == 0;
        }
        catch (Exception ex)
        {
            Log.Warn("System backdrop not available", ex);
            return false;
        }
    }
}
