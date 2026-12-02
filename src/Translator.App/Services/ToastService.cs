using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Translator.App.Services;

public enum ToastKind { Info, Success, Warning, Error }

public sealed partial class ToastItem : ObservableObject
{
    public required string Message { get; init; }
    public string? Title { get; init; }
    public ToastKind Kind { get; init; }
    public string Glyph => Kind switch
    {
        ToastKind.Success => "",
        ToastKind.Warning => "",
        ToastKind.Error => "",
        _ => "",
    };

    [ObservableProperty] private bool _isClosing;
    internal Action<ToastItem>? CloseAction { get; set; }

    /// <summary>Optional inline action button (e.g. "Повторить").</summary>
    public string? ActionText { get; init; }
    internal Action? Action { get; init; }

    [RelayCommand]
    private void Close() => CloseAction?.Invoke(this);

    [RelayCommand]
    private void RunAction()
    {
        CloseAction?.Invoke(this);
        try { Action?.Invoke(); }
        catch (Exception ex) { Log.Error("Toast action failed", ex); }
    }
}

/// <summary>In-window snackbar notifications (bottom-center), safe to call from any thread.</summary>
public sealed class ToastService
{
    private const int MaxVisible = 4;
    public ObservableCollection<ToastItem> Items { get; } = [];

    public void Info(string message, string? title = null) => Show(message, ToastKind.Info, title);
    public void Success(string message, string? title = null) => Show(message, ToastKind.Success, title);
    public void Warning(string message, string? title = null) => Show(message, ToastKind.Warning, title);
    public void Error(string message, string? title = null) => Show(message, ToastKind.Error, title);

    public void Show(string message, ToastKind kind = ToastKind.Info, string? title = null) => Show(message, kind, title, null, null);

    /// <summary>Toast with an inline action button; stays visible longer so the user can react.</summary>
    public void Show(string message, ToastKind kind, string? title, string? actionText, Action? action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => Show(message, kind, title, actionText, action));
            return;
        }

        // Collapse identical consecutive toasts (e.g. repeated errors).
        if (Items.Count > 0 && Items[^1].Message == message && !Items[^1].IsClosing) return;

        bool hasAction = action != null && !string.IsNullOrEmpty(actionText);
        var item = new ToastItem { Message = message, Kind = kind, Title = title, ActionText = hasAction ? actionText : null, Action = hasAction ? action : null };
        item.CloseAction = Dismiss;
        Items.Add(item);
        while (Items.Count > MaxVisible) Items.RemoveAt(0);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(hasAction ? 10 : kind == ToastKind.Error ? 6 : 3.2) };
        timer.Tick += (_, _) => { timer.Stop(); Dismiss(item); };
        timer.Start();
    }

    private void Dismiss(ToastItem item)
    {
        if (item.IsClosing) return;
        item.IsClosing = true; // triggers fade-out animation
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        t.Tick += (_, _) => { t.Stop(); Items.Remove(item); };
        t.Start();
    }
}
