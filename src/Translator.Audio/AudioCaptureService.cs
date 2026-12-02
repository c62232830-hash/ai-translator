using NAudio.CoreAudioApi;
using Translator.Core.Audio;

namespace Translator.Audio;

/// <summary>
/// WASAPI capture of the microphone, the system output (loopback) or both, producing 16 kHz mono
/// speech segments. Each source has its own VAD/segmenter; segment ids are unique across sources.
/// All events are raised on background threads.
/// </summary>
public sealed class AudioCaptureService : IAudioCaptureService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<SourceCapture> _sources = [];
    private DeviceNotificationClient? _notifications;
    private long _nextSegmentId;
    private volatile bool _isRunning;
    private int _disposed;

    public bool IsRunning => _isRunning;

    public event EventHandler<SpeechSegment>? SegmentReady;

    public event EventHandler<AudioLevelEventArgs>? LevelChanged;

    public event EventHandler<AudioStatusEventArgs>? StatusChanged;

    public async Task StartAsync(AudioCaptureOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        options = Normalize(options);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(raiseStopped: false).ConfigureAwait(false);

            foreach (var kind in KindsFor(options.Source))
            {
                var source = new SourceCapture(kind, options, NextId, RaiseSegment, RaiseLevel, RaiseStatus);
                _sources.Add(source);
                try
                {
                    await source.StartAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await StopCoreAsync(raiseStopped: false).ConfigureAwait(false);
                    if (ex is OperationCanceledException)
                    {
                        throw;
                    }

                    string what = kind == AudioDeviceKind.Microphone ? "microphone" : "system audio (loopback)";
                    string message = $"Could not open the {what} device: {ex.Message}";
                    RaiseStatus(new AudioStatusEventArgs(AudioCaptureStatus.Error, kind, message));
                    throw new InvalidOperationException(message, ex);
                }
            }

            SubscribeNotifications();
            _isRunning = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync(raiseStopped: true).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task StopCoreAsync(bool raiseStopped)
    {
        bool wasActive = _isRunning || _sources.Count > 0;
        _isRunning = false;
        UnsubscribeNotifications();

        var sources = _sources.ToArray();
        _sources.Clear();
        await Task.WhenAll(sources.Select(s => s.StopAsync())).ConfigureAwait(false);

        if (raiseStopped && wasActive)
        {
            RaiseStatus(new AudioStatusEventArgs(AudioCaptureStatus.Stopped, null, null));
        }
    }

    private void SubscribeNotifications()
    {
        try
        {
            var client = new DeviceNotificationClient();
            var sources = _sources.ToArray();
            client.DefaultDeviceChanged += (flow, role, id) =>
            {
                foreach (var s in sources)
                {
                    s.OnDefaultDeviceChanged(flow, role, id);
                }
            };
            client.DeviceStateChanged += (id, state) =>
            {
                if (state != DeviceState.Active)
                {
                    foreach (var s in sources)
                    {
                        s.OnDeviceUnavailable(id);
                    }
                }
            };
            client.DeviceRemoved += id =>
            {
                foreach (var s in sources)
                {
                    s.OnDeviceUnavailable(id);
                }
            };
            _notifications = client;
        }
        catch (Exception)
        {
            // Without notifications, RecordingStopped errors still trigger reconnection;
            // only automatic switching to a new default device is lost.
            _notifications = null;
        }
    }

    private void UnsubscribeNotifications()
    {
        _notifications?.Dispose();
        _notifications = null;
    }

    private long NextId() => Interlocked.Increment(ref _nextSegmentId);

    private static IEnumerable<AudioDeviceKind> KindsFor(CaptureSource source) => source switch
    {
        CaptureSource.Microphone => [AudioDeviceKind.Microphone],
        CaptureSource.System => [AudioDeviceKind.SystemLoopback],
        _ => [AudioDeviceKind.SystemLoopback, AudioDeviceKind.Microphone],
    };

    private static AudioCaptureOptions Normalize(AudioCaptureOptions o) => o with
    {
        MicrophoneGain = Math.Clamp(float.IsFinite(o.MicrophoneGain) ? o.MicrophoneGain : 1f, 0.1f, 4.0f),
        Sensitivity = Math.Clamp(float.IsFinite(o.Sensitivity) ? o.Sensitivity : 0.6f, 0f, 1f),
        EndOfSpeechSilenceMs = Math.Clamp(o.EndOfSpeechSilenceMs, 150, 5000),
        MaxSegmentMs = Math.Clamp(o.MaxSegmentMs, 2000, 60000),
        PartialIntervalMs = o.PartialIntervalMs <= 0 ? 0 : Math.Clamp(o.PartialIntervalMs, 300, 10000),
        MicrophoneDeviceId = string.IsNullOrWhiteSpace(o.MicrophoneDeviceId) ? null : o.MicrophoneDeviceId,
        LoopbackDeviceId = string.IsNullOrWhiteSpace(o.LoopbackDeviceId) ? null : o.LoopbackDeviceId,
    };

    private void RaiseSegment(SpeechSegment segment)
    {
        try
        {
            SegmentReady?.Invoke(this, segment);
        }
        catch (Exception ex)
        {
            ReportHandlerFailure(segment.Source, ex);
        }
    }

    private void RaiseLevel(AudioLevelEventArgs args)
    {
        try
        {
            LevelChanged?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            ReportHandlerFailure(args.Kind, ex);
        }
    }

    private void RaiseStatus(AudioStatusEventArgs args)
    {
        try
        {
            StatusChanged?.Invoke(this, args);
        }
        catch (Exception)
        {
            // A faulty status subscriber must not break capture; there is nowhere else to report it.
        }
    }

    private void ReportHandlerFailure(AudioDeviceKind kind, Exception ex) =>
        RaiseStatus(new AudioStatusEventArgs(AudioCaptureStatus.Error, kind, $"Event handler failed: {ex.Message}"));
}
