using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Translator.App.Services;

public sealed partial class ConfirmDialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public required string Title { get; init; }
    public required string Message { get; init; }
    public string ConfirmText { get; init; } = "OK";
    public string CancelText { get; init; } = "Отмена";
    public bool IsDanger { get; init; }
    public string Glyph { get; init; } = "";
    public Task<bool> Result => _tcs.Task;
    internal Action? Closed { get; set; }

    [RelayCommand]
    private void Confirm() { _tcs.TrySetResult(true); Closed?.Invoke(); }

    [RelayCommand]
    private void Cancel() { _tcs.TrySetResult(false); Closed?.Invoke(); }
}

/// <summary>Custom in-window modal dialogs (dim scrim + glass card) instead of gray MessageBoxes.</summary>
public sealed partial class DialogService : ObservableObject
{
    [ObservableProperty] private ConfirmDialogViewModel? _current;

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Отмена",
        bool danger = false, string? glyph = null)
    {
        Current?.CancelCommand.Execute(null);
        var vm = new ConfirmDialogViewModel
        {
            Title = title,
            Message = message,
            ConfirmText = confirmText,
            CancelText = cancelText,
            IsDanger = danger,
            Glyph = glyph ?? (danger ? "" : ""),
        };
        vm.Closed = () => { if (ReferenceEquals(Current, vm)) Current = null; };
        Current = vm;
        return vm.Result;
    }
}
