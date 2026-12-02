using System.Diagnostics;
using System.Text;
using Recognition.Smoke;
using Translator.Core.Audio;
using Translator.Core.Recognition;
using Translator.Recognition;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"  [{(ok ? "OK" : "FAIL")}] {what}");
    if (!ok) failures++;
}

// --cpu-only: only the UseGpu=false path in a fresh process (CPU-only native library is loaded).
var cpuOnly = args.Contains("--cpu-only");
var skipGpu = cpuOnly;
var skipDownload = cpuOnly || args.Contains("--no-download");
var skipCpu = args.Contains("--no-cpu");
if (args.Contains("--native-log")) Whisper.net.Logger.LogProvider.AddConsoleLogging(Whisper.net.Logger.WhisperLogLevel.Debug);

// ---------------------------------------------------------------- 1. Installed model
Console.WriteLine("== 1. Recommended model");
var manager = new ModelManager();
const string modelId = ModelCatalog.RecommendedModelId;
Console.WriteLine($"  Dir: {manager.ModelsDirectory}");
Check(manager.IsInstalled(modelId), $"{modelId} installed (size matches catalog)");
var sw = Stopwatch.StartNew();
var hashOk = await manager.VerifyAsync(modelId);
Check(hashOk, $"{modelId} SHA-256 matches catalog ({sw.ElapsedMilliseconds} ms)");
var modelPath = manager.GetModelPath(modelId);

// ---------------------------------------------------------------- 2. Transcript filter
Console.WriteLine("== 2. Transcript filter");
Check(TranscriptFilter.Clean("Субтитры сделал DimaTorzok") is null, "DimaTorzok credit -> null");
Check(TranscriptFilter.Clean("Продолжение следует...") is null, "'Продолжение следует...' -> null");
Check(TranscriptFilter.Clean("[Music]") is null, "[Music] -> null");
Check(TranscriptFilter.Clean("(музыка)") is null, "(музыка) -> null");
Check(TranscriptFilter.Clean(" ... !!! ") is null, "punctuation only -> null");
Check(TranscriptFilter.Clean("Привет, как дела? Редактор субтитров А.Синецкая Корректор А.Кулакова") == "Привет, как дела?",
    "credit suffix stripped from real speech");
Check(TranscriptFilter.Clean("I mean I mean I mean I mean I mean that's fine") == "I mean that's fine", "word loop collapsed");
Check(TranscriptFilter.Clean("Hello there. Hello there. Hello there.") == "Hello there.", "sentence loop collapsed");
Check(TranscriptFilter.Clean("  Hello   (laughs)  world  ") == "Hello world", "whitespace + sound annotation");
Check(TranscriptFilter.Clean("He said (quietly) no.") == "He said (quietly) no.", "non-sound parentheses kept");

// ---------------------------------------------------------------- 3. Test audio
Console.WriteLine("== 3. Windows TTS voices");
var voices = TtsAudio.InstalledVoices();
foreach (var v in voices) Console.WriteLine($"  {v.Name} ({v.Culture.Name})");
var en = voices.FirstOrDefault(v => v.Culture.TwoLetterISOLanguageName == "en");
var ru = voices.FirstOrDefault(v => v.Culture.TwoLetterISOLanguageName == "ru");
if (en.Name is null)
{
    Console.WriteLine("No English voice installed — cannot run speech tests.");
    return 1;
}
var english = TtsAudio.Synthesize("Hello, my name is John. Today we are testing a real-time translator.", en.Name);
var englishLong = TtsAudio.Synthesize(
    "The weather is beautiful today, so we decided to walk to the park and have lunch near the lake.", en.Name);
var shortWord = TtsAudio.TrimSilence(TtsAudio.Synthesize("Yes.", en.Name));
var russian = ru.Name is null ? null : TtsAudio.Synthesize("Привет, меня зовут Иван. Сегодня мы тестируем переводчик.", ru.Name);
Console.WriteLine($"  english {english.Length / 16000.0:F2}s, long {englishLong.Length / 16000.0:F2}s, short {shortWord.Length / 16000.0:F2}s, " +
                  (russian is null ? "no Russian voice installed (Russian TTS test skipped)" : $"russian {russian.Length / 16000.0:F2}s"));

var segmentId = 0L;
SpeechSegment Seg(float[] samples) => new() { Id = ++segmentId, Samples = samples, Source = AudioDeviceKind.SystemLoopback, IsFinal = true };

