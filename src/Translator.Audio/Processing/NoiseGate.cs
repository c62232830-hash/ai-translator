namespace Translator.Audio.Processing;

/// <summary>
/// Gentle downward expander driven by an adaptive noise floor: blocks close to the floor are
/// attenuated (not muted) so steady background hiss is reduced without chopping word tails.
/// Operates on 10 ms blocks at 16 kHz.
/// </summary>
internal sealed class NoiseGate
{
    private const int BlockSize = AudioConverter.TargetSampleRate / 100;
    private const double OpenMarginDb = 9.0;
    private const float ClosedGain = 0.2f;          // about -14 dB
    private const int HoldBlocks = 15;              // 150 ms
    private const double RiseDbPerBlock = 0.02;     // 2 dB/s

    private readonly NoiseFloorTracker _floor = new(0.25, -40.0);
    private readonly float _attackCoef;
    private readonly float _releaseCoef;
    private readonly float[] _block = new float[BlockSize];
    private int _blockFill;
    private int _hold;
    private float _gain = 1f;
    private float _target = 1f;

    public NoiseGate()
    {
        _attackCoef = (float)(1 - Math.Exp(-1.0 / (0.003 * AudioConverter.TargetSampleRate)));
        _releaseCoef = (float)(1 - Math.Exp(-1.0 / (0.120 * AudioConverter.TargetSampleRate)));
    }

    /// <summary>Processes samples in place. Gain decisions are made per 10 ms block using the previous block.</summary>
    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            float x = samples[i];
            _block[_blockFill++] = x;
            if (_blockFill == BlockSize)
            {
                _blockFill = 0;
                UpdateTarget();
            }

            float coef = _target > _gain ? _attackCoef : _releaseCoef;
            _gain += (_target - _gain) * coef;
            samples[i] = x * _gain;
        }
    }

    private void UpdateTarget()
    {
        double db = NoiseFloorTracker.ToDb(NoiseFloorTracker.Rms(_block));
        bool open = db > _floor.FloorDb + OpenMarginDb;
        _floor.Update(db, open ? RiseDbPerBlock / 4 : RiseDbPerBlock);

        if (open)
        {
            _hold = HoldBlocks;
            _target = 1f;
        }
        else if (_hold > 0)
        {
            _hold--;
        }
        else
        {
            _target = ClosedGain;
        }
    }
}
