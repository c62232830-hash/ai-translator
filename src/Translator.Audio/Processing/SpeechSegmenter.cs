using Translator.Core.Audio;

namespace Translator.Audio.Processing;

/// <summary>
/// Energy-based VAD with an adaptive noise floor plus utterance segmentation for one source.
/// Consumes 16 kHz mono float audio in arbitrary block sizes and emits partial/final
/// <see cref="SpeechSegment"/>s and ~20 Hz level updates. Memory is bounded by MaxSegmentMs.
/// Not thread-safe: feed it from a single thread.
/// </summary>
internal sealed class SpeechSegmenter
{
    public const int FrameSamples = AudioConverter.TargetSampleRate / 100; // 10 ms
    private const int FrameMs = 10;
    private const int PreRollFrames = 25;          // 250 ms kept before the onset
    private const int OnsetFrames = 3;             // 30 ms of speech starts an utterance
    private const int MinSpeechFrames = 30;        // utterances with < 300 ms of speech are dropped
    private const int TailFrames = 20;             // keep up to 200 ms of trailing silence
    private const int HangoverFrames = 10;         // IsSpeech stays on 100 ms after the last speech frame
    private const int LevelEveryFrames = 5;        // 50 ms -> 20 level events per second
    private const int CutSearchFrames = 150;       // look back up to 1.5 s for the quietest cut point
    private const double ContinueHysteresisDb = 3.0;
    private const double FloorRiseIdle = 0.03;     // dB per frame (3 dB/s) outside speech
    private const double FloorRiseSpeech = 0.005;  // dB per frame (0.5 dB/s) during speech
    private const float LevelDecay = 0.7f;

    private readonly AudioDeviceKind _source;
    private readonly Func<long> _nextId;
    private readonly Action<SpeechSegment> _onSegment;
    private readonly Action<float, bool>? _onLevel;
    private readonly Func<DateTime> _clock;

    private readonly double _marginDb;
    private readonly double _absoluteMinDb;
    private readonly int _endSilenceFrames;
    private readonly int _maxFrames;
    private readonly int _partialIntervalFrames;
    private readonly NoiseFloorTracker _floor = new();

    private readonly float[] _frame = new float[FrameSamples];
    private int _frameFill;

    // Pre-roll ring (frames before an utterance starts).
    private const int RingFrames = PreRollFrames + OnsetFrames;
    private readonly float[] _ring = new float[RingFrames * FrameSamples];
    private readonly float[] _ringDb = new float[RingFrames];
    private int _ringHead;   // next frame slot to write
    private int _ringCount;

    // Current utterance (fixed capacity).
    private readonly float[] _utt;
    private readonly float[] _uttDb;
    private readonly bool[] _uttSpeech;
    private int _uttFrames;
    private bool _inUtterance;
    private long _uttId;
    private DateTime _uttStartUtc;
    private int _speechFrames;
    private int _silenceRun;
    private int _lastPartialFrames;
    private bool _partialEmitted;

    private int _onsetRun;
    private int _hangover;
    private int _levelFrames;
    private float _levelPeak;
    private float _smoothedLevel;

    public SpeechSegmenter(
        AudioDeviceKind source,
        float sensitivity,
        int endOfSpeechSilenceMs,
        int maxSegmentMs,
        int partialIntervalMs,
        Func<long> nextId,
        Action<SpeechSegment> onSegment,
        Action<float, bool>? onLevel = null,
        Func<DateTime>? clock = null)
    {
        _source = source;
        _nextId = nextId ?? throw new ArgumentNullException(nameof(nextId));
        _onSegment = onSegment ?? throw new ArgumentNullException(nameof(onSegment));
        _onLevel = onLevel;
        _clock = clock ?? (() => DateTime.UtcNow);

        double s = Math.Clamp(sensitivity, 0f, 1f);
        _marginDb = 16.0 - 10.0 * s;        // 16 dB (deaf) .. 6 dB (sensitive) above the noise floor
        _absoluteMinDb = -42.0 - 20.0 * s;  // never trigger below -42 .. -62 dBFS
        _endSilenceFrames = Math.Max(5, endOfSpeechSilenceMs / FrameMs);
        _maxFrames = Math.Max(MinSpeechFrames * 2, maxSegmentMs / FrameMs);
        _partialIntervalFrames = partialIntervalMs <= 0 ? 0 : Math.Max(10, partialIntervalMs / FrameMs);

        int capacity = _maxFrames + 1;
        _utt = new float[capacity * FrameSamples];
        _uttDb = new float[capacity];
        _uttSpeech = new bool[capacity];
    }