static void Print(string label, RecognitionResult? r) => Console.WriteLine(r is null
    ? $"  {label}: <null>"
    : $"  {label}: \"{r.Text}\" lang={r.Language} conf={r.Confidence:F2} audio={r.AudioDuration.TotalSeconds:F2}s time={r.ProcessingTime.TotalMilliseconds:F0} ms");

// ---------------------------------------------------------------- 4. GPU path
Console.WriteLine("== 4. WhisperRecognizer, UseGpu=true, language=auto");
if (!skipGpu)
await using (var gpu = new WhisperRecognizer())
{
    sw.Restart();
    await gpu.LoadAsync(new RecognizerOptions { ModelPath = modelPath, UseGpu = true, Language = "auto" });
    Console.WriteLine($"  Load: {sw.ElapsedMilliseconds} ms, Backend={gpu.Backend}, Device={gpu.GpuDevice ?? "-"}, " +
                      $"Fallback={gpu.GpuFallbackReason ?? "-"}, Library={Whisper.net.LibraryLoader.RuntimeOptions.LoadedLibrary}");

    sw.Restart();
    await gpu.LoadAsync(new RecognizerOptions { ModelPath = modelPath, UseGpu = true, Language = "auto" });
    Check(sw.ElapsedMilliseconds < 50, $"repeated LoadAsync is a no-op ({sw.ElapsedMilliseconds} ms)");

    var cold = await gpu.RecognizeAsync(Seg(english));
    Print("cold ", cold);
    var warm = await gpu.RecognizeAsync(Seg(english));
    Print("warm ", warm);
    var warm2 = await gpu.RecognizeAsync(Seg(englishLong));
    Print("warm2", warm2);
    Check(cold?.Text.Contains("John", StringComparison.OrdinalIgnoreCase) == true, "English text recognized");
    Check(cold?.Language == "en", "auto-detected language = en");
    Check(warm2?.Text.Contains("park", StringComparison.OrdinalIgnoreCase) == true, "long sentence recognized");

    var shortResult = await gpu.RecognizeAsync(Seg(shortWord));
    Print("short", shortResult);
    Check(shortWord.Length < 16000 && shortResult?.Text.Contains("yes", StringComparison.OrdinalIgnoreCase) == true,
        "sub-second input padded and recognized");

    var silence = await gpu.RecognizeAsync(Seg(new float[16000 * 2]));
    Print("silence", silence);
    Check(silence is null, "pure silence -> null");

    var noise = await gpu.RecognizeAsync(Seg(TtsAudio.Noise(2, 0.01f)));
    Print("noise", noise);
    Check(noise is null, "low white noise -> null");

    var concurrent = await Task.WhenAll(
        gpu.RecognizeAsync(Seg(english)), gpu.RecognizeAsync(Seg(englishLong)), gpu.RecognizeAsync(Seg(english)));
    Check(concurrent.All(r => r is not null), "3 concurrent RecognizeAsync calls serialized correctly");

    if (russian is not null)
    {
        var ruAuto = await gpu.RecognizeAsync(Seg(russian));
        Print("ru auto", ruAuto);
        Check(ruAuto?.Language == "ru", "auto-detected language = ru");
    }

    await gpu.LoadAsync(new RecognizerOptions { ModelPath = modelPath, UseGpu = true, Language = "en" });
    var forced = await gpu.RecognizeAsync(Seg(english));
    Print("forced en", forced);
    Check(forced?.Language == "en", "forced language reported");

    var latencies = new List<double>();
    for (var i = 0; i < 5; i++)
        latencies.Add((await gpu.RecognizeAsync(Seg(english)))!.ProcessingTime.TotalMilliseconds);
    Console.WriteLine($"  warm latency over 5 runs ({english.Length / 16000.0:F1}s audio): " +
                      $"min {latencies.Min():F0} ms, avg {latencies.Average():F0} ms, max {latencies.Max():F0} ms");
}

