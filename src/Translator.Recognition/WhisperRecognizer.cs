using System.Diagnostics;
using System.Text;
using Translator.Core.Audio;
using Translator.Core.Recognition;
using Whisper.net;

namespace Translator.Recognition;

/// <summary>
/// Speech recognizer on top of whisper.cpp (Whisper.net). The model is loaded once and kept;
/// one processor per language setting is cached. Calls are serialized because WhisperProcessor is not thread-safe.
/// </summary>
public sealed class WhisperRecognizer : ISpeechRecognizer
{
    private const int SampleRate = 16000;
    private const int MinSamples = SampleRate;              // whisper is unreliable on < 1 s input
    private const int LeadingPadSamples = SampleRate / 10;  // 100 ms of silence before very short input
    private const double SilenceRmsDb = -60;                 // below this the segment is treated as silence
    private const int FallbackBestOfGpu = 5;
    private const int FallbackBestOfCpu = 2;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, WhisperProcessor> _processors = new(StringComparer.OrdinalIgnoreCase);
    private WhisperFactory? _factory;
    private RecognizerOptions? _options;
    private bool _gpuActive;
    private bool _disposed;

    public bool IsLoaded => _factory is not null;

    public string? LoadedModelPath => _factory is null ? null : _options?.ModelPath;

    /// <summary>"CUDA", "Vulkan" or "CPU" — the backend that actually runs inference.</summary>
    public string Backend { get; private set; } = "CPU";

    /// <summary>GPU device name reported by whisper.cpp (e.g. "NVIDIA GeForce RTX 5060"), null on CPU.</summary>
    public string? GpuDevice { get; private set; }

    /// <summary>Set when GPU was requested but could not be used; explains why the CPU is used.</summary>
    public string? GpuFallbackReason { get; private set; }

    public async Task LoadAsync(RecognizerOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var modelPath = Path.GetFullPath(options.ModelPath);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Файл модели распознавания не найден: {modelPath}", modelPath);
        options = options with { ModelPath = modelPath, Threads = Math.Clamp(options.Threads, 1, Environment.ProcessorCount) };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is not null && _options is not null
                && string.Equals(_options.ModelPath, options.ModelPath, StringComparison.OrdinalIgnoreCase)
                && _options.UseGpu == options.UseGpu)
            {
                if (_options.Threads != options.Threads) await DisposeProcessorsAsync().ConfigureAwait(false);
                _options = options;
                return;
            }

