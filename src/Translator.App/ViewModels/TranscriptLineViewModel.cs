using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core;
using Translator.Core.Audio;
using Translator.Core.Pipeline;

namespace Translator.App.ViewModels;

/// <summary>Mutable UI wrapper for one transcript line; partial and final results with the same Id update the same instance.</summary>
public sealed partial class TranscriptLineViewModel : ObservableObject
{
    private readonly ToastService _toast;

    public TranscriptLineViewModel(TranscriptLine line, ToastService toast)
    {
        _toast = toast;
        Id = line.Id;
        Update(line);
    }

    public long Id { get; }

    [ObservableProperty] private string _original = "";
    [ObservableProperty] private string? _translation;
    [ObservableProperty] private bool _isFinal;
    [ObservableProperty] private bool _isTranslating;
    [ObservableProperty] private bool _isLowConfidence;
    [ObservableProperty] private string? _translationError;
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private DateTime _timestamp;
    [ObservableProperty] private string _languagePair = "";
    [ObservableProperty] private bool _isMicrophone;
    [ObservableProperty] private float _confidence;

    public string TimeText => Timestamp.ToString("HH:mm:ss");
    public string DisplayTranslation =>
        !string.IsNullOrWhiteSpace(Translation) ? Translation!
        : IsTranslating ? "Перевод…"
        : TranslationError != null ? "Не удалось перевести"
        : IsFinal ? "" : "…";
    public bool HasTranslationError => TranslationError != null && string.IsNullOrWhiteSpace(Translation);

    public void Update(TranscriptLine line)
    {
        Original = line.Original;
        Translation = line.Translation;
        IsFinal = line.IsFinal;
        IsTranslating = line.IsTranslating;
        IsLowConfidence = line.IsLowConfidence;
        TranslationError = line.TranslationError;
        Timestamp = line.TimestampUtc.ToLocalTime();
        IsMicrophone = line.Source == AudioDeviceKind.Microphone;
        Confidence = line.Confidence;
        LanguagePair = $"{Languages.DisplayName(line.SourceLanguage)} → {Languages.DisplayName(line.TargetLanguage)}";
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(DisplayTranslation));
        OnPropertyChanged(nameof(HasTranslationError));
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        var text = string.IsNullOrWhiteSpace(Translation) ? Original : $"{Translation}";
        if (await ClipboardHelper.TrySetTextAsync(text)) _toast.Success("Скопировано в буфер обмена");
        else _toast.Error("Буфер обмена занят другим приложением");
    }

    [RelayCommand]
    private async Task CopyOriginalAsync()
    {
        if (await ClipboardHelper.TrySetTextAsync(Original)) _toast.Success("Оригинал скопирован");
        else _toast.Error("Буфер обмена занят другим приложением");
    }
}
