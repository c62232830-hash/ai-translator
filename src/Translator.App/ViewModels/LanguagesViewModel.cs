using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

/// <summary>Shared source/target language selection (Home and Settings bind to the same instance).</summary>
public sealed partial class LanguagesViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly SettingsSaver _saver;
    private bool _loading;

    public LanguagesViewModel(ISettingsService settings, SettingsSaver saver)
    {
        _settings = settings;
        _saver = saver;
        Reload();
    }

    public IReadOnlyList<LanguageInfo> SourceLanguages => Languages.SourceLanguages;
    public IReadOnlyList<LanguageInfo> TargetLanguages => Languages.All;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SwapCommand))] [NotifyPropertyChangedFor(nameof(PairText))]
    private LanguageInfo? _source;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SwapCommand))] [NotifyPropertyChangedFor(nameof(PairText))]
    private LanguageInfo? _target;

    public string PairText => $"{Source?.Name ?? "—"} → {Target?.Name ?? "—"}";

    public void Reload()
    {
        _loading = true;
        try
        {
            var g = _settings.Current.General;
            Source = Languages.Find(g.SourceLanguage) ?? Languages.Auto;
            Target = Languages.Find(g.TargetLanguage) ?? Languages.All.First(l => l.Code == "ru");
        }
        finally { _loading = false; }
    }

    private bool CanSwap() => Source != null && Target != null && Source.Code != "auto";

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap()
    {
        if (!CanSwap()) return;
        var s = Source!;
        var t = Target!;
        _loading = true;
        try
        {
            Source = t;
            Target = s;
        }
        finally { _loading = false; }
        _settings.Current.General.SourceLanguage = t.Code;
        _settings.Current.General.TargetLanguage = s.Code;
        _saver.Schedule(SettingsImpact.Pipeline | SettingsImpact.Overlay);
    }

    partial void OnSourceChanged(LanguageInfo? value)
    {
        if (_loading || value == null) return;
        _settings.Current.General.SourceLanguage = value.Code;
        _saver.Schedule(SettingsImpact.Pipeline);
    }

    partial void OnTargetChanged(LanguageInfo? value)
    {
        if (_loading || value == null) return;
        _settings.Current.General.TargetLanguage = value.Code;
        _saver.Schedule(SettingsImpact.Overlay);
    }
}