    /// <summary>True while an utterance is open.</summary>
    public bool InUtterance => _inUtterance;

    public void Process(ReadOnlySpan<float> samples)
    {
        while (!samples.IsEmpty)
        {
            int n = Math.Min(FrameSamples - _frameFill, samples.Length);
            samples[..n].CopyTo(_frame.AsSpan(_frameFill));
            _frameFill += n;
            samples = samples[n..];
            if (_frameFill == FrameSamples)
            {
                _frameFill = 0;
                ProcessFrame(_frame);
            }
        }
    }

    /// <summary>Finalizes the open utterance (if it qualifies), e.g. on stop or device loss.</summary>
    public void Flush()
    {
        if (_inUtterance)
        {
            CloseUtterance();
        }

        _frameFill = 0;
        _onsetRun = 0;
        _hangover = 0;
    }

    private void ProcessFrame(ReadOnlySpan<float> frame)
    {
        double rms = NoiseFloorTracker.Rms(frame);
        double db = NoiseFloorTracker.ToDb(rms);
        float peak = 0f;
        foreach (float v in frame)
        {
            peak = Math.Max(peak, Math.Abs(v));
        }

        double threshold = Math.Max(_floor.FloorDb + _marginDb, _absoluteMinDb);
        if (_inUtterance)
        {
            threshold -= ContinueHysteresisDb;
        }

        bool isSpeech = db > threshold;
        _floor.Update(db, isSpeech || _inUtterance ? FloorRiseSpeech : FloorRiseIdle);
        _hangover = isSpeech ? HangoverFrames : Math.Max(0, _hangover - 1);

        if (!_inUtterance)
        {
            PushRing(frame, (float)db);
            _onsetRun = isSpeech ? _onsetRun + 1 : 0;
            if (_onsetRun >= OnsetFrames)
            {
                StartUtterance();
            }
        }
        else
        {
            AppendFrame(frame, (float)db, isSpeech);
            if (isSpeech)
            {
                _speechFrames++;
                _silenceRun = 0;
            }
            else
            {
                _silenceRun++;
            }

            if (_silenceRun >= _endSilenceFrames)
            {
                CloseUtterance();
            }
            else if (_uttFrames >= _maxFrames)
            {
                ForceCut();
            }
            else
            {
                MaybeEmitPartial();
            }
        }

        ReportLevel(peak);
    }

    private void ReportLevel(float framePeak)
    {
        _levelPeak = Math.Max(_levelPeak, framePeak);
        if (++_levelFrames < LevelEveryFrames)
        {
            return;
        }

        _smoothedLevel = Math.Clamp(Math.Max(_levelPeak, _smoothedLevel * LevelDecay), 0f, 1f);
        _levelFrames = 0;
        _levelPeak = 0f;
        _onLevel?.Invoke(_smoothedLevel, _inUtterance || _hangover > 0);
    }

    private void PushRing(ReadOnlySpan<float> frame, float db)
    {
        frame.CopyTo(_ring.AsSpan(_ringHead * FrameSamples, FrameSamples));
        _ringDb[_ringHead] = db;
        _ringHead = (_ringHead + 1) % RingFrames;
        _ringCount = Math.Min(_ringCount + 1, RingFrames);
    }

