using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

/// <summary>First-run / missing-model dialog: download the recommended Whisper model with progress, cancel, retry, verify.</summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly SessionViewModel _session;

    public OnboardingViewModel(ModelsViewModel models, ISettingsService settings, SessionViewModel session)
    {
        Models = models;
        _settings = settings;
        _session = session;
        Models.Changed += (_, _) => Raise();
    }

    public ModelsViewModel Models { get; }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _showAllModels;

    /// <summary>The model the dialog focuses on: the selected one if it exists in the catalog, else the recommended one.</summary>
    public ModelItemViewModel? Primary => Models.ActiveModel ?? Models.RecommendedModel;
    public bool IsReady => Models.IsActiveInstalled;
    public string Headline => IsReady ? "Всё готово!" : "Загрузите модель распознавания";
    public string Subtitle => IsReady
        ? "Модель установлена и проверена. Можно начинать перевод."
        : "Распознавание речи работает полностью локально на вашем компьютере. Для этого нужна модель Whisper — она скачивается один раз.";

    public void Open()
    {
        Models.Refresh();
        ShowAllModels = false;
        Raise();
        IsOpen = true;
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(Primary));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Subtitle));
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        if (!_settings.Current.General.FirstRunCompleted)
        {
            _settings.Current.General.FirstRunCompleted = true;
            try { _settings.Save(); } catch { /* logged by caller paths */ }
        }
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        Close();
        await _session.StartAsync();
    }

    [RelayCommand]
    private void ToggleAll() => ShowAllModels = !ShowAllModels;
}
