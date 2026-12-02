using Translator.Core.Audio;

namespace Translator.Audio.Processing;

/// <summary>
/// Per-source DSP chain on 16 kHz mono audio: gain (microphone only) -> high-pass (when noise
/// suppression is on) -> noise gate (microphone only) -> VAD/segmenter.
/// Loopback audio is never gated or gain-adjusted; it only receives the high-pass.
/// </summary>
internal sealed class AudioProcessingPipeline
{
    private const double HighPassHz = 90.0;

    private readonly float _gain;
    private readonly HighPassFilter? _highPass;
    private readonly NoiseGate? _gate;
    private readonly SpeechSegmenter _segmenter;
    private float[] _work = new float[4096];

    public AudioProcessingPipeline(
        AudioDeviceKind kind,
        AudioCaptureOptions options,
        Func<long> nextId,
        Action<SpeechSegment> onSegment,
        Action<float, bool>? onLevel)
    {
        ArgumentNullException.ThrowIfNull(options);
        bool isMic = kind == AudioDeviceKind.Microphone;
        _gain = isMic ? Math.Clamp(options.MicrophoneGain, 0.1f, 4.0f) : 1f;
        if (options.NoiseSuppression)
        {
            _highPass = new HighPassFilter(HighPassHz, AudioConverter.TargetSampleRate);
            _gate = isMic ? new NoiseGate() : null;
        }

        _segmenter = new SpeechSegmenter(
            kind,
            options.Sensitivity,
            options.EndOfSpeechSilenceMs,
            options.MaxSegmentMs,
            options.PartialIntervalMs,
            nextId,
            onSegment,
            onLevel);
    }

    public bool InUtterance => _segmenter.InUtterance;

    public void Process(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        if (_work.Length < samples.Length)
        {
            _work = new float[Math.Max(samples.Length, _work.Length * 2)];
        }

        var buf = _work.AsSpan(0, samples.Length);
        samples.CopyTo(buf);

        if (_gain != 1f)
        {
            for (int i = 0; i < buf.Length; i++)
            {
                buf[i] = Math.Clamp(buf[i] * _gain, -1f, 1f);
            }
        }

        _highPass?.Process(buf);
        _gate?.Process(buf);
        _segmenter.Process(buf);
    }

    /// <summary>Feeds digital silence (used when a loopback device delivers nothing).</summary>
    public void ProcessSilence(int sampleCount)
    {
        while (sampleCount > 0)
        {
            int n = Math.Min(sampleCount, _work.Length);
            var buf = _work.AsSpan(0, n);
            buf.Clear();
            _highPass?.Process(buf);
            _gate?.Process(buf);
            _segmenter.Process(buf);
            sampleCount -= n;
        }
    }

    public void Flush() => _segmenter.Flush();
}
