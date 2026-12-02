using System.Collections.Concurrent;
using NAudio.Wave;
using Translator.Audio;
using Translator.Audio.Processing;
using Translator.Core.Audio;

int failures = 0;

void Check(bool ok, string what)
{
    Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {what}");
    if (!ok)
    {
        failures++;
    }
}

Console.WriteLine("== Resampler ==");
TestResampler();
Console.WriteLine("== Decoder formats ==");
TestDecoderFormats();
Console.WriteLine("== Segmenter (48 kHz stereo synthetic) ==");
TestSegmenter();
Console.WriteLine("== Segmenter force-cut ==");
TestForceCut();
Console.WriteLine("== Devices ==");
TestDevices();
Console.WriteLine("== Live loopback capture ==");
await TestLiveCapture();

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILURE(S)");
return failures == 0 ? 0 : 1;

void TestResampler()
{
    foreach (int rate in new[] { 48000, 44100, 22050, 8000, 96000 })
    {
        var rs = new StreamingResampler(rate, 16000);
        int seconds = 3;
        var outBuf = new List<float>();
        var chunk = new float[rate / 100 + 7]; // odd chunk size on purpose
        long n = 0;
        while (n < (long)rate * seconds)
        {
            int len = (int)Math.Min(chunk.Length, rate * seconds - n);
            for (int i = 0; i < len; i++, n++)
            {
                chunk[i] = 0.5f * MathF.Sin(2 * MathF.PI * 1000f * n / rate);
            }

            outBuf.AddRange(rs.Process(chunk.AsSpan(0, len)).ToArray());
        }

        long expected = 16000L * seconds;
        bool lengthOk = Math.Abs(outBuf.Count - expected) <= 40; // filter latency only
        // Measure amplitude and frequency in the steady-state middle.
        var mid = outBuf.Skip(4000).Take(32000).ToArray();
        float peak = mid.Max(Math.Abs);
        int crossings = 0;
        for (int i = 1; i < mid.Length; i++)
        {
            if (mid[i - 1] < 0 && mid[i] >= 0)
            {
                crossings++;
            }
        }

        double freq = crossings / (mid.Length / 16000.0);
        Check(lengthOk && Math.Abs(peak - 0.5f) < 0.02f && Math.Abs(freq - 1000) < 5,
            $"{rate} Hz -> 16 kHz: len {outBuf.Count}/{expected}, peak {peak:F3}, freq {freq:F1} Hz");
    }

    // Anti-aliasing: a 12 kHz tone at 48 kHz must be removed (would alias to 4 kHz).
    var aa = new StreamingResampler(48000, 16000);
    var tone = Enumerable.Range(0, 48000).Select(i => 0.5f * MathF.Sin(2 * MathF.PI * 12000f * i / 48000)).ToArray();
    var o = aa.Process(tone).ToArray();
    float aliasPeak = o.Skip(1000).Take(10000).Max(Math.Abs);
    Check(aliasPeak < 0.005f, $"12 kHz tone suppressed: residual peak {aliasPeak:F5}");

    // Long-stream drift: 1 hour of 44.1 kHz in 10 ms chunks must give exactly 1 h of 16 kHz (+- latency).
    var longRs = new StreamingResampler(44100, 16000);
    var block = new float[441];
    long total = 0;
    for (int i = 0; i < 360000; i++)
    {
        total += longRs.Process(block).Length;
    }

    Check(Math.Abs(total - 16000L * 3600) <= 40, $"1 h @44.1k -> {total} samples (expected {16000L * 3600})");
}

void TestDecoderFormats()
{
    // 16-bit stereo 44.1k, 24-bit mono 48k, 32-bit int, float extensible 6ch: decode a DC value.
    var formats = new (WaveFormat fmt, Func<float, byte[]> enc)[]
    {
        (new WaveFormat(44100, 16, 2), v => BitConverter.GetBytes((short)(v * 32767))),
        (new WaveFormat(48000, 24, 1), v => BitConverter.GetBytes((int)(v * 8388607)).Take(3).ToArray()),
        (new WaveFormat(48000, 32, 1), v => BitConverter.GetBytes((int)(v * 2147483647))),
        (new WaveFormatExtensible(48000, 32, 6), v => BitConverter.GetBytes(v)),
    };

    foreach (var (fmt, enc) in formats)
    {
        var dec = new SampleDecoder(fmt);
        var bytes = new List<byte>();
        for (int i = 0; i < 100; i++)
        {
            for (int c = 0; c < fmt.Channels; c++)
            {
                bytes.AddRange(enc(-0.25f));
            }
        }

        // Feed in two uneven pieces to exercise the partial-frame remainder path.
        var all = bytes.ToArray();
        var a = dec.Decode(all.AsSpan(0, 37)).ToArray();
        var b = dec.Decode(all.AsSpan(37)).ToArray();
        var res = a.Concat(b).ToArray();
        Check(res.Length == 100 && res.All(x => Math.Abs(x + 0.25f) < 1e-3f),
            $"{fmt.Encoding} {fmt.BitsPerSample}-bit {fmt.Channels}ch: {res.Length} samples, first {res.FirstOrDefault():F4}");
    }
}

