using Translator.Core.Audio;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Overlay.Demo;

internal sealed class FakeSettingsService : ISettingsService
{
    public AppSettings Current { get; } = new();
    public string SettingsDirectory => AppContext.BaseDirectory;
    public int SaveCount { get; private set; }
    public void Load() { }
    public void Save()
    {
        SaveCount++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public event EventHandler? Changed;
}

/// <summary>Emits partial → final → translated lines from a background timer, like the real pipeline.</summary>
internal sealed class FakePipeline : ITranslationPipeline
{
    private static readonly (string Original, string Translation)[] Script =
    {
        ("Welcome back everyone, today we are testing the new overlay.", "С возвращением всех, сегодня мы тестируем новый оверлей."),
        ("The enemy team is pushing through the middle lane right now.", "Команда противника прямо сейчас продавливает центральную линию."),
        ("Can you hear me? I think my microphone was muted.", "Ты меня слышишь? Кажется, мой микрофон был выключен."),
        ("Let's regroup near the bridge and wait for the others.", "Давайте соберёмся у моста и подождём остальных."),
        ("Uh, maybe… I'm not sure what he said there.", "Э-э, может быть… Я не уверен, что он там сказал."),
        ("Great job, that was the fastest round we have ever played.", "Отличная работа, это был самый быстрый раунд, который мы когда-либо играли."),
    };

    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private int _sentence;
    private int _step;
    private long _id = 1;

    public FakePipeline(int intervalMs)
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, 400, intervalMs);
    }

    public PipelineState State => PipelineState.Listening;
    public bool IsRunning => true;
    public TranscriptLine? LastFinalLine { get; private set; }

    public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
    public Task ToggleAsync() => Task.CompletedTask;
    public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;

    public event EventHandler<TranscriptLine>? LineUpdated;
    public event EventHandler<PipelineStatus>? StatusChanged { add { } remove { } }
    public event EventHandler<AudioLevelEventArgs>? AudioLevel { add { } remove { } }

    public void Pause() => _timer.Change(Timeout.Infinite, Timeout.Infinite);
    public void Resume(int intervalMs) => _timer.Change(0, intervalMs);

    private void Tick()
    {
        TranscriptLine line;
        lock (_gate)
        {
            var (original, translation) = Script[_sentence % Script.Length];
            var words = original.Split(' ');
            bool lowConfidence = _sentence % Script.Length == 4;
            int partialSteps = 2;

            if (_step < partialSteps)
            {
                int count = Math.Max(1, words.Length * (_step + 1) / (partialSteps + 1));
                line = Make(string.Join(' ', words.Take(count)), null, isFinal: false, translating: false, lowConfidence);
            }
            else if (_step == partialSteps)
            {
                line = Make(original, null, isFinal: true, translating: true, lowConfidence);
            }
            else
            {
                line = Make(original, translation, isFinal: true, translating: false, lowConfidence);
                LastFinalLine = line;
            }

            _step++;
            if (_step > partialSteps + 1)
            {
                _step = 0;
                _sentence++;
                _id++;
            }
        }
        LineUpdated?.Invoke(this, line);
    }

    private TranscriptLine Make(string original, string? translation, bool isFinal, bool translating, bool lowConfidence) => new()
    {
        Id = _id,
        Original = original,
        Translation = translation,
        SourceLanguage = "en",
        TargetLanguage = "ru",
        Confidence = lowConfidence ? 0.3f : 0.9f,
        IsLowConfidence = lowConfidence,
        IsFinal = isFinal,
        IsTranslating = translating,
        Source = AudioDeviceKind.SystemLoopback,
    };

    public ValueTask DisposeAsync()
    {
        _timer.Dispose();
        return ValueTask.CompletedTask;
    }
}
