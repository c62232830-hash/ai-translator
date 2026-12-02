using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.App.ViewModels;

public sealed partial class ProviderOption : ObservableObject
{
    private readonly Action<string> _onSelected;
    public ProviderOption(TranslationProviderInfo info, Action<string> onSelected) { Info = info; _onSelected = onSelected; }
    partial void OnIsSelectedChanged(bool value) { if (value) _onSelected(Id); }
    public TranslationProviderInfo Info { get; }
    public string Id => Info.Id;
    public string DisplayName => Info.DisplayName;
    public string Description => Info.Description;
    public string Badges => string.Join("  ·  ", new[]
    {
        Info.RequiresApiKey ? "нужен API-ключ" : "без ключа",
        Info.SupportsContext ? "учитывает контекст" : null,
    }.Where(s => s != null));
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class HotkeyItemViewModel : ObservableObject
{
    private readonly SettingsViewModel _owner;

    public HotkeyItemViewModel(HotkeyAction action, string gesture, SettingsViewModel owner)
    {
        Action = action;
        _gesture = gesture;
        _owner = owner;
    }

    public HotkeyAction Action { get; }
    public string Title => Action.Title;
    public string Description => Action.Description;

    [ObservableProperty] private string _gesture;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] private string? _error;
    public bool HasError => !string.IsNullOrEmpty(Error);

    partial void OnGestureChanged(string value) => _owner.OnHotkeyChanged(this);

    [RelayCommand]
    private void Clear() => Gesture = "";
}

