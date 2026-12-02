namespace Translator.Audio.Processing;

/// <summary>
/// Tracks the background-noise level (dBFS) of a stream of short frames: it follows quiet
/// frames quickly and creeps up slowly, so speech bursts barely move it.
/// </summary>
internal sealed class NoiseFloorTracker
{
    public const double MinDb = -90.0;

    private readonly double _fallFactor;
    private readonly double _maxDb;
    private bool _initialized;

    /// <param name="fallFactor">Fraction of the gap closed per frame when the level is below the floor.</param>
    /// <param name="maxDb">Upper clamp so loud steady content never becomes "noise".</param>
    public NoiseFloorTracker(double fallFactor = 0.25, double maxDb = -35.0)
    {
        _fallFactor = fallFactor;
        _maxDb = maxDb;
        FloorDb = MinDb;
    }

    public double FloorDb { get; private set; }

    /// <param name="levelDb">Frame RMS level in dBFS.</param>
    /// <param name="riseDbPerFrame">Maximum upward movement this frame.</param>
    public void Update(double levelDb, double riseDbPerFrame)
    {
        levelDb = Math.Max(levelDb, MinDb);
        if (!_initialized)
        {
            FloorDb = Math.Min(levelDb, _maxDb);
            _initialized = true;
            return;
        }

        if (levelDb < FloorDb)
        {
            FloorDb += (levelDb - FloorDb) * _fallFactor;
        }
        else
        {
            FloorDb += Math.Min(levelDb - FloorDb, riseDbPerFrame);
        }

        FloorDb = Math.Clamp(FloorDb, MinDb, _maxDb);
    }

    public static double ToDb(double rms) => 20.0 * Math.Log10(rms + 1e-9);

    public static double Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        double sum = 0;
        foreach (float s in samples)
        {
            sum += s * s;
        }

        return Math.Sqrt(sum / samples.Length);
    }
}
