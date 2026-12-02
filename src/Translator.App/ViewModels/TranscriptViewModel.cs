using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;

namespace Translator.App.ViewModels;

public sealed partial class TranscriptViewModel : ObservableObject, IPageViewModel
{
    private readonly DialogService _dialogs;

    public TranscriptViewModel(SessionViewModel session, LanguagesViewModel languages, DialogService dialogs)
    {
        Session = session;
        Languages = languages;
        _dialogs = dialogs;
    }

    public SessionViewModel Session { get; }
    public LanguagesViewModel Languages { get; }

    [ObservableProperty] private bool _showOriginals = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OriginalFontSize))] private double _fontSize = 18;
    [ObservableProperty] private bool _isFollowing = true;

    public double OriginalFontSize => Math.Max(11, FontSize * 0.72);

    public void OnNavigatedTo() => Languages.Reload();

    [RelayCommand]
    private Task CopyAllAsync() => Session.CopyAllAsync(ShowOriginals);

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (Session.Lines.Count == 0) return;
        if (Session.Lines.Count > 20 &&
            !await _dialogs.ConfirmAsync("Очистить транскрипт?", $"Будет удалено строк: {Session.Lines.Count}. История переводов при этом сохранится.", "Очистить", danger: true))
            return;
        Session.ClearTranscript();
    }
}