public sealed partial class SettingsViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ITranslationService _translation;
    private readonly SettingsSaver _saver;
    private readonly ToastService _toast;
    private readonly HotkeyCoordinator _hotkeys;
    private readonly NavigationService _nav;
    private bool _loading;
    private CancellationTokenSource? _testCts;

    public SettingsViewModel(ISettingsService settings, ITranslationService translation, SettingsSaver saver, ToastService toast,
        LanguagesViewModel languages, AudioDevicesViewModel audio, ModelsViewModel models, OverlayController overlay,
        HotkeyCoordinator hotkeys, SessionViewModel session, NavigationService nav, RecognitionInfo recognition,
        UpdatesViewModel updates)
    {
        _settings = settings;
        Updates = updates;
        _translation = translation;
        _saver = saver;
        _toast = toast;
        _hotkeys = hotkeys;
        _nav = nav;
        Recognition = recognition;
        session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SessionViewModel.Backend)) RaiseGpu(); };
        Languages = languages;
        Audio = audio;
        Models = models;
        Overlay = overlay;
        Session = session;
        foreach (var p in translation.Providers) Providers.Add(new ProviderOption(p, id => ProviderId = id));
        foreach (var a in HotkeyCoordinator.Actions) Hotkeys.Add(new HotkeyItemViewModel(a, a.Get(settings.Current.Hotkeys), this));
        _hotkeys.Registered += (_, _) => RefreshHotkeyErrors();
        Load();
    }

    public LanguagesViewModel Languages { get; }
    public AudioDevicesViewModel Audio { get; }
    public ModelsViewModel Models { get; }
    public OverlayController Overlay { get; }
    public SessionViewModel Session { get; }
    public ObservableCollection<ProviderOption> Providers { get; } = [];
    public ObservableCollection<HotkeyItemViewModel> Hotkeys { get; } = [];

    /// <summary>The view scrolls to the named section when raised.</summary>
    public event EventHandler<string>? AnchorRequested;

    public void ScrollToAnchor(string anchor) => AnchorRequested?.Invoke(this, anchor);

    // ---------- translation ----------
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeepL), nameof(IsOpenAi), nameof(IsGemini), nameof(IsLibre), nameof(IsNone), nameof(SelectedProvider))]
    private string _providerId = "google";
    [ObservableProperty] private string _deepLApiKey = "";
    [ObservableProperty] private string _openAiBaseUrl = "";
    [ObservableProperty] private string _openAiApiKey = "";
    [ObservableProperty] private string _openAiModel = "";
    [ObservableProperty] private string _geminiApiKey = "";
    [ObservableProperty] private string _geminiModel = "";
    [ObservableProperty] private string _libreTranslateUrl = "";
    [ObservableProperty] private string _libreTranslateApiKey = "";
    [ObservableProperty] private double _contextSentences;
    [ObservableProperty] private bool _translatePartials;
    [ObservableProperty] private double _timeoutSeconds;
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool? _testOk;
    [ObservableProperty] private bool _isTesting;

    public bool IsDeepL => ProviderId == "deepl";
    public bool IsOpenAi => ProviderId == "openai";
    public bool IsGemini => ProviderId == "gemini";
    public IReadOnlyList<string> GeminiModels { get; } = ["gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-2.5-pro"];
    public bool IsLibre => ProviderId == "libretranslate";
    public bool IsNone => ProviderId == "none";
    public ProviderOption? SelectedProvider => Providers.FirstOrDefault(p => p.Id == ProviderId);

    // ---------- audio ----------
    [ObservableProperty] private double _microphoneGain;
    [ObservableProperty] private double _sensitivity;
    [ObservableProperty] private bool _noiseSuppression;
    [ObservableProperty] private double _endOfSpeechSilenceMs;
    [ObservableProperty] private double _maxSegmentSeconds;
    [ObservableProperty] private bool _showPartialResults;
    [ObservableProperty] private double _partialIntervalMs;

    // ---------- recognition ----------
    [ObservableProperty] private bool _useGpu;
    [ObservableProperty] private double _minConfidence;

    // ---------- overlay ----------
    [ObservableProperty] private double _overlayOpacity;
    [ObservableProperty] private double _overlayFontSize;
    [ObservableProperty] private bool _overlayShowOriginal;
    [ObservableProperty] private bool _overlayTopmost;
    [ObservableProperty] private double _overlayMaxLines;

    // ---------- general ----------
    [ObservableProperty] private bool _saveHistory;
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _showOverlayOnStart;

    public string SettingsDirectory => _settings.SettingsDirectory;

    public void OnNavigatedTo()
    {
        Load();
        Languages.Reload();
        Audio.Refresh();
        Models.Refresh();
        RefreshHotkeyErrors();
        if (_nav.PendingAnchor is { } a)
        {
            _nav.PendingAnchor = null;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => ScrollToAnchor(a),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    public void OnNavigatedFrom() => _saver.Flush();

    private void Load()
    {
        _loading = true;
        try
        {
            var s = _settings.Current;
            ProviderId = s.Translation.ProviderId;
            foreach (var p in Providers) p.IsSelected = p.Id == ProviderId;
            DeepLApiKey = s.Translation.DeepLApiKey;
            OpenAiBaseUrl = s.Translation.OpenAiBaseUrl;
            OpenAiApiKey = s.Translation.OpenAiApiKey;
            OpenAiModel = s.Translation.OpenAiModel;
            GeminiApiKey = s.Translation.GeminiApiKey;
            GeminiModel = s.Translation.GeminiModel;
            LibreTranslateUrl = s.Translation.LibreTranslateUrl;
            LibreTranslateApiKey = s.Translation.LibreTranslateApiKey;
            ContextSentences = s.Translation.ContextSentences;
            TranslatePartials = s.Translation.TranslatePartials;
            TimeoutSeconds = s.Translation.TimeoutSeconds;

            MicrophoneGain = s.Audio.MicrophoneGain;
            Sensitivity = s.Audio.Sensitivity;
            NoiseSuppression = s.Audio.NoiseSuppression;
            EndOfSpeechSilenceMs = s.Audio.EndOfSpeechSilenceMs;
            MaxSegmentSeconds = s.Audio.MaxSegmentMs / 1000.0;
            ShowPartialResults = s.Audio.ShowPartialResults;
            PartialIntervalMs = s.Audio.PartialIntervalMs;

            UseGpu = s.Recognition.UseGpu;
            MinConfidence = s.Recognition.MinConfidence;

            OverlayOpacity = s.Overlay.Opacity;
            OverlayFontSize = s.Overlay.FontSize;
            OverlayShowOriginal = s.Overlay.ShowOriginal;
            OverlayTopmost = s.Overlay.Topmost;
            OverlayMaxLines = s.Overlay.MaxLines;

            SaveHistory = s.General.SaveHistory;
            MinimizeToTrayOnClose = s.General.MinimizeToTrayOnClose;
            StartMinimizedToTray = s.General.StartMinimizedToTray;
            ShowOverlayOnStart = s.General.ShowOverlayOnStart;

            foreach (var h in Hotkeys) h.Gesture = h.Action.Get(s.Hotkeys);
            Updates?.Refresh();
        }
        finally { _loading = false; }
    }

    private void Apply(Action<AppSettings> apply, SettingsImpact impact = SettingsImpact.None)
    {
        if (_loading) return;
        apply(_settings.Current);
        _saver.Schedule(impact);
    }

    // translation
    [RelayCommand]
    private void SelectProvider(string? id)
    {
        if (string.IsNullOrEmpty(id)) return;
        ProviderId = id;
    }

    partial void OnProviderIdChanged(string value)
    {
        foreach (var p in Providers) p.IsSelected = p.Id == value;
        TestResult = null;
        TestOk = null;
        Apply(s => s.Translation.ProviderId = value);
    }
    partial void OnDeepLApiKeyChanged(string value) => Apply(s => s.Translation.DeepLApiKey = value.Trim());
    partial void OnOpenAiBaseUrlChanged(string value) => Apply(s => s.Translation.OpenAiBaseUrl = value.Trim());
    partial void OnOpenAiApiKeyChanged(string value) => Apply(s => s.Translation.OpenAiApiKey = value.Trim());
    partial void OnOpenAiModelChanged(string value) => Apply(s => s.Translation.OpenAiModel = value.Trim());
    partial void OnGeminiApiKeyChanged(string value) => Apply(s => s.Translation.GeminiApiKey = value.Trim());
    partial void OnGeminiModelChanged(string value) => Apply(s => s.Translation.GeminiModel = string.IsNullOrWhiteSpace(value) ? "gemini-2.5-flash" : value.Trim());

    [RelayCommand]
    private void OpenGeminiKeyPage()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open browser failed", ex); _toast.Error("Не удалось открыть браузер: " + ex.Message); }
    }
    partial void OnLibreTranslateUrlChanged(string value) => Apply(s => s.Translation.LibreTranslateUrl = value.Trim());
    partial void OnLibreTranslateApiKeyChanged(string value) => Apply(s => s.Translation.LibreTranslateApiKey = value.Trim());
    partial void OnContextSentencesChanged(double value) => Apply(s => s.Translation.ContextSentences = (int)Math.Round(value));
    partial void OnTranslatePartialsChanged(bool value) => Apply(s => s.Translation.TranslatePartials = value);
    partial void OnTimeoutSecondsChanged(double value) => Apply(s => s.Translation.TimeoutSeconds = (int)Math.Round(value));

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        _saver.Flush();
        _testCts?.Cancel();
        var cts = _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, TimeoutSeconds + 5)));
        IsTesting = true;
        TestResult = "Проверяем подключение…";
        TestOk = null;
        try
        {
            var (ok, message) = await Task.Run(() => _translation.TestProviderAsync(cts.Token));
            TestOk = ok;
            TestResult = message;
        }
        catch (OperationCanceledException)
        {
            TestOk = false;
            TestResult = "Превышено время ожидания ответа";
        }
        catch (Exception ex)
        {
            Log.Error("Provider test failed", ex);
            TestOk = false;
            TestResult = ex.Message;
        }
        finally { IsTesting = false; }
    }

    // audio
    partial void OnMicrophoneGainChanged(double value) => Apply(s => s.Audio.MicrophoneGain = (float)Math.Round(value, 2), SettingsImpact.Pipeline);
    partial void OnSensitivityChanged(double value) => Apply(s => s.Audio.Sensitivity = (float)Math.Round(value, 2), SettingsImpact.Pipeline);
    partial void OnNoiseSuppressionChanged(bool value) => Apply(s => s.Audio.NoiseSuppression = value, SettingsImpact.Pipeline);
    partial void OnEndOfSpeechSilenceMsChanged(double value) => Apply(s => s.Audio.EndOfSpeechSilenceMs = (int)(Math.Round(value / 50) * 50), SettingsImpact.Pipeline);
    partial void OnMaxSegmentSecondsChanged(double value) => Apply(s => s.Audio.MaxSegmentMs = (int)Math.Round(value) * 1000, SettingsImpact.Pipeline);
    partial void OnShowPartialResultsChanged(bool value) => Apply(s => s.Audio.ShowPartialResults = value, SettingsImpact.Pipeline);
    partial void OnPartialIntervalMsChanged(double value) => Apply(s => s.Audio.PartialIntervalMs = (int)(Math.Round(value / 100) * 100), SettingsImpact.Pipeline);

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        Audio.Refresh();
        if (!Session.IsRunning)
        {
            _toast.Info("Устройства обновлены. Захват начнётся при старте перевода.");
            return;
        }
        await Session.StopAsync();
        await Session.StartAsync();
        if (Session.IsRunning) _toast.Success("Аудио переподключено");
    }

    // recognition
    partial void OnUseGpuChanged(bool value)
    {
        Apply(s => s.Recognition.UseGpu = value, SettingsImpact.Pipeline);
        RaiseGpu();
    }

    public RecognitionInfo Recognition { get; }
    public bool GpuRestartRequired => UseGpu && !Recognition.GpuEnabledAtStartup;
    public bool CpuWarning => !UseGpu;
    public string GpuStatusText
    {
        get
        {
            if (!Recognition.IsLoaded) return "Модель ещё не загружена — бэкенд определится при старте";
            var dev = string.IsNullOrWhiteSpace(Recognition.GpuDevice) ? "" : $" · {Recognition.GpuDevice}";
            return $"Бэкенд: {Recognition.Backend}{dev}";
        }
    }
    public string? GpuFallbackReason => Recognition.GpuFallbackReason;

    private void RaiseGpu()
    {
        OnPropertyChanged(nameof(GpuRestartRequired));
        OnPropertyChanged(nameof(CpuWarning));
        OnPropertyChanged(nameof(GpuStatusText));
        OnPropertyChanged(nameof(GpuFallbackReason));
    }
    partial void OnMinConfidenceChanged(double value) => Apply(s => s.Recognition.MinConfidence = (float)Math.Round(value, 2));

    // overlay
    partial void OnOverlayOpacityChanged(double value) => Apply(s => s.Overlay.Opacity = Math.Round(value, 2), SettingsImpact.Overlay);
    partial void OnOverlayFontSizeChanged(double value) => Apply(s => s.Overlay.FontSize = Math.Round(value), SettingsImpact.Overlay);
    partial void OnOverlayShowOriginalChanged(bool value) => Apply(s => s.Overlay.ShowOriginal = value, SettingsImpact.Overlay);
    partial void OnOverlayTopmostChanged(bool value) => Apply(s => s.Overlay.Topmost = value, SettingsImpact.Overlay);
    partial void OnOverlayMaxLinesChanged(double value) => Apply(s => s.Overlay.MaxLines = (int)Math.Round(value), SettingsImpact.Overlay);

    [RelayCommand]
    private void ResetOverlayPosition()
    {
        Overlay.ResetPosition();
        _toast.Info("Позиция overlay сброшена");
    }

    [RelayCommand]
    private void ToggleOverlay() => Overlay.Toggle();

    // general
    partial void OnSaveHistoryChanged(bool value) => Apply(s => s.General.SaveHistory = value);
    partial void OnMinimizeToTrayOnCloseChanged(bool value) => Apply(s => s.General.MinimizeToTrayOnClose = value);
    partial void OnStartMinimizedToTrayChanged(bool value) => Apply(s => s.General.StartMinimizedToTray = value);
    partial void OnShowOverlayOnStartChanged(bool value) => Apply(s => s.General.ShowOverlayOnStart = value);

    /// <summary>Auto-update toggle (shared with the "О программе" page).</summary>
    public UpdatesViewModel Updates { get; }

    // hotkeys
    internal void OnHotkeyChanged(HotkeyItemViewModel item)
    {
        if (_loading) return;
        item.Error = null;
        var gesture = item.Gesture?.Trim() ?? "";
        var duplicate = Hotkeys.FirstOrDefault(h => !ReferenceEquals(h, item) && !string.IsNullOrEmpty(gesture) &&
                                                     string.Equals(h.Gesture, gesture, StringComparison.OrdinalIgnoreCase));
        if (duplicate != null)
        {
            item.Error = $"Уже используется для «{duplicate.Title}»";
            return; // do not save a conflicting combo
        }
        item.Action.Set(_settings.Current.Hotkeys, gesture);
        _saver.Schedule(SettingsImpact.Hotkeys);
        _saver.Flush();
    }

    private void RefreshHotkeyErrors()
    {
        foreach (var h in Hotkeys)
        {
            if (h.Error != null && h.Error.StartsWith("Уже используется для", StringComparison.Ordinal)) continue;
            h.Error = _hotkeys.Errors.GetValueOrDefault(h.Action.Name);
        }
    }

    public void SuspendHotkeys() => _hotkeys.Suspend();
    public void ResumeHotkeys() => _hotkeys.Resume();

    [RelayCommand]
    private void ResetHotkeys()
    {
        var d = new HotkeySettings();
        foreach (var h in Hotkeys) h.Error = null;
        _settings.Current.Hotkeys = d;
        _loading = true;
        try { foreach (var h in Hotkeys) h.Gesture = h.Action.Get(d); }
        finally { _loading = false; }
        _saver.Schedule(SettingsImpact.Hotkeys);
        _saver.Flush();
        _toast.Success("Горячие клавиши сброшены по умолчанию");
    }
}