    private void StartUtterance()
    {
        _inUtterance = true;
        _uttId = _nextId();
        _uttFrames = 0;
        int start = (_ringHead - _ringCount + RingFrames) % RingFrames;
        for (int i = 0; i < _ringCount; i++)
        {
            int slot = (start + i) % RingFrames;
            bool speech = i >= _ringCount - _onsetRun;
            AppendFrame(_ring.AsSpan(slot * FrameSamples, FrameSamples), _ringDb[slot], speech);
        }

        _ringCount = 0;
        _ringHead = 0;
        _speechFrames = _onsetRun;
        _silenceRun = 0;
        _lastPartialFrames = 0;
        _partialEmitted = false;
        _uttStartUtc = _clock() - TimeSpan.FromMilliseconds(_uttFrames * FrameMs);
        _onsetRun = 0;
    }

    private void AppendFrame(ReadOnlySpan<float> frame, float db, bool speech)
    {
        frame.CopyTo(_utt.AsSpan(_uttFrames * FrameSamples, FrameSamples));
        _uttDb[_uttFrames] = db;
        _uttSpeech[_uttFrames] = speech;
        _uttFrames++;
    }

    private void MaybeEmitPartial()
    {
        // Only on speech frames: a partial never ends in silence the final will trim away,
        // so partials are always prefixes of (or equal to) the final segment.
        if (_partialIntervalFrames == 0 || _speechFrames < MinSpeechFrames || _silenceRun > 0)
        {
            return;
        }

        if (_uttFrames - _lastPartialFrames >= _partialIntervalFrames)
        {
            _lastPartialFrames = _uttFrames;
            _partialEmitted = true;
            Emit(_uttFrames, isFinal: false);
        }
    }

    private void CloseUtterance()
    {
        int trailing = Math.Max(0, _silenceRun - TailFrames);
        int keep = Math.Max(0, _uttFrames - trailing);
        if (_speechFrames >= MinSpeechFrames || _partialEmitted)
        {
            Emit(keep, isFinal: true);
        }

        // Seed the pre-roll ring with the most recent (silent) audio for the next onset.
        _ringCount = 0;
        _ringHead = 0;
        for (int f = Math.Max(0, _uttFrames - PreRollFrames); f < _uttFrames; f++)
        {
            PushRing(_utt.AsSpan(f * FrameSamples, FrameSamples), _uttDb[f]);
        }

        _inUtterance = false;
        _uttFrames = 0;
        _speechFrames = 0;
        _silenceRun = 0;
        _onsetRun = 0;
    }

    private void ForceCut()
    {
        // Cut right after the quietest frame of the recent past to avoid splitting a word.
        int searchFrom = Math.Max(_uttFrames / 2, _uttFrames - CutSearchFrames);
        int quietest = _uttFrames - 1;
        float minDb = float.MaxValue;
        for (int f = searchFrom; f < _uttFrames; f++)
        {
            if (_uttDb[f] <= minDb)
            {
                minDb = _uttDb[f];
                quietest = f;
            }
        }

        int cut = quietest + 1;
        Emit(cut, isFinal: true);

        int remainder = _uttFrames - cut;
        Array.Copy(_utt, cut * FrameSamples, _utt, 0, remainder * FrameSamples);
        Array.Copy(_uttDb, cut, _uttDb, 0, remainder);
        Array.Copy(_uttSpeech, cut, _uttSpeech, 0, remainder);
        _uttFrames = remainder;

        _speechFrames = 0;
        _silenceRun = 0;
        for (int f = 0; f < remainder; f++)
        {
            if (_uttSpeech[f])
            {
                _speechFrames++;
                _silenceRun = 0;
            }
            else
            {
                _silenceRun++;
            }
        }

        _uttId = _nextId();
        _uttStartUtc = _clock() - TimeSpan.FromMilliseconds(remainder * FrameMs);
        _lastPartialFrames = 0;
        _partialEmitted = false;
    }

    private void Emit(int frames, bool isFinal)
    {
        var samples = _utt.AsSpan(0, frames * FrameSamples).ToArray();
        _onSegment(new SpeechSegment
        {
            Id = _uttId,
            Samples = samples,
            Source = _source,
            IsFinal = isFinal,
            StartedAtUtc = _uttStartUtc,
        });
    }
}
