namespace Translator.Recognition;

internal static class AudioMath
{
    /// <summary>RMS level in dBFS (−∞ for digital silence is reported as −120).</summary>
    public static double RmsDb(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return -120;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        var rms = Math.Sqrt(sum / samples.Length);
        return rms <= 1e-6 ? -120 : 20 * Math.Log10(rms);
    }

    /// <summary>
    /// Returns the samples padded with silence to at least <paramref name="minSamples"/>:
    /// a short lead-in of <paramref name="leadingSamples"/> and the rest appended after the speech.
    /// </summary>
    public static float[] PadToMinimum(float[] samples, int minSamples, int leadingSamples)
    {
        if (samples.Length >= minSamples) return samples;
        var padded = new float[minSamples];
        var lead = Math.Min(leadingSamples, minSamples - samples.Length);
        samples.CopyTo(padded, lead);
        return padded;
    }
}
