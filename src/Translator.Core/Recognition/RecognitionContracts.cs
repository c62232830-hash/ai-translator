using Translator.Core.Audio;

namespace Translator.Core.Recognition;

public sealed record RecognizerOptions
{
    public required string ModelPath { get; init; }
    public bool UseGpu { get; init; } = true;
    /// <summary>ISO 639-1 code or "auto".</summary>
    public string Language { get; init; } = "auto";
    public int Threads { get; init; } = Math.Max(2, Environment.ProcessorCount / 2);
}

public sealed record RecognitionResult
{
    public required long SegmentId { get; init; }
    public required string Text { get; init; }
    /// <summary>Detected (or forced) ISO 639-1 language code.</summary>
    public required string Language { get; init; }
    /// <summary>0..1, average token probability.</summary>
    public required float Confidence { get; init; }
    public required bool IsFinal { get; init; }
    public required AudioDeviceKind Source { get; init; }
    public TimeSpan AudioDuration { get; init; }
    public TimeSpan ProcessingTime { get; init; }
}

public interface ISpeechRecognizer : IAsyncDisposable
{
    bool IsLoaded { get; }
    string? LoadedModelPath { get; }
    /// <summary>Human readable backend: "CUDA", "Vulkan", "CPU".</summary>
    string Backend { get; }
    /// <summary>Loads the model once; subsequent calls with the same options are no-ops.</summary>
    Task LoadAsync(RecognizerOptions options, CancellationToken ct = default);
    /// <summary>Returns null when the segment contains no meaningful speech (silence, hallucination, noise).</summary>
    Task<RecognitionResult?> RecognizeAsync(SpeechSegment segment, CancellationToken ct = default);
    Task UnloadAsync();
}

public sealed record WhisperModelInfo(
    string Id,
    string DisplayName,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256,
    string Description,
    bool Recommended = false);

public sealed record DownloadProgress(long BytesReceived, long TotalBytes, double BytesPerSecond)
{
    public double Percent => TotalBytes > 0 ? BytesReceived * 100.0 / TotalBytes : 0;
}

public interface IModelManager
{
    IReadOnlyList<WhisperModelInfo> Catalog { get; }
    string ModelsDirectory { get; }
    bool IsInstalled(string modelId);
    string GetModelPath(string modelId);
    /// <summary>Downloads (resuming a partial file when possible), then verifies SHA-256. Throws on failure.</summary>
    Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress, CancellationToken ct = default);
    /// <summary>Full SHA-256 check of an installed model.</summary>
    Task<bool> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken ct = default);
    void Delete(string modelId);
}
