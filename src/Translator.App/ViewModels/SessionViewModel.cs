using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Audio;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

/// <summary>Shared live-session state: wraps ITranslationPipeline, marshals its background events to the UI thread,
/// keeps the transcript (upsert by line Id) and a throttled (~30 fps) audio level.</summary>
public sealed partial class SessionViewModel : ObservableObject
{
    private const int MaxLines = 1500;

    private readonly ITranslationPipeline _pipeline;
    private readonly ISettingsService _settings;
    private readonly ToastService _toast;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<long, TranscriptLineViewModel> _byId = [];
    private readonly DispatcherTimer _levelTimer;

    // Written from the audio thread, read by the UI timer.
    private float _pendingLevel;
    private volatile bool _pendingSpeech;
    private long _lastLevelTicks;
    private string? _lastWarning;
    private DateTime _lastWarningAt;

    public SessionViewModel(ITranslationPipeline pipeline, ISettingsService settings, ModelsViewModel models, ToastService toast)
    {
        _pipeline = pipeline;
        _settings = settings;
        Models = models;
        _toast = toast;
        _dispatcher = Application.Current.Dispatcher;

        _pipeline.LineUpdated += (_, line) => _dispatcher.BeginInvoke(() => OnLine(line));
        _pipeline.StatusChanged += (_, st) => _dispatcher.BeginInvoke(() => OnStatus(st));
        _pipeline.AudioLevel += OnAudioLevel;

        _levelTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _levelTimer.Tick += (_, _) => TickLevel();

        Models.Changed += (_, _) => { OnPropertyChanged(nameof(CanStart)); OnPropertyChanged(nameof(ModelMissing)); };
        State = _pipeline.State;
    }

    public ModelsViewModel Models { get; }
    public ObservableCollection<TranscriptLineViewModel> Lines { get; } = [];

