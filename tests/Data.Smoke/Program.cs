using System.Text;
using Translator.Core.Audio;
using Translator.Core.History;
using Translator.Core.Settings;
using Translator.History;
using Translator.Settings;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
var passes = 0;

void Check(bool condition, string name)
{
    if (condition) { passes++; Console.WriteLine($"  PASS  {name}"); }
    else { failures++; Console.WriteLine($"  FAIL  {name}"); }
}

var root = Path.Combine(Path.GetTempPath(), "rt-data-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    await HistoryTests(Path.Combine(root, "history", "history.db"));
    SettingsTests(Path.Combine(root, "settings"));
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch (IOException) { }
}

Console.WriteLine($"\n{passes} passed, {failures} failed");
return failures == 0 ? 0 : 1;

async Task HistoryTests(string dbPath)
{
    Console.WriteLine("History:");
    using var repo = new SqliteHistoryRepository(dbPath);
    await repo.InitializeAsync();
    await repo.InitializeAsync(); // idempotent

    var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    string[] originals =
    [
        "Привет, как дела?", "Hello world", "Добрий день, як справи? Ґанок і їжак", "Привіт, друже",
        "Größe straße", "Test 100% done", "snake_case_value", "plain text",
    ];
    for (var i = 0; i < 1000; i++)
    {
        var original = originals[i % originals.Length];
        await repo.AddAsync(new HistoryEntry
        {
            TimestampUtc = baseTime.AddSeconds(i),
            SourceLanguage = "auto",
            TargetLanguage = "ru",
            OriginalText = $"{original} #{i}",
            TranslatedText = i % 2 == 0 ? $"ПЕРЕВОД {i}" : $"translation {i}",
            AudioSource = i % 3 == 0 ? "Microphone" : "System",
            Provider = "google",
            Confidence = 0.9f,
        });
    }

    Check(await repo.CountAsync() == 1000, "count 1000 after inserts");
    Check(await repo.CountAsync("ПРИВЕТ") == 125, "'ПРИВЕТ' case-insensitively finds 125 'Привет'");
    Check(await repo.CountAsync("привіт") == 125, "Ukrainian 'привіт' found");
    Check(await repo.CountAsync("ҐАНОК І ЇЖАК") == 125, "Ukrainian uppercase Ґ/І/Ї finds lowercase");
    Check(await repo.CountAsync("перевод") == 500, "search covers translated text (uppercase stored)");
    Check(await repo.CountAsync("HELLO") == 125, "ASCII case-insensitive");
    Check(await repo.CountAsync("100%") == 125, "literal % matched");
    Check(await repo.CountAsync("%") == 125, "bare % is not a wildcard");
    Check(await repo.CountAsync("_case_") == 125, "literal _ matched");
    Check(await repo.CountAsync("_") == 125, "bare _ is not a wildcard");
    Check(await repo.CountAsync("o_w") == 0, "_ does not match arbitrary char");
    Check(await repo.CountAsync(@"a\b") == 0, "backslash escaped safely");
    Check(await repo.CountAsync("'; DROP TABLE History; --") == 0, "injection-like query is harmless");
    Check(await repo.CountAsync("   ") == 1000, "whitespace query returns everything");
    Check(await repo.CountAsync(null) == 1000, "null query returns everything");

    var page1 = await repo.SearchAsync(null, 0, 50);
    var page2 = await repo.SearchAsync(null, 50, 50);
    Check(page1.Count == 50 && page2.Count == 50, "paging returns full pages");
    Check(page1[0].OriginalText.EndsWith("#999") && page1[0].TimestampUtc == baseTime.AddSeconds(999), "newest first");
    Check(page1[0].TimestampUtc.Kind == DateTimeKind.Utc, "timestamp round-trips as UTC");
    Check(page1.Zip(page1.Skip(1)).All(p => p.First.TimestampUtc > p.Second.TimestampUtc), "page ordered descending");
    Check(page1[^1].TimestampUtc > page2[0].TimestampUtc, "pages contiguous");
    Check(page1.Select(e => e.Id).Intersect(page2.Select(e => e.Id)).Count() == 0, "pages disjoint");
    Check((await repo.SearchAsync(null, 990, 50)).Count == 10, "last partial page");
    Check((await repo.SearchAsync(null, 0, 0)).Count == 0, "take 0 returns empty");
    var hit = (await repo.SearchAsync("ПРИВЕТ", 0, 1)).Single();
    Check(hit.OriginalText.StartsWith("Привет") && hit.Provider == "google" && Math.Abs(hit.Confidence - 0.9f) < 1e-6
          && hit.AudioSource is "Microphone" or "System", "fields round-trip");

    var victim = page1[0].Id;
    await repo.DeleteAsync(victim);
    Check(await repo.CountAsync() == 999, "delete removes one");
    Check((await repo.SearchAsync(null, 0, 1))[0].Id != victim, "deleted entry gone");
    await repo.DeleteAsync(-12345);
    Check(await repo.CountAsync() == 999, "delete unknown id is a no-op");

    await repo.ClearAsync();
    Check(await repo.CountAsync() == 0, "clear empties table");

    var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(async () =>
    {
        var ids = new List<long>();
        for (var i = 0; i < 100; i++)
        {
            ids.Add(await repo.AddAsync(new HistoryEntry
            {
                SourceLanguage = "en", TargetLanguage = "uk",
                OriginalText = $"task {t} item {i}", TranslatedText = $"завдання {t} елемент {i}",
            }));
            if (i % 10 == 0) await repo.CountAsync("ЗАВДАННЯ");
        }
        return ids;
    })).ToArray();
    var allIds = (await Task.WhenAll(tasks)).SelectMany(x => x).ToList();
    Check(await repo.CountAsync() == 800, "8 concurrent tasks x100 adds = 800");
    Check(allIds.Distinct().Count() == 800, "concurrent ids unique");

    using (var reopened = new SqliteHistoryRepository(dbPath))
    {
        Check(await reopened.CountAsync("ЗАВДАННЯ 3 ") == 100, "data persists across instances (lazy init)");
    }
}

