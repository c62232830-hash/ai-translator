using Translator.Core.Audio;

namespace Translator.Core.Pipeline;

public enum PipelineState { Idle, Loading, Listening, Recognizing, Translating, Error }

/// <summary>One line of the live transcript. Partials and the final result of the same utterance share Id,
/// so the UI upserts by Id — a sentence is never shown twice.</summary>
public sealed record TranscriptLine
{
    public required long Id { get; init; }
    public required string Original { get; init; }
    public string? Translation { get; init; }
    public required string SourceLanguage { get; init; }
    public required string TargetLanguage { get; init; }
    public float Confidence { get; init; }
    public bool IsLowConfidence { get; init; }
    public required bool IsFinal { get; init; }
    public bool IsTranslating { get; init; }
    public string? TranslationError { get; init; }
    public AudioDeviceKind Source { get; init; }
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    /// <summary>True when a previously shown partial turned out to be noise/duplicate: the UI must remove the line with this Id.</summary>
    public bool IsRemoved { get; init; }
}

public sealed record PipelineStatus(
    PipelineState State,
    string Message,
    string? RecognitionBackend = null,
    string? Error = null);

public interface ITranslationPipeline : IAsyncDisposable
{
    PipelineState State { get; }
    bool IsRunning { get; }
    TranscriptLine? LastFinalLine { get; }

    /// <summary>Loads the model if needed (once) and starts capture using the current settings.</summary>
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
    Task ToggleAsync();
    /// <summary>Preloads the recognition model without starting capture (e.g. at app start).</summary>
    Task WarmUpAsync(CancellationToken ct = default);

    /// <summary>All events are raised on background threads; marshal to the UI thread.</summary>
    event EventHandler<TranscriptLine>? LineUpdated;
    event EventHandler<PipelineStatus>? StatusChanged;
    event EventHandler<AudioLevelEventArgs>? AudioLevel;
}