            await ReleaseModelAsync().ConfigureAwait(false);
            _options = null;
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => CreateFactory(options), ct).ConfigureAwait(false);
            _options = options;
            try
            {
                await WarmUpAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await ReleaseModelAsync().ConfigureAwait(false);
                _options = null;
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RecognitionResult?> RecognizeAsync(SpeechSegment segment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (segment.Samples.Length == 0) return null;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is null || _options is null)
                throw new InvalidOperationException("Модель распознавания не загружена.");

            var rmsDb = AudioMath.RmsDb(segment.Samples);
            if (rmsDb < SilenceRmsDb) return null;

            var stopwatch = Stopwatch.StartNew();
            var processor = GetProcessor(_options.Language);
            var samples = AudioMath.PadToMinimum(segment.Samples, MinSamples, LeadingPadSamples);

            var text = new StringBuilder();
            string? language = null;
            double probabilitySum = 0;
            var probabilityWeight = 0;

            await foreach (var data in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
            {
                text.Append(data.Text);
                language ??= data.Language;
                var (sum, count) = TokenProbability(data);
                probabilitySum += sum;
                probabilityWeight += count;
            }
            stopwatch.Stop();

            var confidence = probabilityWeight > 0 ? (float)(probabilitySum / probabilityWeight) : 0f;
            var cleaned = TranscriptFilter.Clean(text.ToString());
            if (cleaned is null || IsUnreliable(cleaned, confidence, segment.Duration, rmsDb)) return null;

            return new RecognitionResult
            {
                SegmentId = segment.Id,
                Text = cleaned,
                Language = NormalizeLanguage(language, _options.Language),
                Confidence = Math.Clamp(confidence, 0f, 1f),
                IsFinal = segment.IsFinal,
                Source = segment.Source,
                AudioDuration = segment.Duration,
                ProcessingTime = stopwatch.Elapsed,
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnloadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await ReleaseModelAsync().ConfigureAwait(false);
            _options = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await UnloadAsync().ConfigureAwait(false);
        _disposed = true;
        _gate.Dispose();
    }

    private void CreateFactory(RecognizerOptions options)
    {
        WhisperRuntime.EnsureConfigured(options.UseGpu);
        GpuFallbackReason = null;

        if (options.UseGpu)
        {
            try
            {
                var (factory, log) = WhisperRuntime.Capture(() =>
                    WhisperFactory.FromPath(options.ModelPath, new WhisperFactoryOptions { UseGpu = true, UseFlashAttention = true }));
                var (backend, device) = WhisperRuntime.DetectBackend(true, log);
                _factory = factory;
                _gpuActive = backend != "CPU";
                Backend = backend;
                GpuDevice = device;
                if (!_gpuActive)
                    GpuFallbackReason = WhisperRuntime.LoadedLibrary is Whisper.net.LibraryLoader.RuntimeLibrary.Cpu
                        or Whisper.net.LibraryLoader.RuntimeLibrary.CpuNoAvx
                        ? "Библиотеки CUDA/Vulkan не загрузились (нет драйвера или поддержки GPU)."
                        : "Видеокарта с поддержкой Vulkan/CUDA не найдена.";
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GpuFallbackReason = $"Ошибка инициализации GPU: {ex.Message}";
            }
        }

        _factory = WhisperFactory.FromPath(options.ModelPath, new WhisperFactoryOptions { UseGpu = false });
        _gpuActive = false;
        Backend = "CPU";
        GpuDevice = null;
    }

    /// <summary>
    /// Runs one second of near-silence through the processor so GPU kernels/shaders are compiled
    /// and buffers allocated during loading instead of on the first real utterance
    /// (the very first Vulkan run on a machine compiles shaders for several seconds).
    /// </summary>
    private async Task WarmUpAsync(CancellationToken ct)
    {
        // On CPU there is nothing to compile, and a full encoder pass of a large model takes many seconds.
        if (!_gpuActive) return;
        var processor = GetProcessor(_options!.Language);
        var audio = new float[SampleRate];
        var rnd = new Random(1);
        for (var i = 0; i < audio.Length; i++) audio[i] = (float)(rnd.NextDouble() - 0.5) * 1e-3f;
        await foreach (var _ in processor.ProcessAsync(audio, ct).ConfigureAwait(false)) { }
    }

    private WhisperProcessor GetProcessor(string language)
    {
        var key = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant();
        if (_processors.TryGetValue(key, out var cached)) return cached;

        var builder = _factory!.CreateBuilder()
            .WithThreads(_options!.Threads)
            .WithNoContext()
            .WithSingleSegment()
            .WithProbabilities()
            .WithPrintTimestamps(false)
            // Greedy decoding with whisper's temperature fallback: it re-decodes (best-of-N sampling at a higher
            // temperature) only when the result looks unreliable. Measured on RTX 5060/Vulkan, beam search (5)
            // gave the same text at +25% average latency with occasional 1.5 s spikes, so greedy is used.
            .WithGreedySamplingStrategy(g => g.WithBestOf(_gpuActive ? FallbackBestOfGpu : FallbackBestOfCpu))
            .WithTemperature(0f)
            .WithTemperatureInc(0.2f)
            .WithEntropyThreshold(2.4f)
            .WithLogProbThreshold(-1.0f)
            .WithNoSpeechThreshold(0.6f)
            .WithMaxLastTextTokens(0);

        builder = key == "auto" ? builder.WithLanguageDetection() : builder.WithLanguage(key);
        var processor = builder.Build();
        _processors[key] = processor;
        return processor;
    }

    /// <summary>Sum and count of text-token probabilities (special/timestamp tokens excluded).</summary>
    private static (double Sum, int Count) TokenProbability(SegmentData data)
    {
        double sum = 0;
        var count = 0;
        if (data.Tokens is { Length: > 0 } tokens)
        {
            foreach (var token in tokens)
            {
                var t = token.Text;
                if (string.IsNullOrEmpty(t) || (t.StartsWith("[_", StringComparison.Ordinal) && t.EndsWith(']'))
                    || t.StartsWith("<|", StringComparison.Ordinal)) continue;
                sum += token.Probability;
                count++;
            }
        }
        if (count == 0 && !string.IsNullOrWhiteSpace(data.Text))
            return (data.Probability, 1);
        return (sum, count);
    }

    private static bool IsUnreliable(string text, float confidence, TimeSpan duration, double rmsDb)
    {
        if (confidence < 0.15f) return true;

        var words = TranscriptFilter.CountWords(text);
        if (confidence < 0.45f && duration < TimeSpan.FromSeconds(1.5) && words <= 3) return true;

        // "Thank you." / "Спасибо." alone are the classic silence hallucinations; keep them only when clearly spoken.
        if (TranscriptFilter.IsStandaloneHallucination(text) && (confidence < 0.75f || rmsDb < -42)) return true;
        return false;
    }

    private static string NormalizeLanguage(string? detected, string requested)
    {
        if (!string.IsNullOrWhiteSpace(detected) && !detected.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return detected.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(requested) || requested.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "und"
            : requested.Trim().ToLowerInvariant();
    }

    private async Task DisposeProcessorsAsync()
    {
        foreach (var processor in _processors.Values)
            await processor.DisposeAsync().ConfigureAwait(false);
        _processors.Clear();
    }

    private async Task ReleaseModelAsync()
    {
        await DisposeProcessorsAsync().ConfigureAwait(false);
        _factory?.Dispose();
        _factory = null;
        _gpuActive = false;
        Backend = "CPU";
        GpuDevice = null;
    }
}
