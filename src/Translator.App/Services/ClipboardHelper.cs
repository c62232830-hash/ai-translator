using System.Runtime.InteropServices;
using System.Windows;

namespace Translator.App.Services;

/// <summary>Clipboard access with retries: the clipboard is frequently locked by other processes (CLIPBRD_E_CANT_OPEN).</summary>
public static class ClipboardHelper
{
    public static async Task<bool> TrySetTextAsync(string? text, int attempts = 8)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                // SetDataObject with copy=true keeps the data after the app exits; it does its own short retry too.
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (COMException ex) when (i < attempts - 1)
            {
                Log.Warn($"Clipboard busy (attempt {i + 1}): 0x{ex.HResult:X8}");
            }
            catch (ExternalException) when (i < attempts - 1) { }
            catch (Exception ex)
            {
                Log.Error("Clipboard write failed", ex);
                return false;
            }
            await Task.Delay(40 + i * 40);
        }
        return false;
    }
}
