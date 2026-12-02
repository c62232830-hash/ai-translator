using NAudio.Wave;

namespace Translator.Audio.Processing;

/// <summary>
/// Decodes interleaved PCM / IEEE-float bytes of any channel count into mono float samples
/// at the device's native sample rate (channels are averaged).
/// </summary>
internal sealed class SampleDecoder
{
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private enum SampleKind { Pcm8, Pcm16, Pcm24, Pcm32, Float32, Float64 }

    private readonly SampleKind _kind;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly int _blockAlign;
    private readonly byte[] _remainder;
    private int _remainderCount;
    private float[] _output = new float[4096];

    public SampleDecoder(WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        _channels = Math.Max(1, format.Channels);
        _bytesPerSample = format.BitsPerSample / 8;
        _blockAlign = _bytesPerSample * _channels;
        _remainder = new byte[_blockAlign];
        SampleRate = format.SampleRate;
        _kind = Classify(format);
    }

    public int SampleRate { get; }

    private static SampleKind Classify(WaveFormat format)
    {
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
        bool isPcm = format.Encoding == WaveFormatEncoding.Pcm;
        if (format is WaveFormatExtensible ext)
        {
            isFloat = ext.SubFormat == FloatSubFormat;
            isPcm = ext.SubFormat == PcmSubFormat;
        }

        if (isFloat)
        {
            return format.BitsPerSample switch
            {
                32 => SampleKind.Float32,
                64 => SampleKind.Float64,
                _ => throw new NotSupportedException($"Unsupported float bit depth {format.BitsPerSample}."),
            };
        }

        if (isPcm)
        {
            return format.BitsPerSample switch
            {
                8 => SampleKind.Pcm8,
                16 => SampleKind.Pcm16,
                24 => SampleKind.Pcm24,
                32 => SampleKind.Pcm32,
                _ => throw new NotSupportedException($"Unsupported PCM bit depth {format.BitsPerSample}."),
            };
        }

        throw new NotSupportedException($"Unsupported audio encoding {format.Encoding}.");
    }

    /// <summary>Decodes the bytes; the returned span is valid until the next call.</summary>
    public ReadOnlySpan<float> Decode(ReadOnlySpan<byte> data)
    {
        int totalBytes = _remainderCount + data.Length;
        int frames = totalBytes / _blockAlign;
        if (_output.Length < frames)
        {
            _output = new float[Math.Max(frames, _output.Length * 2)];
        }

        int produced = 0;
        int offset = 0;

        if (_remainderCount > 0)
        {
            int need = _blockAlign - _remainderCount;
            if (data.Length < need)
            {
                data.CopyTo(_remainder.AsSpan(_remainderCount));
                _remainderCount += data.Length;
                return ReadOnlySpan<float>.Empty;
            }

            data[..need].CopyTo(_remainder.AsSpan(_remainderCount));
            _output[produced++] = DecodeFrame(_remainder);
            offset = need;
            _remainderCount = 0;
        }

        while (offset + _blockAlign <= data.Length)
        {
            _output[produced++] = DecodeFrame(data.Slice(offset, _blockAlign));
            offset += _blockAlign;
        }

        int left = data.Length - offset;
        if (left > 0)
        {
            data[offset..].CopyTo(_remainder);
            _remainderCount = left;
        }

        return _output.AsSpan(0, produced);
    }

    private float DecodeFrame(ReadOnlySpan<byte> frame)
    {
        float sum = 0f;
        for (int c = 0; c < _channels; c++)
        {
            sum += DecodeSample(frame.Slice(c * _bytesPerSample, _bytesPerSample));
        }

        return sum / _channels;
    }

    private float DecodeSample(ReadOnlySpan<byte> s) => _kind switch
    {
        SampleKind.Float32 => BitConverter.ToSingle(s),
        SampleKind.Float64 => (float)BitConverter.ToDouble(s),
        SampleKind.Pcm16 => BitConverter.ToInt16(s) / 32768f,
        SampleKind.Pcm24 => ((s[0] | (s[1] << 8) | (s[2] << 16)) << 8 >> 8) / 8388608f,
        SampleKind.Pcm32 => BitConverter.ToInt32(s) / 2147483648f,
        SampleKind.Pcm8 => (s[0] - 128) / 128f,
        _ => 0f,
    };
}