byte[] BuildSynthetic48kStereo(double silence1, double speech, double silence2, int seed = 1)
{
    const int rate = 48000;
    var rnd = new Random(seed);
    int total = (int)((silence1 + speech + silence2) * rate);
    var bytes = new byte[total * 2 * 4];
    for (int i = 0; i < total; i++)
    {
        double t = (double)i / rate;
        float v = 0f;
        // Faint background noise everywhere (~ -66 dBFS).
        v += (float)((rnd.NextDouble() * 2 - 1) * 0.0008);
        if (t >= silence1 && t < silence1 + speech)
        {
            double env = 0.55 + 0.45 * Math.Sin(2 * Math.PI * 4 * t); // syllable-rate modulation
            double tones = Math.Sin(2 * Math.PI * 220 * t) + 0.5 * Math.Sin(2 * Math.PI * 660 * t) + 0.3 * Math.Sin(2 * Math.PI * 1800 * t);
            double noise = rnd.NextDouble() * 2 - 1;
            v += (float)(env * (0.12 * tones + 0.08 * noise));
        }

        BitConverter.TryWriteBytes(bytes.AsSpan(i * 8), v);
        BitConverter.TryWriteBytes(bytes.AsSpan(i * 8 + 4), v * 0.9f);
    }

    return bytes;
}

List<SpeechSegment> RunPipeline(byte[] bytes, AudioCaptureOptions options, AudioDeviceKind kind, List<(float, bool)>? levels = null)
{
    var segments = new List<SpeechSegment>();
    long id = 0;
    var converter = new AudioConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
    var pipeline = new AudioProcessingPipeline(kind, options, () => ++id, segments.Add,
        (l, s) => levels?.Add((l, s)));
    int chunk = 480 * 8; // 10 ms of 48k stereo float
    for (int off = 0; off < bytes.Length; off += chunk)
    {
        pipeline.Process(converter.Convert(bytes.AsSpan(off, Math.Min(chunk, bytes.Length - off))));
    }

    pipeline.Flush();
    return segments;
}

void TestSegmenter()
{
    var bytes = BuildSynthetic48kStereo(1.0, 2.0, 1.0);
    var options = new AudioCaptureOptions { PartialIntervalMs = 500, EndOfSpeechSilenceMs = 600 };
    foreach (var kind in new[] { AudioDeviceKind.SystemLoopback, AudioDeviceKind.Microphone })
    {
        var levels = new List<(float, bool)>();
        var segs = RunPipeline(bytes, options, kind, levels);
        var finals = segs.Where(s => s.IsFinal).ToList();
        var partials = segs.Where(s => !s.IsFinal).ToList();
        Console.WriteLine($"  {kind}: {segs.Count} segments: " + string.Join(", ", segs.Select(s => $"#{s.Id}{(s.IsFinal ? "F" : "p")}={s.Duration.TotalMilliseconds:F0}ms")));
        Check(finals.Count == 1, $"{kind}: exactly one final segment");
        if (finals.Count == 1)
        {
            var f = finals[0];
            Check(f.Duration.TotalSeconds is > 1.9 and < 2.7, $"{kind}: final duration {f.Duration.TotalSeconds:F2}s ~2s (incl. pre-roll/tail)");
            Check(partials.Count >= 2 && partials.All(p => p.Id == f.Id), $"{kind}: {partials.Count} partials share the final id");
            Check(partials.Zip(partials.Skip(1)).All(p => p.Second.Samples.Length > p.First.Samples.Length)
                  && partials.All(p => p.Samples.Length <= f.Samples.Length), $"{kind}: partials grow monotonically");
            Check(f.Samples.All(float.IsFinite) && f.Samples.Max(Math.Abs) <= 1f, $"{kind}: samples finite and in range");
        }

        // 4 s of audio -> ~80 level events.
        Check(levels.Count is >= 75 and <= 85, $"{kind}: {levels.Count} level events for 4 s (~20/s)");
        Check(levels.Any(l => l.Item2) && levels.Take(15).All(l => !l.Item2), $"{kind}: IsSpeech only during speech");
    }

    // Too-short burst (150 ms) must be ignored.
    var shortBytes = BuildSynthetic48kStereo(1.0, 0.15, 1.0, seed: 7);
    var shortSegs = RunPipeline(shortBytes, options, AudioDeviceKind.SystemLoopback);
    Check(shortSegs.Count == 0, $"150 ms burst ignored ({shortSegs.Count} segments)");

    // Pure silence -> nothing.
    var silence = new byte[48000 * 8 * 3];
    Check(RunPipeline(silence, options, AudioDeviceKind.SystemLoopback).Count == 0, "silence produces no segments");
}

