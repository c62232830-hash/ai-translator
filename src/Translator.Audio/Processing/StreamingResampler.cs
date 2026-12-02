namespace Translator.Audio.Processing;

/// <summary>
/// Streaming band-limited (Kaiser-windowed sinc, polyphase) mono resampler.
/// Output sample k is placed at exactly k * inRate / outRate input samples using integer
/// arithmetic, so there is no cumulative drift on arbitrarily long streams, and only the
/// filter history is retained between calls (bounded memory).
/// </summary>
internal sealed class StreamingResampler
{
    private const int ZeroCrossings = 16;
    private const double KaiserBeta = 8.6;
    private const int MaxExactPhases = 4096;
    private const int QuantizedPhases = 2048;

    private readonly bool _passthrough;
    private readonly long _inStep;   // reduced input rate
    private readonly long _outStep;  // reduced output rate
    private readonly bool _exactPhases;
    private readonly int _halfWidth;
    private readonly int _taps;
    private readonly float[] _table;

    private float[] _history;
    private int _historyCount;
    private long _historyStart;      // absolute input index of _history[0]
    private long _outIndex;
    private float[] _output = new float[2048];

    public StreamingResampler(int inputRate, int outputRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputRate);
        InputRate = inputRate;
        OutputRate = outputRate;

        long g = Gcd(inputRate, outputRate);
        _inStep = inputRate / g;
        _outStep = outputRate / g;
        _passthrough = inputRate == outputRate;

        double cutoff = Math.Min(1.0, (double)outputRate / inputRate) * 0.92;
        _halfWidth = (int)Math.Ceiling(ZeroCrossings / cutoff);
        _taps = 2 * _halfWidth;
        _exactPhases = _outStep <= MaxExactPhases;
        int phases = _exactPhases ? (int)_outStep : QuantizedPhases + 1;
        _table = _passthrough ? [] : BuildTable(phases, cutoff);

        _history = new float[Math.Max(4096, _taps * 4)];
        // Pre-pad with zeros so the first outputs have a full (causal-zero) window.
        _historyStart = -_halfWidth;
        _historyCount = _halfWidth;
    }

    public int InputRate { get; }

    public int OutputRate { get; }

    private float[] BuildTable(int phases, double cutoff)
    {
        var table = new float[phases * _taps];
        double i0Beta = BesselI0(KaiserBeta);
        for (int p = 0; p < phases; p++)
        {
            double frac = _exactPhases ? (double)p / _outStep : (double)p / QuantizedPhases;
            double sum = 0;
            for (int j = 0; j < _taps; j++)
            {
                double t = (j - _halfWidth + 1) - frac;
                double x = t / _halfWidth;
                double window = Math.Abs(x) >= 1 ? 0 : BesselI0(KaiserBeta * Math.Sqrt(1 - x * x)) / i0Beta;
                double v = cutoff * Sinc(cutoff * t) * window;
                table[p * _taps + j] = (float)v;
                sum += v;
            }

            for (int j = 0; j < _taps; j++)
            {
                table[p * _taps + j] = (float)(table[p * _taps + j] / sum);
            }
        }

        return table;
    }

    /// <summary>Resamples a block. The returned span is valid until the next call.</summary>
    public ReadOnlySpan<float> Process(ReadOnlySpan<float> input)
    {
        if (_passthrough)
        {
            return input;
        }

        Append(input);
        long available = _historyStart + _historyCount; // first absolute index not yet received
        int produced = 0;

        while (true)
        {
            long numerator = _outIndex * _inStep;
            long baseIndex = numerator / _outStep;
            long remainder = numerator % _outStep;
            int phase;
            if (_exactPhases)
            {
                phase = (int)remainder;
            }
            else
            {
                phase = (int)((remainder * QuantizedPhases + _outStep / 2) / _outStep);
            }

            long first = baseIndex - _halfWidth + 1;
            long last = baseIndex + _halfWidth;
            if (last >= available)
            {
                break;
            }

            if (produced == _output.Length)
            {
                Array.Resize(ref _output, _output.Length * 2);
            }

            var coeffs = _table.AsSpan(phase * _taps, _taps);
            var window = _history.AsSpan((int)(first - _historyStart), _taps);
            float acc = 0f;
            for (int j = 0; j < coeffs.Length; j++)
            {
                acc += coeffs[j] * window[j];
            }

            _output[produced++] = acc;
            _outIndex++;
        }

        Compact();
        return _output.AsSpan(0, produced);
    }

    private void Append(ReadOnlySpan<float> input)
    {
        int needed = _historyCount + input.Length;
        if (needed > _history.Length)
        {
            Array.Resize(ref _history, Math.Max(needed, _history.Length * 2));
        }

        input.CopyTo(_history.AsSpan(_historyCount));
        _historyCount += input.Length;
    }

    private void Compact()
    {
        long nextBase = _outIndex * _inStep / _outStep;
        long keepFrom = nextBase - _halfWidth + 1;
        int drop = (int)Math.Clamp(keepFrom - _historyStart, 0, _historyCount);
        if (drop == 0)
        {
            return;
        }

        _history.AsSpan(drop, _historyCount - drop).CopyTo(_history);
        _historyCount -= drop;
        _historyStart += drop;
    }

    private static double Sinc(double x) => Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static double BesselI0(double x)
    {
        double sum = 1.0, term = 1.0, half = x / 2.0;
        for (int k = 1; k < 64; k++)
        {
            term *= (half / k) * (half / k);
            sum += term;
            if (term < 1e-14 * sum)
            {
                break;
            }
        }

        return sum;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
