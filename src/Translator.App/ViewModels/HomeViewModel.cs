using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Pipeline;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.App.ViewModels;

public sealed partial class HomeViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ITranslationService _translation;
    private readonly NavigationService _nav;
    private readonly RecognitionInfo _recognition;

    public HomeViewModel(SessionViewModel session, LanguagesViewModel languages, AudioDevicesViewModel audio,
        ISettingsService settings, ITranslationService translation, NavigationService nav, OverlayController overlay, RecognitionInfo recognition)
    {
        Session = session;
        Languages = languages;
        Audio = audio;
        Overlay = overlay;
        _settings = settings;
        _translation = translation;
        _nav = nav;
        _recognition = recognition;
        Session.PropertyChanged += OnSessionChanged;
        Session.Models.Changed += (_, _) => RaiseCards();
        _settings.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(RaiseCards);
    }

    public SessionViewModel Session { get; }
    public LanguagesViewModel Languages { get; }
    public AudioDevicesViewModel Audio { get; }
    public OverlayController Overlay { get; }

    // ---- status cards ----
    public string CaptureTitle => Session.IsRunning ? (Session.IsSpeech ? "Идёт речь" : "Слушаю") : "Не активен";
    public string CaptureDetail => Audio.ActiveDeviceText;
    public bool CaptureActive => Session.IsRunning && !Session.IsBusy;

    public string RecognitionTitle => Session.Backend ?? (_settings.Current.Recognition.UseGpu ? "GPU · авто" : "CPU");
    public string RecognitionDetail => !Session.Models.IsActiveInstalled
        ? $"Модель «{Session.Models.ActiveModelName}» не загружена"
        : _recognition.GpuFallbackReason is { Length: > 0 } why ? $"{Session.Models.ActiveModelName} · {why}"
        : _recognition.GpuDevice is { Length: > 0 } gpu && Session.Backend is not null and not "CPU" ? $"{Session.Models.ActiveModelName} · {gpu}"
        : $"Whisper · {Session.Models.ActiveModelName}";
    public bool RecognitionReady => Session.Models.IsActiveInstalled;

    public string ProviderName
    {
        get
        {
            var id = _settings.Current.Translation.ProviderId;
            return _translation.Providers.FirstOrDefault(p => p.Id == id)?.DisplayName ?? id;
        }
    }
    public string TranslationDetail => Session.LastTranslationError != null
        ? "Ошибка: " + Session.LastTranslationError
        : Languages.PairText;
    public bool TranslationOk => Session.LastTranslationError == null;

    public string LastTimeText => Session.LastTime is { } t ? t.ToString("HH:mm:ss") : "";

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionViewModel.State):
            case nameof(SessionViewModel.IsSpeech):
            case nameof(SessionViewModel.Backend):
            case nameof(SessionViewModel.LastTranslationError):
            case nameof(SessionViewModel.LastTime):
                RaiseCards();
                break;
        }
    }

    private void RaiseCards()
    {
        OnPropertyChanged(nameof(CaptureTitle));
        OnPropertyChanged(nameof(CaptureDetail));
        OnPropertyChanged(nameof(CaptureActive));
        OnPropertyChanged(nameof(RecognitionTitle));
        OnPropertyChanged(nameof(RecognitionDetail));
        OnPropertyChanged(nameof(RecognitionReady));
        OnPropertyChanged(nameof(ProviderName));
        OnPropertyChanged(nameof(TranslationDetail));
        OnPropertyChanged(nameof(TranslationOk));
        OnPropertyChanged(nameof(LastTimeText));
    }

    public void OnNavigatedTo()
    {
        Languages.Reload();
        Session.Models.Refresh();
        RaiseCards();
    }

    [RelayCommand]
    private void OpenModels() => _nav.Navigate(PageKey.Settings, "models");

    [RelayCommand]
    private void OpenTranslationSettings() => _nav.Navigate(PageKey.Settings, "translation");

    [RelayCommand]
    private void OpenAudioSettings() => _nav.Navigate(PageKey.Settings, "audio");

    [RelayCommand]
    private void OpenTranscript() => _nav.Navigate(PageKey.Transcript);

    [RelayCommand]
    private void ToggleOverlay() => Overlay.Toggle();
}
