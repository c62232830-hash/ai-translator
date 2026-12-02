using NAudio.Wave;

namespace Translator.Audio.Processing;

/// <summary>Converts raw device bytes (any format/channels/rate) to 16 kHz mono float.</summary>
internal sealed class AudioConverter
{
    public const int TargetSampleRate = 16000;

    private readonly SampleDecoder _decoder;
    private readonly StreamingResampler _resampler;

    public AudioConverter(WaveFormat sourceFormat)
    {
        _decoder = new SampleDecoder(sourceFormat);
        _resampler = new StreamingResampler(_decoder.SampleRate, TargetSampleRate);
        SourceFormat = sourceFormat;
    }

    public WaveFormat SourceFormat { get; }

    /// <summary>Returns 16 kHz mono samples; the span is valid until the next call.</summary>
    public ReadOnlySpan<float> Convert(ReadOnlySpan<byte> data) => _resampler.Process(_decoder.Decode(data));
}