void TestForceCut()
{
    var bytes = BuildSynthetic48kStereo(0.5, 7.0, 1.0, seed: 3);
    var options = new AudioCaptureOptions { MaxSegmentMs = 3000, PartialIntervalMs = 1000 };
    var segs = RunPipeline(bytes, options, AudioDeviceKind.SystemLoopback);
    var finals = segs.Where(s => s.IsFinal).ToList();
    Console.WriteLine("  " + string.Join(", ", finals.Select(s => $"#{s.Id}={s.Duration.TotalMilliseconds:F0}ms")));
    Check(finals.Count >= 3 && finals.All(f => f.Duration.TotalMilliseconds <= 3000), $"long speech force-cut into {finals.Count} finals <= 3 s");
    Check(finals.Select(f => f.Id).Distinct().Count() == finals.Count && finals.Zip(finals.Skip(1)).All(p => p.Second.Id > p.First.Id), "ids unique and increasing");
    double total = finals.Sum(f => f.Duration.TotalSeconds);
    Check(total is > 6.8 and < 8.0, $"no audio lost across cuts (total {total:F2}s)");
}

void TestDevices()
{
    using var svc = new AudioDeviceService();
    foreach (var kind in new[] { AudioDeviceKind.Microphone, AudioDeviceKind.SystemLoopback })
    {
        var list = svc.GetDevices(kind);
        var def = svc.GetDefault(kind);
        Console.WriteLine($"  {kind}: {list.Count} device(s), default = {def?.Name ?? "(none)"}");
        foreach (var d in list)
        {
            Console.WriteLine($"    {(d.IsDefault ? "*" : " ")} {d.Name}");
        }

        Check(def is null || list.Any(d => d.Id == def.Id && d.IsDefault), $"{kind}: default is in list and flagged");
    }
}

async Task TestLiveCapture()
{
    await using var capture = new AudioCaptureService();
    var levels = new ConcurrentBag<AudioLevelEventArgs>();
    var statuses = new ConcurrentQueue<AudioStatusEventArgs>();
    var segments = new ConcurrentBag<SpeechSegment>();
    capture.LevelChanged += (_, e) => levels.Add(e);
    capture.StatusChanged += (_, e) => statuses.Enqueue(e);
    capture.SegmentReady += (_, e) => segments.Add(e);

    try
    {
        await capture.StartAsync(new AudioCaptureOptions { Source = CaptureSource.System });
    }
    catch (InvalidOperationException ex)
    {
        Console.WriteLine($"  (no render device available, live test skipped: {ex.Message})");
        return;
    }

    Check(capture.IsRunning, "IsRunning after StartAsync");
    await Task.Delay(3000);

    // Restart while running.
    await capture.StartAsync(new AudioCaptureOptions { Source = CaptureSource.System, Sensitivity = 0.8f });
    Check(capture.IsRunning, "restart while running keeps running");
    await Task.Delay(3000);

    await capture.StopAsync();
    await capture.StopAsync(); // idempotent
    Check(!capture.IsRunning, "stopped");

    int count = levels.Count;
    Console.WriteLine($"  levels: {count} in ~6 s, max {levels.Select(l => l.Level).DefaultIfEmpty().Max():F3}; segments: {segments.Count}");
    Console.WriteLine("  statuses: " + string.Join(" -> ", statuses.Select(s => $"{s.Status}{(s.Kind is null ? "" : $"({s.Kind})")}")));
    Check(count is > 80 and < 160, $"levels arrive at ~20/s even during loopback silence ({count})");
    Check(statuses.Count(s => s.Status == AudioCaptureStatus.Running) == 2 && statuses.Last().Status == AudioCaptureStatus.Stopped
          && !statuses.Any(s => s.Status == AudioCaptureStatus.Error), "status sequence Running, Running, Stopped; no errors");

    // Both sources (microphone may be absent on this machine).
    try
    {
        levels.Clear();
        await capture.StartAsync(new AudioCaptureOptions { Source = CaptureSource.Both });
        await Task.Delay(1500);
        await capture.StopAsync();
        int mic = levels.Count(l => l.Kind == AudioDeviceKind.Microphone);
        int sys = levels.Count(l => l.Kind == AudioDeviceKind.SystemLoopback);
        Check(mic > 15 && sys > 15, $"Both: levels from both sources (mic {mic}, system {sys})");
    }
    catch (InvalidOperationException ex)
    {
        Console.WriteLine($"  Both: microphone unavailable ({ex.Message}) - reported cleanly");
        Check(!capture.IsRunning, "Both: failed start leaves service stopped");
    }
}
