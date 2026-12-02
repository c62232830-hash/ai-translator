using System.Collections.Concurrent;
using System.Threading.Channels;
using Translator.Core.Audio;
using Translator.Core.History;
using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Core.Pipeline;

/// <summary>
/// Audio capture → speech segments → Whisper (single GPU worker) → translation (ordered worker) → UI events + history.
/// Partials of an utterance are recognized only when the recognizer is idle (never queue up), finals are always processed.
/// </summary>
public sealed class TranslationPipeline : ITranslationPipeline
{
    private readonly IAudioCaptureService _capture;
    private readonly ISpeechRecognizer _recognizer;
    private readonly IModelManager _models;
    private readonly ITranslationService _translator;
    private readonly IHistoryRepository _history;
    private readonly ISettingsService _settings;

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly DuplicateFilter _duplicates = new(TimeSpan.FromSeconds(8));
    private readonly ConcurrentDictionary<long, byte> _shownPartials = new();
    private readonly ConcurrentDictionary<long, byte> _finalized = new();

    private Channel<SpeechSegment>? _segments;
    private Channel<TranscriptLine>? _translations;
    private CancellationTokenSource? _runCts;
    private Task? _recognitionWorker;
    private Task? _translationWorker;
    private int _pendingTranslations;
    private string _runSignature = "";
    private CancellationTokenSource? _restartDebounce;
    private PipelineState _state = PipelineState.Idle;
    private string? _lastError;

    public TranslationPipeline(
        IAudioCaptureService capture,
        ISpeechRecognizer recognizer,
        IModelManager models,
        ITranslationService translator,
        IHistoryRepository history,
        ISettingsService settings)
    {
        _capture = capture;
        _recognizer = recognizer;
        _models = models;
        _translator = translator;
        _history = history;
        _settings = settings;

        _capture.SegmentReady += OnSegmentReady;
        _capture.LevelChanged += OnLevelChanged;
        _capture.StatusChanged += OnCaptureStatusChanged;
        _settings.Changed += OnSettingsChanged;
    }

    public PipelineState State => _state;
    public bool IsRunning => _runCts is not null;
    public TranscriptLine? LastFinalLine { get; private set; }

    public event EventHandler<TranscriptLine>? LineUpdated;
    public event EventHandler<PipelineStatus>? StatusChanged;
    public event EventHandler<AudioLevelEventArgs>? AudioLevel;

    /// <summary>Diagnostic trace lines (segment flow, dropped results, worker faults) for the app log.</summary>
    public event EventHandler<string>? Diagnostic;

    private long _segmentsReceived;

    private void Trace(string message)
    {
        try { Diagnostic?.Invoke(this, message); } catch { /* tracing must never break the pipeline */ }
    }