    /// <summary>Raised on the UI thread when a new line was appended (for auto-scroll).</summary>
    public event EventHandler<TranscriptLineViewModel>? LineAdded;
    /// <summary>Raised when the UI must ask the user to download a model.</summary>
    public event EventHandler? OnboardingRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsBusy), nameof(IsError), nameof(StateText), nameof(CanStart), nameof(ToggleText))]
    private PipelineState _state;

    [ObservableProperty] private string _statusMessage = "Готов к работе";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsError))] private string? _errorMessage;
    [ObservableProperty] private string? _backend;
    [ObservableProperty] private double _level;
    [ObservableProperty] private double _peakLevel;
    [ObservableProperty] private bool _isSpeech;
    [ObservableProperty] private TranscriptLineViewModel? _currentLine;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasLastTranslation))] private string? _lastTranslation;
    [ObservableProperty] private string? _lastOriginal;
    [ObservableProperty] private DateTime? _lastTime;
    [ObservableProperty] private string? _lastTranslationError;
    [ObservableProperty] private int _finalCount;

    public bool IsRunning => State is PipelineState.Listening or PipelineState.Recognizing or PipelineState.Translating or PipelineState.Loading;
    public bool IsBusy => State == PipelineState.Loading;
    public bool IsError => State == PipelineState.Error;
    public bool HasLastTranslation => !string.IsNullOrWhiteSpace(LastTranslation);
    public bool ModelMissing => !Models.IsActiveInstalled;
    public bool CanStart => !IsBusy && (IsRunning || Models.IsActiveInstalled);
    public string ToggleText => IsRunning ? "Остановить" : "Начать перевод";

    public string StateText => State switch
    {
        PipelineState.Idle => "Ожидание",
        PipelineState.Loading => "Загрузка модели",
        PipelineState.Listening => "Прослушивание",
        PipelineState.Recognizing => "Распознавание",
        PipelineState.Translating => "Перевод",
        PipelineState.Error => "Ошибка",
        _ => State.ToString(),
    };

    public TranscriptLine? LastFinalLine => _pipeline.LastFinalLine;

    // ---------------- commands ----------------

    [RelayCommand]
    public async Task ToggleAsync()
    {
        if (IsRunning) await StopAsync();
        else await StartAsync();
    }

    [RelayCommand]
    public async Task StartAsync()
    {
        if (IsRunning) return;
        Models.Refresh();
        if (!Models.IsActiveInstalled)
        {
            StatusMessage = "Модель распознавания не загружена";
            OnboardingRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        ErrorMessage = null;
        try
        {
            State = PipelineState.Loading;
            StatusMessage = "Загрузка модели…";
            await Task.Run(() => _pipeline.StartAsync());
            State = _pipeline.State;
            if (IsRunning && State != PipelineState.Loading) StartLevel();
            if (State == PipelineState.Error) ErrorMessage ??= StatusMessage;
        }
        catch (Exception ex)
        {
            Log.Error("Pipeline start failed", ex);
            State = PipelineState.Error;
            ErrorMessage = ex.Message;
            StatusMessage = "Не удалось запустить";
            _toast.Error(ex.Message, "Ошибка запуска");
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        try
        {
            await Task.Run(() => _pipeline.StopAsync());
        }
        catch (Exception ex)
        {
            Log.Error("Pipeline stop failed", ex);
            _toast.Error(ex.Message, "Ошибка остановки");
        }
        State = _pipeline.State == PipelineState.Error ? PipelineState.Error : PipelineState.Idle;
        if (State == PipelineState.Idle) StatusMessage = "Остановлено";
        StopLevel();
    }

    [RelayCommand]
    private Task RetryAsync()
    {
        ErrorMessage = null;
        State = PipelineState.Idle;
        return StartAsync();
    }

    [RelayCommand]
    public void ClearTranscript()
    {
        Lines.Clear();
        _byId.Clear();
        CurrentLine = null;
        FinalCount = 0;
    }

    [RelayCommand]
    public async Task CopyLastAsync()
    {
        var text = LastTranslation ?? _pipeline.LastFinalLine?.Translation;
        if (string.IsNullOrWhiteSpace(text))
        {
            _toast.Info("Пока нечего копировать");
            return;
        }
        if (await ClipboardHelper.TrySetTextAsync(text)) _toast.Success("Последний перевод скопирован");
        else _toast.Error("Буфер обмена занят другим приложением");
    }

    public async Task CopyAllAsync(bool includeOriginals)
    {
        if (Lines.Count == 0) { _toast.Info("Транскрипт пуст"); return; }
        var sb = new StringBuilder();
        foreach (var l in Lines)
        {
            sb.Append('[').Append(l.TimeText).Append("] ");
            if (includeOriginals) sb.AppendLine(l.Original).Append("    ");
            sb.AppendLine(string.IsNullOrWhiteSpace(l.Translation) ? l.Original : l.Translation);
        }
        if (await ClipboardHelper.TrySetTextAsync(sb.ToString())) _toast.Success($"Скопировано строк: {Lines.Count}");
        else _toast.Error("Буфер обмена занят другим приложением");
    }

    // ---------------- pipeline events (UI thread) ----------------

    private void OnLine(TranscriptLine line)
    {
        if (line.IsRemoved)
        {
            if (_byId.Remove(line.Id, out var gone))
            {
                Lines.Remove(gone);
                if (ReferenceEquals(CurrentLine, gone)) CurrentLine = Lines.Count > 0 ? Lines[^1] : null;
            }
            return;
        }

        if (!line.IsFinal && !_settings.Current.Audio.ShowPartialResults && !_byId.ContainsKey(line.Id)) return;

        if (_byId.TryGetValue(line.Id, out var vm))
        {
            bool wasFinal = vm.IsFinal;
            vm.Update(line);
            if (line.IsFinal && !wasFinal) FinalCount++;
        }
        else
        {
            vm = new TranscriptLineViewModel(line, _toast);
            _byId[line.Id] = vm;
            Lines.Add(vm);
            if (line.IsFinal) FinalCount++;
            while (Lines.Count > MaxLines)
            {
                _byId.Remove(Lines[0].Id);
                Lines.RemoveAt(0);
            }
            LineAdded?.Invoke(this, vm);
        }

        if (!ReferenceEquals(CurrentLine, vm))
        {
            if (CurrentLine != null) CurrentLine.IsCurrent = false;
            vm.IsCurrent = true;
            CurrentLine = vm;
        }

        if (!string.IsNullOrWhiteSpace(line.Translation))
        {
            LastTranslation = line.Translation;
            LastOriginal = line.Original;
            LastTime = line.TimestampUtc.ToLocalTime();
            LastTranslationError = null;
        }
        else if (line.TranslationError != null && line.IsFinal)
        {
            LastTranslationError = line.TranslationError;
        }
    }

    private void OnStatus(PipelineStatus st)
    {
        var prev = State;
        State = st.State;
        if (!string.IsNullOrWhiteSpace(st.Message)) StatusMessage = st.Message;
        if (!string.IsNullOrWhiteSpace(st.RecognitionBackend)) Backend = st.RecognitionBackend;
        if (st.State == PipelineState.Error)
        {
            ErrorMessage = st.Error ?? st.Message;
            if (prev != PipelineState.Error) _toast.Error(ErrorMessage ?? "Неизвестная ошибка", "Ошибка");
            StopLevel();
        }
        else
        {
            ErrorMessage = null;
            // Recoverable problems (device lost, translation/recognition hiccups) arrive with Error set.
            if (!string.IsNullOrWhiteSpace(st.Error) &&
                (st.Message != _lastWarning || DateTime.UtcNow - _lastWarningAt > TimeSpan.FromSeconds(15)))
            {
                _lastWarning = st.Message;
                _lastWarningAt = DateTime.UtcNow;
                _toast.Warning(st.Message);
            }
        }

        if (IsRunning && st.State != PipelineState.Loading) StartLevel();
        if (st.State == PipelineState.Idle) StopLevel();
    }

    // ---------------- audio level throttling ----------------

    private void OnAudioLevel(object? sender, AudioLevelEventArgs e)
    {
        // Background thread: keep the max since the last UI tick; no dispatcher traffic here.
        float current = Volatile.Read(ref _pendingLevel);
        if (e.Level > current) Volatile.Write(ref _pendingLevel, e.Level);
        if (e.IsSpeech) _pendingSpeech = true;
        Interlocked.Exchange(ref _lastLevelTicks, DateTime.UtcNow.Ticks);
    }

    private void StartLevel()
    {
        if (!_levelTimer.IsEnabled) _levelTimer.Start();
    }

    private void StopLevel()
    {
        _levelTimer.Stop();
        Level = 0;
        PeakLevel = 0;
        IsSpeech = false;
    }

    private void TickLevel()
    {
        float target = Interlocked.Exchange(ref _pendingLevel, 0f);
        bool speech = _pendingSpeech;
        _pendingSpeech = false;

        // Perceptual curve: boost quiet input so the meter is lively.
        double t = Math.Clamp(Math.Sqrt(Math.Max(0, target)), 0, 1);
        // fast attack, smooth release
        Level = t > Level ? Level + (t - Level) * 0.6 : Level + (t - Level) * 0.18;
        PeakLevel = Level > PeakLevel ? Level : Math.Max(0, PeakLevel - 0.012);
        var since = DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastLevelTicks);
        if (speech) IsSpeech = true;
        else if (since > TimeSpan.TicksPerMillisecond * 300) IsSpeech = false;
    }
}