void SettingsTests(string dir)
{
    Console.WriteLine("Settings:");
    const string deeplKey = "deepl-SECRET-1234567890:fx";
    const string openAiKey = "sk-proj-SuperSecretOpenAiKey";
    const string libreKey = "libre-secret-key-xyz";

    var service = new JsonSettingsService(dir);
    service.Load();
    Check(service.Current.Overlay.Opacity == 0.85 && double.IsNaN(service.Current.Overlay.Left), "missing file -> defaults");

    var changedCount = 0;
    service.Changed += (_, _) => Interlocked.Increment(ref changedCount);
    var s = service.Current;
    s.Audio.Source = CaptureSource.Both;
    s.Gaming.Position = OverlayPosition.TopCenter;
    s.General.TargetLanguage = "uk";
    s.Translation.DeepLApiKey = deeplKey;
    s.Translation.OpenAiApiKey = openAiKey;
    s.Translation.LibreTranslateApiKey = libreKey;
    s.Overlay.Left = double.NaN;
    s.Overlay.Top = 321.5;
    s.Overlay.FontSize = 33;
    service.Save();
    Check(changedCount == 1, "Save raises Changed");

    var file = Path.Combine(dir, "settings.json");
    var text = File.ReadAllText(file);
    Check(!text.Contains(deeplKey) && !text.Contains(openAiKey) && !text.Contains(libreKey), "no plaintext keys on disk");
    Check(text.Contains("\"dpapi:"), "keys stored with dpapi: prefix");
    Check(text.Contains("\"NaN\""), "NaN serialized");
    Check(text.Contains("\"Both\"") && text.Contains("\"TopCenter\""), "enums serialized as strings");
    Check(text.Contains("\n  "), "indented JSON");
    Check(!File.Exists(file + ".tmp"), "no temp file left behind");
    Check(service.Current.Translation.DeepLApiKey == deeplKey, "in-memory key stays plaintext after save");

    var loaded = new JsonSettingsService(dir);
    loaded.Load();
    var l = loaded.Current;
    Check(l.Audio.Source == CaptureSource.Both && l.Gaming.Position == OverlayPosition.TopCenter, "enums round-trip");
    Check(double.IsNaN(l.Overlay.Left) && l.Overlay.Top == 321.5 && l.Overlay.FontSize == 33, "NaN/doubles round-trip");
    Check(l.General.TargetLanguage == "uk", "string round-trip");
    Check(l.Translation.DeepLApiKey == deeplKey && l.Translation.OpenAiApiKey == openAiKey
          && l.Translation.LibreTranslateApiKey == libreKey, "keys decrypted on load");

    // Second save over existing file exercises File.Replace.
    loaded.Current.Overlay.MaxLines = 9;
    loaded.Save();
    var again = new JsonSettingsService(dir);
    again.Load();
    Check(again.Current.Overlay.MaxLines == 9, "overwrite save (File.Replace) works");

    // Clamping, missing and unknown properties, plaintext key migration.
    File.WriteAllText(file, """
        {
          "UnknownTopLevel": { "x": 1 },
          "Audio": { "Sensitivity": 5, "MicrophoneGain": 0.01, "EndOfSpeechSilenceMs": 50, "MaxSegmentMs": 999999,
                     "PartialIntervalMs": 100, "SomethingNew": true },
          "Overlay": { "Opacity": 0.05, "FontSize": 500, "Left": "NaN", "Top": "Infinity" },
          "Gaming": { "Opacity": 7, "FontSize": 2 },
          "Translation": { "ContextSentences": 99, "TimeoutSeconds": 1, "OpenAiApiKey": "plain-key", "DeepLApiKey": "dpapi:@@notbase64" },
          "Recognition": null
        }
        """);
    var clamped = new JsonSettingsService(dir);
    clamped.Load();
    var c = clamped.Current;
    Check(c.Audio.Sensitivity == 1f && c.Audio.MicrophoneGain == 0.1f, "sensitivity/gain clamped");
    Check(c.Audio.EndOfSpeechSilenceMs == 200 && c.Audio.MaxSegmentMs == 30000, "silence/max segment clamped");
    Check(c.Audio.PartialIntervalMs == 500, "partial interval clamped to 500");
    Check(c.Overlay.Opacity == 0.2 && c.Overlay.FontSize == 72, "overlay opacity/font clamped");
    Check(double.IsNaN(c.Overlay.Left) && double.IsNaN(c.Overlay.Top), "Infinity position -> NaN");
    Check(c.Gaming.Opacity == 1 && c.Gaming.FontSize == 10, "gaming opacity/font clamped");
    Check(c.Translation.ContextSentences == 10 && c.Translation.TimeoutSeconds == 3, "context/timeout clamped");
    Check(c.Recognition is not null && c.Recognition.ModelId == "large-v3-turbo-q5_0", "null section restored");
    Check(c.General.TargetLanguage == "ru" && c.Hotkeys.ToggleOverlay == "Ctrl+Shift+O", "missing sections -> defaults");
    Check(c.Translation.OpenAiApiKey == "plain-key", "legacy plaintext key accepted");
    Check(c.Translation.DeepLApiKey == "", "undecryptable key -> empty");
    clamped.Save();
    Check(!File.ReadAllText(file).Contains("plain-key"), "legacy plaintext key encrypted on next save");

    File.WriteAllText(file, """{ "Audio": { "PartialIntervalMs": 0 } }""");
    var zero = new JsonSettingsService(dir);
    zero.Load();
    Check(zero.Current.Audio.PartialIntervalMs == 0, "partial interval 0 preserved");

    // Corrupt file recovery.
    File.WriteAllText(file, "{ \"Audio\": { \"Sensitivity\": 0.5, ");
    var corrupt = new JsonSettingsService(dir);
    corrupt.Load();
    var backups = Directory.GetFiles(dir, "settings.corrupt-*.json");
    Check(corrupt.Current.Audio.Sensitivity == 0.6f, "corrupt file -> defaults");
    Check(backups.Length == 1 && File.ReadAllText(backups[0]).StartsWith("{ \"Audio\""), "corrupt file backed up");
    Check(!File.Exists(file), "corrupt file moved away");
    corrupt.Save();
    Check(File.Exists(file), "save after corruption recreates file");

    // Thread-safe concurrent saves.
    var concurrent = new JsonSettingsService(dir);
    concurrent.Load();
    var saves = 0;
    concurrent.Changed += (_, _) => Interlocked.Increment(ref saves);
    Parallel.For(0, 32, i =>
    {
        concurrent.Current.Overlay.MaxLines = 1 + i % 10;
        concurrent.Save();
    });
    var afterConcurrent = new JsonSettingsService(dir);
    afterConcurrent.Load();
    Check(saves == 32 && afterConcurrent.Current.Overlay.MaxLines is >= 1 and <= 10, "32 parallel saves succeed, file valid");
    Check(Directory.GetFiles(dir, "settings.corrupt-*.json").Length == 1, "no corruption from concurrent saves");
}
