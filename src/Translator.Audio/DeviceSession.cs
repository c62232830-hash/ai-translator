using System.Buffers;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Translator.Audio.Processing;
using Translator.Core.Audio;

namespace Translator.Audio;

/// <summary>
/// One opened WASAPI endpoint (microphone or loopback). The capture callback only copies the
/// bytes into a pooled buffer and posts them to the worker channel.
/// </summary>
internal sealed class DeviceSession
{
    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly ChannelWriter<AudioPacket> _writer;
    private readonly AudioConverter _converter;
    private readonly TaskCompletionSource<string> _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closed;

    private DeviceSession(MMDevice device, WasapiCapture capture, ChannelWriter<AudioPacket> writer, bool followsDefault)
    {
        _device = device;
        _capture = capture;
        _writer = writer;
        DeviceId = device.ID;
        DeviceName = AudioDeviceService.SafeName(device);
        FollowsDefault = followsDefault;
        _converter = new AudioConverter(capture.WaveFormat);
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
    }

    public string DeviceId { get; }

    public string DeviceName { get; }

    public bool FollowsDefault { get; }

    /// <summary>Completes with a reason when the device stops unexpectedly or must be reopened.</summary>
    public Task<string> Lost => _lost.Task;

    /// <summary>
    /// Opens and starts the endpoint. Must be called on a thread without a SynchronizationContext
    /// (NAudio posts RecordingStopped to the context captured at construction).
    /// </summary>
    public static DeviceSession Open(AudioDeviceKind kind, string? deviceId, ChannelWriter<AudioPacket> writer)
    {
        var flow = AudioDeviceService.ToFlow(kind);
        using var enumerator = new MMDeviceEnumerator();
        var device = deviceId is null
            ? enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia)
            : enumerator.GetDevice(deviceId);

        WasapiCapture? capture = null;
        try
        {
            if (device.State != DeviceState.Active)
            {
                throw new InvalidOperationException($"Audio device '{AudioDeviceService.SafeName(device)}' is not active ({device.State}).");
            }

            capture = kind == AudioDeviceKind.Microphone
                ? new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 50)
                : new WasapiLoopbackCapture(device);
            capture.ShareMode = AudioClientShareMode.Shared;

            var session = new DeviceSession(device, capture, writer, deviceId is null);
            capture.StartRecording();
            return session;
        }
        catch
        {
            capture?.Dispose();
            device.Dispose();
            throw;
        }
    }

    /// <summary>Requests a reopen (device removed, default changed, ...).</summary>
    public void SignalLost(string reason) => _lost.TrySetResult(reason);

    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _capture.DataAvailable -= OnDataAvailable;
        try
        {
            _capture.StopRecording();
            await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Device already gone or stop timed out; disposal below releases what remains.
        }

        _capture.RecordingStopped -= OnRecordingStopped;
        try
        {
            _capture.Dispose();
        }
        catch (Exception)
        {
            // Disposing a capture of an unplugged device can throw COM errors; ignore.
        }

        _device.Dispose();
        _lost.TrySetResult("Closed");
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(e.BytesRecorded);
        Buffer.BlockCopy(e.Buffer, 0, buffer, 0, e.BytesRecorded);
        if (!_writer.TryWrite(AudioPacket.Data(buffer, e.BytesRecorded, _converter)))
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _stopped.TrySetResult();
        if (Volatile.Read(ref _closed) == 0)
        {
            _lost.TrySetResult(e.Exception is null
                ? "Recording stopped unexpectedly."
                : $"Device error: {e.Exception.Message}");
        }
    }
}

/// <summary>Item of the capture -> worker queue. Timestamp is <see cref="System.Diagnostics.Stopwatch"/> ticks at enqueue.</summary>
internal readonly record struct AudioPacket(AudioPacketKind Kind, byte[]? Buffer, int Length, AudioConverter? Converter, long Timestamp)
{
    public static AudioPacket Data(byte[] buffer, int length, AudioConverter converter) =>
        new(AudioPacketKind.Data, buffer, length, converter, System.Diagnostics.Stopwatch.GetTimestamp());

    public static AudioPacket Tick() =>
        new(AudioPacketKind.Tick, null, 0, null, System.Diagnostics.Stopwatch.GetTimestamp());

    public static AudioPacket Flush() =>
        new(AudioPacketKind.Flush, null, 0, null, System.Diagnostics.Stopwatch.GetTimestamp());
}

internal enum AudioPacketKind { Data, Tick, Flush }