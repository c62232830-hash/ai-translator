using System.Collections.Concurrent;
using System.Text;
using Translator.Core.Audio;
using Translator.Core.History;
using Translator.Core.Pipeline;
using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Core.Translation;

// Regression: the recognition worker must survive partial segments (ChannelReader.Count used to throw
// NotSupportedException on the single-reader channel and silently kill recognition after the first partial).
Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {what}"); if (!ok) failures++; }

var settings = new FakeSettings();
settings.Current.General.SourceLanguage = "uk";
settings.Current.General.TargetLanguage = "en";
settings.Current.Audio.ShowPartialResults = true;
var capture = new FakeCapture();
var pipeline = new TranslationPipeline(capture, new FakeRecognizer(), new FakeModels(), new FakeTranslator(), new FakeHistory(), settings);
var lines = new ConcurrentDictionary<long, TranscriptLine>();
var diagnostics = new ConcurrentQueue<string>();
pipeline.LineUpdated += (_, l) => lines[l.Id] = l;
pipeline.Diagnostic += (_, m) => diagnostics.Enqueue(m);

await pipeline.StartAsync();
for (long id = 1; id <= 3; id++)
{
    capture.Emit(id, isFinal: false);
    capture.Emit(id, isFinal: false);
    capture.Emit(id, isFinal: true);
    await Task.Delay(150);
}
var deadline = DateTime.UtcNow.AddSeconds(5);
while (DateTime.UtcNow < deadline && !(lines.Count == 3 && lines.Values.All(l => l.IsFinal && l.Translation != null))) await Task.Delay(50);

Check(lines.Count == 3, $"3 utterances produced lines (got {lines.Count})");
Check(lines.Values.All(l => l.IsFinal && l.Translation == "EN:" + l.Original), "every final line is translated");
Check(pipeline.State != PipelineState.Error, $"pipeline not in error state ({pipeline.State})");
Check(!diagnostics.Any(d => d.Contains("worker stopped") || d.Contains("failed")), "recognition worker never faulted");
await pipeline.StopAsync();

Console.WriteLine(failures == 0 ? "\nALL CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

sealed class FakeCapture : IAudioCaptureService
{
    public bool IsRunning { get; private set; }
    public event EventHandler<SpeechSegment>? SegmentReady;
    public event EventHandler<AudioLevelEventArgs>? LevelChanged { add { } remove { } }
    public event EventHandler<AudioStatusEventArgs>? StatusChanged { add { } remove { } }
    public Task StartAsync(AudioCaptureOptions options, CancellationToken ct = default) { IsRunning = true; return Task.CompletedTask; }
    public Task StopAsync() { IsRunning = false; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public void Emit(long id, bool isFinal) => SegmentReady?.Invoke(this, new SpeechSegment
    {
        Id = id, Samples = new float[16000], Source = AudioDeviceKind.SystemLoopback, IsFinal = isFinal,
    });
}

sealed class FakeRecognizer : ISpeechRecognizer
{
    public bool IsLoaded { get; private set; }
    public string? LoadedModelPath => "fake";
    public string Backend => "Fake";
    public Task LoadAsync(RecognizerOptions options, CancellationToken ct = default) { IsLoaded = true; return Task.CompletedTask; }
    public async Task<RecognitionResult?> RecognizeAsync(SpeechSegment segment, CancellationToken ct = default)
    {
        await Task.Delay(20, ct);
        return new RecognitionResult
        {
            SegmentId = segment.Id, Text = $"фраза номер {segment.Id}", Language = "uk", Confidence = 0.9f,
            IsFinal = segment.IsFinal, Source = segment.Source,
        };
    }
    public Task UnloadAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

sealed class FakeModels : IModelManager
{
    public IReadOnlyList<WhisperModelInfo> Catalog => [];
    public string ModelsDirectory => Path.GetTempPath();
    public bool IsInstalled(string modelId) => true;
    public string GetModelPath(string modelId) => "fake.bin";
    public Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress, CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken ct = default) => Task.FromResult(true);
    public void Delete(string modelId) { }
}

sealed class FakeTranslator : ITranslationService
{
    public IReadOnlyList<TranslationProviderInfo> Providers => [];
    public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default) =>
        Task.FromResult(new TranslationResult("EN:" + text, "fake", TimeSpan.Zero));
    public Task<(bool Ok, string Message)> TestProviderAsync(CancellationToken ct = default) => Task.FromResult((true, "ok"));
    public void ResetContext() { }
}

sealed class FakeHistory : IHistoryRepository
{
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<long> AddAsync(HistoryEntry entry, CancellationToken ct = default) => Task.FromResult(1L);
    public Task<IReadOnlyList<HistoryEntry>> SearchAsync(string? query, int skip, int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<HistoryEntry>>([]);
    public Task<int> CountAsync(string? query = null, CancellationToken ct = default) => Task.FromResult(0);
    public Task DeleteAsync(long id, CancellationToken ct = default) => Task.CompletedTask;
    public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
}

sealed class FakeSettings : ISettingsService
{
    public AppSettings Current { get; } = new();
    public string SettingsDirectory => Path.GetTempPath();
    public void Load() { }
    public void Save() => Changed?.Invoke(this, EventArgs.Empty);
    public event EventHandler? Changed;
}