    // ───────────────────────────── lifecycle ─────────────────────────────

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning) return;
            await StartCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            SetState(PipelineState.Idle, "Ожидание");
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public Task ToggleAsync() => IsRunning ? StopAsync() : StartAsync();

    public async Task WarmUpAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var s = _settings.Current;
            if (!_models.IsInstalled(s.Recognition.ModelId)) return;
            var previous = _state;
            SetState(PipelineState.Loading, "Загрузка модели распознавания…");
            try
            {
                await _recognizer.LoadAsync(BuildRecognizerOptions(s), ct).ConfigureAwait(false);
                SetState(IsRunning ? previous : PipelineState.Idle, "Модель загружена — готово к работе");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Fail("Не удалось загрузить модель: " + ex.Message);
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StartCoreAsync(CancellationToken ct)
    {
        var s = _settings.Current;
        _lastError = null;

        var model = _models.Catalog.FirstOrDefault(m => m.Id == s.Recognition.ModelId);
        if (!_models.IsInstalled(s.Recognition.ModelId))
        {
            var name = model?.DisplayName ?? s.Recognition.ModelId;
            var message = $"Модель распознавания «{name}» не установлена. Загрузите её в Настройках → Распознавание.";
            Fail(message);
            throw new InvalidOperationException(message);
        }

        try
        {
            SetState(PipelineState.Loading, "Загрузка модели распознавания…");
            await _recognizer.LoadAsync(BuildRecognizerOptions(s), ct).ConfigureAwait(false);

            _runCts = new CancellationTokenSource();
            // Not SingleReader: the single-consumer channel does not support ChannelReader.Count (NotSupportedException),
            // which the recognition loop uses to skip stale partials. That exception used to kill the worker on the first partial.
            _segments = Channel.CreateUnbounded<SpeechSegment>(new UnboundedChannelOptions { SingleReader = false });
            _translations = Channel.CreateUnbounded<TranscriptLine>(new UnboundedChannelOptions { SingleReader = true });
            _shownPartials.Clear();
            _finalized.Clear();
            _duplicates.Clear();
            _translator.ResetContext();

            var token = _runCts.Token;
            _recognitionWorker = Task.Run(() => RecognitionLoopAsync(_segments.Reader, token), CancellationToken.None);
            _translationWorker = Task.Run(() => TranslationLoopAsync(_translations.Reader, token), CancellationToken.None);

            await _capture.StartAsync(BuildCaptureOptions(s), ct).ConfigureAwait(false);
            _runSignature = RunSignature(s);
            Interlocked.Exchange(ref _segmentsReceived, 0);
            Trace($"started: {s.General.SourceLanguage}->{s.General.TargetLanguage} source={s.Audio.Source} " +
                  $"loopback={s.Audio.LoopbackDeviceId ?? "default"} mic={s.Audio.MicrophoneDeviceId ?? "default"} " +
                  $"backend={_recognizer.Backend} provider={s.Translation.ProviderId}");
            SetState(PipelineState.Listening, ListeningMessage(s));
        }
        catch (Exception ex)
        {
            await StopCoreAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException)
            {
                SetState(PipelineState.Idle, "Ожидание");
                throw;
            }
            Fail(ex.Message);
            throw;
        }
    }

    private async Task StopCoreAsync()
    {
        var cts = _runCts;
        if (cts is null) return;
        _runCts = null;

        try { await _capture.StopAsync().ConfigureAwait(false); }
        catch { /* capture is being torn down; nothing actionable */ }

        _segments?.Writer.TryComplete();
        _translations?.Writer.TryComplete();
        cts.Cancel();

        var workers = new[] { _recognitionWorker, _translationWorker }.Where(t => t is not null).Cast<Task>().ToArray();
        try { await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch { /* workers observe cancellation; timeouts only mean a slow GPU call that will finish on its own */ }

        cts.Dispose();
        _recognitionWorker = _translationWorker = null;
        _segments = null;
        _translations = null;
        Interlocked.Exchange(ref _pendingTranslations, 0);
    }

    // ───────────────────────────── capture events ─────────────────────────────

    private void OnSegmentReady(object? sender, SpeechSegment segment)
    {
        var n = Interlocked.Increment(ref _segmentsReceived);
        if (n <= 3 || n % 50 == 0)
            Trace($"segment #{n} id={segment.Id} final={segment.IsFinal} {segment.Samples.Length / 16000.0:0.0}s running={_runCts is not null} channel={_segments is not null}");
        if (_runCts is null) return;
        if (!segment.IsFinal && !_settings.Current.Audio.ShowPartialResults) return;
        _segments?.Writer.TryWrite(segment);
    }

    private void OnLevelChanged(object? sender, AudioLevelEventArgs e) => AudioLevel?.Invoke(this, e);

    private void OnCaptureStatusChanged(object? sender, AudioStatusEventArgs e)
    {
        Trace($"capture {e.Status} {e.Kind} {e.Message}");
        if (_runCts is null) return;
        var source = e.Kind == AudioDeviceKind.Microphone ? "микрофон" : "системный звук";
        switch (e.Status)
        {
            case AudioCaptureStatus.DeviceLost:
                RaiseStatus(PipelineState.Listening, $"Устройство ({source}) отключено — переподключение…", e.Message);
                break;
            case AudioCaptureStatus.Reconnecting:
                RaiseStatus(PipelineState.Listening, $"Переподключение ({source})…", e.Message);
                break;
            case AudioCaptureStatus.Running:
                SetState(PipelineState.Listening, ListeningMessage(_settings.Current));
                break;
            case AudioCaptureStatus.Error:
                RaiseStatus(PipelineState.Listening, $"Ошибка захвата звука ({source}): {e.Message}", e.Message);
                break;
        }
    }

    // ───────────────────────────── recognition ─────────────────────────────

    private async Task RecognitionLoopAsync(ChannelReader<SpeechSegment> reader, CancellationToken ct)
    {
        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var segment))
                {
                    if (_finalized.ContainsKey(segment.Id)) continue;
                    // A partial is only worth recognizing if nothing newer is waiting.
                    if (!segment.IsFinal && reader.Count > 0) continue;
                    try
                    {
                        await ProcessSegmentAsync(segment, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        // Never let one bad segment (or a throwing subscriber) silently kill the recognition worker.
                        Trace($"recognition worker: segment {segment.Id} failed: {ex}");
                        RaiseStatus(PipelineState.Listening, "Ошибка распознавания: " + ex.Message, ex.Message);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
        catch (Exception ex)
        {
            Trace($"recognition worker stopped: {ex}");
            RaiseStatus(PipelineState.Error, "Распознавание остановилось: " + ex.Message, ex.Message);
        }
        Trace("recognition worker exited");
    }

    private async Task ProcessSegmentAsync(SpeechSegment segment, CancellationToken ct)
    {
        var s = _settings.Current;
        if (segment.IsFinal) SetState(PipelineState.Recognizing, "Распознавание речи…");

        RecognitionResult? result;
        try
        {
            result = await _recognizer.RecognizeAsync(segment, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            RaiseStatus(PipelineState.Listening, "Ошибка распознавания: " + ex.Message, ex.Message);
            if (segment.IsFinal) RemoveIfShown(segment);
            return;
        }

        if (ct.IsCancellationRequested) return;

        var target = s.General.TargetLanguage;
        if (result is null || string.IsNullOrWhiteSpace(result.Text))
        {
            if (segment.IsFinal) Trace($"segment {segment.Id}: no reliable speech ({segment.Samples.Length / 16000.0:0.0}s)");
            if (segment.IsFinal) RemoveIfShown(segment);
            ReturnToListening();
            return;
        }

        var lowConfidence = result.Confidence < s.Recognition.MinConfidence;
        if (segment.IsFinal)
            Trace($"segment {segment.Id}: [{result.Language} {result.Confidence:0.00}] {result.ProcessingTime.TotalMilliseconds:0} ms");

        if (!segment.IsFinal)
        {
            if (_finalized.ContainsKey(segment.Id)) return;
            _shownPartials[segment.Id] = 0;
            var partial = new TranscriptLine
            {
                Id = segment.Id,
                Original = result.Text,
                SourceLanguage = result.Language,
                TargetLanguage = target,
                Confidence = result.Confidence,
                IsLowConfidence = lowConfidence,
                IsFinal = false,
                Source = segment.Source,
                TimestampUtc = segment.StartedAtUtc,
            };
            LineUpdated?.Invoke(this, partial);
            if (s.Translation.TranslatePartials) _ = TranslatePartialAsync(partial, ct);
            return;
        }

        _finalized[segment.Id] = 0;
        if (_duplicates.IsDuplicate(result.Text, DateTime.UtcNow))
        {
            RemoveIfShown(segment);
            ReturnToListening();
            return;
        }

        var line = new TranscriptLine
        {
            Id = segment.Id,
            Original = result.Text,
            SourceLanguage = result.Language,
            TargetLanguage = target,
            Confidence = result.Confidence,
            IsLowConfidence = lowConfidence,
            IsFinal = true,
            IsTranslating = true,
            Source = segment.Source,
            TimestampUtc = segment.StartedAtUtc,
        };
        LineUpdated?.Invoke(this, line);

        Interlocked.Increment(ref _pendingTranslations);
        if (_translations is null || !_translations.Writer.TryWrite(line))
            Interlocked.Decrement(ref _pendingTranslations);
        else
            SetState(PipelineState.Translating, "Перевод…");
    }

    private void RemoveIfShown(SpeechSegment segment)
    {
        _finalized[segment.Id] = 0;
        if (!_shownPartials.TryRemove(segment.Id, out _)) return;
        LineUpdated?.Invoke(this, new TranscriptLine
        {
            Id = segment.Id,
            Original = "",
            SourceLanguage = "",
            TargetLanguage = "",
            IsFinal = true,
            IsRemoved = true,
            Source = segment.Source,
        });
    }

    private async Task TranslatePartialAsync(TranscriptLine partial, CancellationToken ct)
    {
        try
        {
            var result = await _translator.TranslateAsync(partial.Original, partial.SourceLanguage, partial.TargetLanguage, ct)
                .ConfigureAwait(false);
            // The final may have arrived meanwhile — never overwrite it with a stale partial translation.
            if (ct.IsCancellationRequested || _finalized.ContainsKey(partial.Id)) return;
            LineUpdated?.Invoke(this, partial with { Translation = result.Text });
        }
        catch
        {
            // Partial translations are best-effort previews; the final line reports errors.
        }
    }

    // ───────────────────────────── translation ─────────────────────────────

    private async Task TranslationLoopAsync(ChannelReader<TranscriptLine> reader, CancellationToken ct)
    {
        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var line))
                {
                    try
                    {
                        await TranslateFinalAsync(line, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pendingTranslations);
                        ReturnToListening();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
    }

    private async Task TranslateFinalAsync(TranscriptLine line, CancellationToken ct)
    {
        var s = _settings.Current;
        string translation;
        string provider;
        try
        {
            var result = await _translator.TranslateAsync(line.Original, line.SourceLanguage, line.TargetLanguage, ct)
                .ConfigureAwait(false);
            translation = result.Text;
            provider = result.ProviderId;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            var failed = line with { IsTranslating = false, TranslationError = ex.Message };
            LastFinalLine = failed;
            LineUpdated?.Invoke(this, failed);
            RaiseStatus(PipelineState.Listening, "Ошибка перевода: " + ex.Message, ex.Message);
            return;
        }

        var done = line with { Translation = translation, IsTranslating = false };
        LastFinalLine = done;
        _shownPartials.TryRemove(line.Id, out _);
        LineUpdated?.Invoke(this, done);

        if (s.General.SaveHistory)
        {
            try
            {
                await _history.AddAsync(new HistoryEntry
                {
                    TimestampUtc = line.TimestampUtc,
                    SourceLanguage = line.SourceLanguage,
                    TargetLanguage = line.TargetLanguage,
                    OriginalText = line.Original,
                    TranslatedText = translation,
                    AudioSource = line.Source == AudioDeviceKind.Microphone ? "Microphone" : "System",
                    Provider = provider,
                    Confidence = line.Confidence,
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseStatus(_state, "Не удалось сохранить историю: " + ex.Message, ex.Message);
            }
        }
    }

    // ───────────────────────────── settings ─────────────────────────────

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (!IsRunning) return;
        if (RunSignature(_settings.Current) == _runSignature) return;

        // Debounce: sliders fire many saves in a row.
        var debounce = new CancellationTokenSource();
        Interlocked.Exchange(ref _restartDebounce, debounce)?.Cancel();
        _ = Task.Delay(700, debounce.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!IsRunning || RunSignature(_settings.Current) == _runSignature) return;
                await StopCoreAsync().ConfigureAwait(false);
                try { await StartCoreAsync(CancellationToken.None).ConfigureAwait(false); }
                catch { /* StartCoreAsync already reported the error through StatusChanged */ }
            }
            finally
            {
                _lifecycle.Release();
            }
        }, TaskScheduler.Default);
    }

    private static string RunSignature(AppSettings s) => string.Join('|',
        s.Audio.Source, s.Audio.MicrophoneDeviceId, s.Audio.LoopbackDeviceId, s.Audio.MicrophoneGain,
        s.Audio.Sensitivity, s.Audio.NoiseSuppression, s.Audio.EndOfSpeechSilenceMs, s.Audio.MaxSegmentMs,
        s.Audio.ShowPartialResults, s.Audio.PartialIntervalMs,
        s.Recognition.ModelId, s.Recognition.UseGpu, s.General.SourceLanguage);

    private RecognizerOptions BuildRecognizerOptions(AppSettings s) => new()
    {
        ModelPath = _models.GetModelPath(s.Recognition.ModelId),
        UseGpu = s.Recognition.UseGpu,
        Language = string.IsNullOrWhiteSpace(s.General.SourceLanguage) ? "auto" : s.General.SourceLanguage,
    };

    private static AudioCaptureOptions BuildCaptureOptions(AppSettings s) => new()
    {
        Source = s.Audio.Source,
        MicrophoneDeviceId = s.Audio.MicrophoneDeviceId,
        LoopbackDeviceId = s.Audio.LoopbackDeviceId,
        MicrophoneGain = s.Audio.MicrophoneGain,
        Sensitivity = s.Audio.Sensitivity,
        NoiseSuppression = s.Audio.NoiseSuppression,
        EndOfSpeechSilenceMs = s.Audio.EndOfSpeechSilenceMs,
        MaxSegmentMs = s.Audio.MaxSegmentMs,
        PartialIntervalMs = s.Audio.ShowPartialResults ? s.Audio.PartialIntervalMs : 0,
    };

    // ───────────────────────────── state ─────────────────────────────

    private static string ListeningMessage(AppSettings s) => s.Audio.Source switch
    {
        CaptureSource.Microphone => "Слушаю микрофон…",
        CaptureSource.Both => "Слушаю микрофон и системный звук…",
        _ => "Слушаю системный звук…",
    };

    private void ReturnToListening()
    {
        if (!IsRunning) return;
        if (Volatile.Read(ref _pendingTranslations) > 0)
            SetState(PipelineState.Translating, "Перевод…");
        else
            SetState(PipelineState.Listening, ListeningMessage(_settings.Current));
    }

    private void Fail(string message)
    {
        _lastError = message;
        RaiseStatus(PipelineState.Error, message, message);
    }

    private void SetState(PipelineState state, string message)
    {
        if (_state == state && state is PipelineState.Recognizing or PipelineState.Translating) return;
        RaiseStatus(state, message, state == PipelineState.Error ? _lastError : null);
    }

    private void RaiseStatus(PipelineState state, string message, string? error)
    {
        _state = state;
        StatusChanged?.Invoke(this, new PipelineStatus(state, message, _recognizer.IsLoaded ? _recognizer.Backend : null, error));
    }

    public async ValueTask DisposeAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        _capture.SegmentReady -= OnSegmentReady;
        _capture.LevelChanged -= OnLevelChanged;
        _capture.StatusChanged -= OnCaptureStatusChanged;
        await StopAsync().ConfigureAwait(false);
        await _recognizer.DisposeAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }
}