// ---------------------------------------------------------------- 5. CPU path
if (!skipCpu)
{
    Console.WriteLine("== 5. WhisperRecognizer, UseGpu=false");
    await using var cpu = new WhisperRecognizer();
    sw.Restart();
    await cpu.LoadAsync(new RecognizerOptions { ModelPath = modelPath, UseGpu = false, Language = "auto" });
    Console.WriteLine($"  Load: {sw.ElapsedMilliseconds} ms, Backend={cpu.Backend}");
    Console.WriteLine($"  Native: {Whisper.net.WhisperFactory.GetRuntimeInfo()}");
    Check(cpu.Backend == "CPU", "backend reported as CPU");
    var r1 = await cpu.RecognizeAsync(Seg(english));
    Print("cpu cold", r1);
    var r2 = await cpu.RecognizeAsync(Seg(english));
    Print("cpu warm", r2);
    Check(r2?.Text.Contains("John", StringComparison.OrdinalIgnoreCase) == true, "CPU recognition works");
    await cpu.LoadAsync(new RecognizerOptions { ModelPath = modelPath, UseGpu = false, Language = "en" });
    Print("cpu forced en", await cpu.RecognizeAsync(Seg(english)));
}

// ---------------------------------------------------------------- 6. ModelManager download flow
if (!skipDownload)
{
    Console.WriteLine("== 6. ModelManager download (tiny) with cancel + resume");
    var temp = Path.Combine(Path.GetTempPath(), "rt-models-" + Guid.NewGuid().ToString("N")[..8]);
    var mm = new ModelManager(temp);
    try
    {
        var tiny = mm.Catalog.Single(m => m.Id == "tiny");
        var partPath = mm.GetModelPath("tiny") + ".part";
        var reports = 0;
        DownloadProgress? last = null;
        var progress = new SyncProgress<DownloadProgress>(p => { reports++; last = p; });

        using (var cts = new CancellationTokenSource())
        {
            var cancelAt = new SyncProgress<DownloadProgress>(p =>
            {
                reports++;
                last = p;
                if (p.BytesReceived > 20_000_000) cts.Cancel();
            });
            sw.Restart();
            try
            {
                await mm.DownloadAsync("tiny", cancelAt, cts.Token);
                Check(false, "download should have been cancelled");
            }
            catch (OperationCanceledException)
            {
                var partial = new FileInfo(partPath).Length;
                Console.WriteLine($"  cancelled after {sw.ElapsedMilliseconds} ms at {partial / 1e6:F1} MB, " +
                                  $"speed {last!.BytesPerSecond / 1e6:F1} MB/s, {reports} progress reports");
                Check(partial > 0 && partial < tiny.SizeBytes, "partial file kept for resume");
                Check(!mm.IsInstalled("tiny"), "not installed after cancel");
            }
        }

        var resumeFrom = new FileInfo(partPath).Length;
        long firstReported = -1;
        var resumeProgress = new SyncProgress<DownloadProgress>(p => { if (firstReported < 0) firstReported = p.BytesReceived; last = p; reports++; });
        sw.Restart();
        reports = 0;
        await mm.DownloadAsync("tiny", resumeProgress);
        Console.WriteLine($"  resumed from {resumeFrom / 1e6:F1} MB, finished in {sw.ElapsedMilliseconds} ms, {reports} reports " +
                          $"(~{reports * 1000.0 / Math.Max(1, sw.ElapsedMilliseconds):F1}/s), last {last!.Percent:F1}%");
        Check(firstReported >= resumeFrom && resumeFrom > 0, "download resumed via HTTP Range (did not restart from 0)");
        Check(mm.IsInstalled("tiny"), "installed after resume");
        Check(!File.Exists(partPath), ".part renamed");
        Check(await mm.VerifyAsync("tiny"), "VerifyAsync = true");

        await using (var tinyRec = new WhisperRecognizer())
        {
            await tinyRec.LoadAsync(new RecognizerOptions { ModelPath = mm.GetModelPath("tiny"), UseGpu = true });
            Print("tiny model", await tinyRec.RecognizeAsync(Seg(english)));
        }

        // Corrupted full-size partial file -> hash mismatch -> InvalidDataException and .part deleted.
        mm.Delete("tiny");
        Check(!File.Exists(mm.GetModelPath("tiny")), "Delete removed the model");
        await using (var fs = new FileStream(partPath, FileMode.Create)) fs.SetLength(tiny.SizeBytes);
        try
        {
            await mm.DownloadAsync("tiny", progress);
            Check(false, "corrupted file must not be accepted");
        }
        catch (InvalidDataException ex)
        {
            Console.WriteLine($"  hash mismatch: {ex.Message}");
            Check(!File.Exists(partPath), "corrupted .part deleted");
        }
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
}

Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

/// <summary>IProgress that invokes the handler synchronously (Progress&lt;T&gt; posts to the thread pool).</summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
