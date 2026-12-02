namespace Translator.Audio.Processing;

/// <summary>2nd-order Butterworth high-pass (RBJ biquad, direct form I).</summary>
internal sealed class HighPassFilter
{
    private const float Denormal = 1e-20f;

    private readonly float _b0, _b1, _b2, _a1, _a2;
    private float _x1, _x2, _y1, _y2;

    public HighPassFilter(double cutoffHz, int sampleRate)
    {
        double w0 = 2 * Math.PI * cutoffHz / sampleRate;
        double cos = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * Math.Sqrt(0.5));
        double a0 = 1 + alpha;
        _b0 = (float)((1 + cos) / 2 / a0);
        _b1 = (float)(-(1 + cos) / a0);
        _b2 = _b0;
        _a1 = (float)(-2 * cos / a0);
        _a2 = (float)((1 - alpha) / a0);
    }

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            float x = samples[i];
            float y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2 + Denormal;
            _x2 = _x1;
            _x1 = x;
            _y2 = _y1;
            _y1 = y;
            samples[i] = y;
        }
    }
}
