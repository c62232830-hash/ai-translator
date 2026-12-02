namespace Translator.Core.Audio;

public enum AudioDeviceKind { Microphone, SystemLoopback }

public enum CaptureSource { Microphone, System, Both }

public sealed record AudioDeviceInfo(string Id, string Name, AudioDeviceKind Kind, bool IsDefault);

/// <summary>Options for a capture session. All audio is delivered as 16 kHz mono float PCM.</summary>
public sealed record AudioCaptureOptions
{
    public CaptureSource Source { get; init; } = CaptureSource.System;
    /// <summary>null = default device.</summary>
    public string? MicrophoneDeviceId { get; init; }
    /// <summary>null = default render device (loopback).</summary>
    public string? LoopbackDeviceId { get; init; }
    /// <summary>Linear gain applied to the microphone, 0.1 .. 4.0.</summary>
    public float MicrophoneGain { get; init; } = 1.0f;
    /// <summary>Voice activity sensitivity 0..1 (higher = reacts to quieter speech).</summary>
    public float Sensitivity { get; init; } = 0.6f;
    /// <summary>Simple noise gate / high-pass filtering of background noise.</summary>
    public bool NoiseSuppression { get; init; } = true;
    /// <summary>Silence (ms) that closes an utterance. Lower = less latency, higher = whole sentences.</summary>
    public int EndOfSpeechSilenceMs { get; init; } = 600;
    /// <summary>Hard cap for one utterance; it is cut and finalized when reached.</summary>
    public int MaxSegmentMs { get; init; } = 12000;
    /// <summary>While speech continues, a non-final (partial) segment is emitted every N ms. 0 disables partials.</summary>
    public int PartialIntervalMs { get; init; } = 1500;
}

/// <summary>An utterance (or the growing prefix of one) detected by VAD.</summary>
public sealed class SpeechSegment
{
    /// <summary>Utterance id. Partials and the final segment of the same utterance share it.</summary>
    public required long Id { get; init; }
    /// <summary>16 kHz mono float samples in [-1, 1]. For partials: all audio of the utterance so far.</summary>
    public required float[] Samples { get; init; }
    public required AudioDeviceKind Source { get; init; }
    public required bool IsFinal { get; init; }
    public DateTime StartedAtUtc { get; init; } = DateTime.UtcNow;
    public TimeSpan Duration => TimeSpan.FromSeconds(Samples.Length / 16000.0);
}

public enum AudioCaptureStatus { Stopped, Running, DeviceLost, Reconnecting, Error }

public sealed record AudioStatusEventArgs(AudioCaptureStatus Status, AudioDeviceKind? Kind, string? Message);

public sealed record AudioLevelEventArgs(AudioDeviceKind Kind, float Level, bool IsSpeech);

public interface IAudioDeviceService
{
    IReadOnlyList<AudioDeviceInfo> GetDevices(AudioDeviceKind kind);
    AudioDeviceInfo? GetDefault(AudioDeviceKind kind);
    /// <summary>Raised (on a background thread) when devices are added/removed/default changes.</summary>
    event EventHandler? DevicesChanged;
}

public interface IAudioCaptureService : IAsyncDisposable
{
    bool IsRunning { get; }
    Task StartAsync(AudioCaptureOptions options, CancellationToken ct = default);
    Task StopAsync();
    /// <summary>Raised on a background thread.</summary>
    event EventHandler<SpeechSegment>? SegmentReady;
    /// <summary>Input level 0..1 (peak, smoothed), raised ~20 times/s on a background thread.</summary>
    event EventHandler<AudioLevelEventArgs>? LevelChanged;
    /// <summary>Device loss / automatic reconnection / errors.</summary>
    event EventHandler<AudioStatusEventArgs>? StatusChanged;
}
