using System.Buffers;
using System.Diagnostics;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using Translator.Audio.Processing;
using Translator.Core.Audio;

namespace Translator.Audio;

/// <summary>
/// Captures one source (microphone or system loopback) end to end: device session with
/// automatic reconnection, a bounded queue, and a worker that converts to 16 kHz mono and runs
/// the DSP/VAD pipeline. Gaps in delivery (WASAPI loopback is silent when nothing plays) are
/// filled with digital silence so open utterances still close on time.
/// </summary>
internal sealed class SourceCapture
{
    private const int QueueCapacity = 400;            // ~4-10 s of device buffers
    private const int TickMs = 50;
    private const double GapThresholdSeconds = 0.15;  // no data for this long => treat as silence
    private const double MaxSilenceChunkSeconds = 5.0;
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstReconnectDelay = TimeSpan.FromMilliseconds(300);

    private readonly AudioDeviceKind _kind;
    private readonly string? _requestedDeviceId;
    private readonly Action<AudioStatusEventArgs> _onStatus;
    private readonly AudioProcessingPipeline _pipeline;
    private readonly Channel<AudioPacket> _channel;
    private readonly CancellationTokenSource _cts = new();

    private DeviceSession? _session;
    private Task? _worker;
    private Task? _supervisor;
    private Timer? _ticker;
    private int _stopped;

    public SourceCapture(
        AudioDeviceKind kind,
        AudioCaptureOptions options,
        Func<long> nextId,
        Action<SpeechSegment> onSegment,
        Action<AudioLevelEventArgs> onLevel,
        Action<AudioStatusEventArgs> onStatus)
    {
        _kind = kind;
        _requestedDeviceId = kind == AudioDeviceKind.Microphone ? options.MicrophoneDeviceId : options.LoopbackDeviceId;
        _onStatus = onStatus;
        _pipeline = new AudioProcessingPipeline(
            kind,
            options,
            nextId,
            onSegment,
            (level, speech) => onLevel(new AudioLevelEventArgs(kind, level, speech)));

        _channel = Channel.CreateBounded<AudioPacket>(
            new BoundedChannelOptions(QueueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest,
            },
            dropped =>
            {
                if (dropped.Buffer is not null)
                {
                    ArrayPool<byte>.Shared.Return(dropped.Buffer);
                }
            });
    }

    public AudioDeviceKind Kind => _kind;

    /// <summary>Opens the device; throws if it cannot be opened. Then runs until <see cref="StopAsync"/>.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var session = await Task.Run(() => DeviceSession.Open(_kind, _requestedDeviceId, _channel.Writer), ct)
            .ConfigureAwait(false);
        Volatile.Write(ref _session, session);

        _worker = Task.Run(WorkerLoopAsync);
        _ticker = new Timer(_ => _channel.Writer.TryWrite(AudioPacket.Tick()), null, TickMs, TickMs);
        _supervisor = Task.Run(() => SuperviseAsync(session, _cts.Token));
        _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.Running, _kind, session.DeviceName));
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        if (_supervisor is not null)
        {
            await _supervisor.ConfigureAwait(false);
        }
        else if (_session is not null)
        {
            await _session.CloseAsync().ConfigureAwait(false);
        }

        if (_ticker is not null)
        {
            await _ticker.DisposeAsync().ConfigureAwait(false);
        }

        // Flush is written after the session is closed, so it is the last packet processed.
        while (!_channel.Writer.TryWrite(AudioPacket.Flush()))
        {
            await Task.Yield();
        }

        _channel.Writer.TryComplete();
        if (_worker is not null)
        {
            await _worker.ConfigureAwait(false);
        }

        _cts.Dispose();
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string? defaultDeviceId)
    {
        var session = Volatile.Read(ref _session);
        if (session is null || !session.FollowsDefault || role != Role.Multimedia
            || flow != AudioDeviceService.ToFlow(_kind))
        {
            return;
        }

        if (!string.Equals(defaultDeviceId, session.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            session.SignalLost("Default audio device changed.");
        }
    }

    public void OnDeviceUnavailable(string deviceId)
    {
        var session = Volatile.Read(ref _session);
        if (session is not null && string.Equals(deviceId, session.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            session.SignalLost("Audio device was disconnected or disabled.");
        }
    }

    private async Task SuperviseAsync(DeviceSession session, CancellationToken ct)
    {
        DeviceSession? current = session;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string reason = await current.Lost.WaitAsync(ct).ConfigureAwait(false);
                await current.CloseAsync().ConfigureAwait(false);
                Volatile.Write(ref _session, null);
                current = null;
                _channel.Writer.TryWrite(AudioPacket.Flush());
                _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.DeviceLost, _kind, reason));

                current = await ReconnectAsync(ct).ConfigureAwait(false);
                Volatile.Write(ref _session, current);
                _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.Running, _kind, current.DeviceName));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        finally
        {
            if (current is not null)
            {
                await current.CloseAsync().ConfigureAwait(false);
            }

            Volatile.Write(ref _session, null);
        }
    }

    private async Task<DeviceSession> ReconnectAsync(CancellationToken ct)
    {
        var delay = FirstReconnectDelay;
        while (true)
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = ReconnectInterval;
            _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.Reconnecting, _kind, null));
            try
            {
                return DeviceSession.Open(_kind, _requestedDeviceId, _channel.Writer);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.Reconnecting, _kind, ex.Message));
            }
        }
    }

    private async Task WorkerLoopAsync()
    {
        // Times are enqueue timestamps, so a backlog in the queue never looks like a gap.
        var reader = _channel.Reader;
        long lastDataAt = Stopwatch.GetTimestamp();
        long silenceCursor = lastDataAt; // up to which time silence has already been synthesized

        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var packet))
            {
                try
                {
                    switch (packet.Kind)
                    {
                        case AudioPacketKind.Data:
                            _pipeline.Process(packet.Converter!.Convert(packet.Buffer.AsSpan(0, packet.Length)));
                            lastDataAt = silenceCursor = packet.Timestamp;
                            break;

                        case AudioPacketKind.Tick:
                            long now = packet.Timestamp;
                            if (Stopwatch.GetElapsedTime(lastDataAt, now).TotalSeconds >= GapThresholdSeconds)
                            {
                                double gap = Math.Min(Stopwatch.GetElapsedTime(silenceCursor, now).TotalSeconds, MaxSilenceChunkSeconds);
                                int samples = (int)(gap * AudioConverter.TargetSampleRate);
                                if (samples > 0)
                                {
                                    _pipeline.ProcessSilence(samples);
                                }

                                silenceCursor = now;
                            }

                            break;

                        case AudioPacketKind.Flush:
                            _pipeline.Flush();
                            break;
                    }
                }
                catch (Exception ex)
                {
                    _onStatus(new AudioStatusEventArgs(AudioCaptureStatus.Error, _kind, ex.Message));
                }
                finally
                {
                    if (packet.Buffer is not null)
                    {
                        ArrayPool<byte>.Shared.Return(packet.Buffer);
                    }
                }
            }
        }
    }
}
