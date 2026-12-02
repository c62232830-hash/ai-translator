using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Translation.Smoke;
using Translator.Core.Settings;
using Translator.Core.Translation;
using Translator.Translation;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;

void Check(bool condition, string what)
{
    Console.WriteLine($"  [{(condition ? "PASS" : "FAIL")}] {what}");
    if (!condition) failures++;
}

async Task<Exception?> Catch(Func<Task> action)
{
    try { await action(); return null; }
    catch (Exception ex) { return ex; }
}

static string ChatCompletion(string content) => JsonSerializer.Serialize(new
{
    id = "chatcmpl-1",
    @object = "chat.completion",
    choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } },
});

// ---------------------------------------------------------------- Google (real network)
var warnings = new List<string>();
Console.WriteLine("=== Google Translate (real network) ===");
var googleReachable = true;
{
    // Probe the Google provider directly: the service would silently fall back to MyMemory.
    using var probeHttp = new HttpClient();
    var probeProvider = new GoogleTranslateProvider(probeHttp);
    var probe = await Catch(() => probeProvider.TranslateAsync(
        new TranslationRequest { Text = "Good morning", SourceLanguage = "en", TargetLanguage = "ru" }, new TranslationSettings(), CancellationToken.None));
    if (probe is TranslationProviderException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } blocked)
    {
        googleReachable = false;
        warnings.Add("Google real-network tests SKIPPED: endpoint answers 429 'Sorry...' (IP rate-limited by Google).");
        Console.WriteLine($"  [SKIP] Google is rate-limiting this IP: {blocked.Message}");
        Check(blocked.Message.Contains("Google временно ограничил"), "429 is reported with a clear Russian message");
    }
}
if (googleReachable)
{
    var settings = new InMemorySettings();
    using var service = new TranslationService(settings);

    (string Text, string From, string To)[] cases =
    [
        ("The weather is beautiful today, let's go for a walk in the park.", "en", "ru"),
        ("I have been working on this project for three months.", "en", "uk"),
        ("Ich habe heute keine Zeit, aber morgen können wir uns treffen.", "de", "ru"),
        ("Привет! Как дела? Я сегодня очень устал после работы.", "ru", "en"),
        ("Where is the nearest train station?", "auto", "ru"),
        ("I'm gonna grab a bite, wanna come?", "en", "ru"),
        ("Bro, that boss fight was insane, we totally nailed it!", "en", "ru"),
    ];
    foreach (var (text, from, to) in cases)
    {
        var ex = await Catch(async () =>
        {
            var r = await service.TranslateAsync(text, from, to);
            Console.WriteLine($"  {from}->{to} [{r.Elapsed.TotalMilliseconds,5:0} ms] {text}\n      => {r.Text}");
            Check(r.ProviderId == "google" && r.Text.Length > 0 && r.Text != text, $"translated {from}->{to}");
        });
        if (ex is not null) Check(false, $"{from}->{to} threw {ex.GetType().Name}: {ex.Message}");
    }

    var sw = Stopwatch.StartNew();
    var cached = await service.TranslateAsync("Where is the nearest train station?", "auto", "ru");
    Check(sw.ElapsedMilliseconds < 50, $"repeated line served from cache ({sw.ElapsedMilliseconds} ms)");

    var longText = string.Join(" ", Enumerable.Repeat("This is a fairly long sentence that is repeated to exceed the chunk limit of the endpoint.", 70));
    var longEx = await Catch(async () =>
    {
        var r = await service.TranslateAsync(longText, "en", "ru");
        Console.WriteLine($"  long text {longText.Length} chars -> {r.Text.Length} chars [{r.Elapsed.TotalMilliseconds:0} ms]");
        Check(r.Text.Length > longText.Length / 2 && r.Text.Contains("предложение", StringComparison.OrdinalIgnoreCase), "long text (chunked) translated");
    });
    if (longEx is not null) Check(false, $"long text threw {longEx.Message}");

    var parallel = Enumerable.Range(1, 8).Select(i => service.TranslateAsync($"Message number {i} has arrived.", "en", "de")).ToArray();
    var parEx = await Catch(() => Task.WhenAll(parallel));
    Check(parEx is null && parallel.All(t => t.Result.Text.Length > 0), "8 concurrent translations succeeded");

    var (ok, msg) = await service.TestProviderAsync();
    Console.WriteLine($"  TestProviderAsync: {ok} {msg}");
    Check(ok, "TestProviderAsync(google) ok");
}

Console.WriteLine("\n=== Google Translate (fake HttpListener: request format / parsing) ===");
{
    using var server = new FakeServer((req, n) => new FakeResponse(200,
        "[[[\"Я собираюсь перекусить, \",\"I'm gonna grab a bite, \",null,null,10],[\"пойдёшь со мной?\",\"wanna come?\",null,null,10],[null,null,\"Ya sobirayus'\"]],null,\"en\",null,null,null,1.0,[],[[\"en\"],null,[1.0],[\"en\"]]]"));
    using var http = new HttpClient();
    var provider = new GoogleTranslateProvider(http, new Uri(server.BaseUrl + "/translate_a/single"));
    var result = await provider.TranslateAsync(
        new TranslationRequest { Text = "I'm gonna grab a bite, wanna come?", SourceLanguage = "auto", TargetLanguage = "zh" },
        new TranslationSettings(), CancellationToken.None);
    var req = server.Requests.Single();
    Console.WriteLine($"  result: {result}\n  body: {req.Body}");
    Check(result == "Я собираюсь перекусить, пойдёшь со мной?", "sentence chunks concatenated, transliteration row ignored");
    Console.WriteLine($"  query: {req.Query}");
    Check(req.Method == "POST" && req.Path == "/translate_a/single"
          && req.Query.Contains("client=gtx") && req.Query.Contains("sl=auto") && req.Query.Contains("tl=zh-CN") && req.Query.Contains("dt=t")
          && Uri.UnescapeDataString(req.Body.Replace('+', ' ')) == "q=I'm gonna grab a bite, wanna come?",
        "POST ?client=gtx&sl=auto&tl=zh-CN&dt=t with url-encoded form body q=…");

    var longText = string.Join(" ", Enumerable.Repeat("This is a fairly long sentence that is repeated to exceed the chunk limit.", 140));
    await provider.TranslateAsync(new TranslationRequest { Text = longText, SourceLanguage = "en", TargetLanguage = "ru" },
        new TranslationSettings(), CancellationToken.None);
    var longReqs = server.Requests.Skip(1).ToArray();
    Check(longReqs.Length >= 3 && longReqs.All(r => Uri.UnescapeDataString(r.Body.Replace('+', ' ')).Length <= 4502),
        $"long text ({longText.Length} chars) split into {longReqs.Length} requests at sentence boundaries");
}

// ---------------------------------------------------------------- Passthrough and missing keys
Console.WriteLine("\n=== Passthrough / missing keys ===");
{
    var settings = new InMemorySettings();
    settings.Current.Translation.ProviderId = "deepl"; // would fail without key: proves no network/provider is used
    using var service = new TranslationService(settings);
    var r = await service.TranslateAsync("  Привет, мир  ", "ru", "RU");
    Check(r.Text == "Привет, мир" && r.ProviderId == "none", $"same language passthrough: '{r.Text}' ({r.Elapsed.TotalMilliseconds:0.000} ms)");

    var ex = await Catch(() => service.TranslateAsync("Hello", "en", "ru"));
    Console.WriteLine($"  deepl w/o key: {ex?.GetType().Name}: {ex?.Message}");
    Check(ex is InvalidOperationException && ex.Message.Contains("API-ключ DeepL"), "deepl without key -> InvalidOperationException (ru)");

    settings.Current.Translation.ProviderId = "openai";
    ex = await Catch(() => service.TranslateAsync("Hello", "en", "ru"));
    Console.WriteLine($"  openai w/o key: {ex?.GetType().Name}: {ex?.Message}");
    Check(ex is InvalidOperationException && ex.Message.Contains("API-ключ"), "openai (api.openai.com) without key -> InvalidOperationException (ru)");

    var (ok, msg) = await service.TestProviderAsync();
    Check(!ok && msg.Contains("API-ключ"), $"TestProviderAsync(openai, no key) -> false: {msg}");

    settings.Current.Translation.ProviderId = "none";
    r = await service.TranslateAsync("Hello there", "en", "ru");
    Check(r.Text == "Hello there" && r.ProviderId == "none", "provider 'none' returns original");

    settings.Current.Translation.ProviderId = "bogus";
    Check(service.Providers.Count == 7 && service.Providers.Any(p => p.Id == "gemini") && service.Providers.Any(p => p.Id == "mymemory"),
        "7 providers listed (incl. mymemory, gemini)");

    settings.Current.Translation.ProviderId = "gemini";
    ex = await Catch(() => service.TranslateAsync("Hello", "en", "ru"));
    Check(ex is InvalidOperationException && ex.Message.Contains("API-ключ Gemini"), "gemini without key -> InvalidOperationException (ru)");
}

// ---------------------------------------------------------------- MyMemory (real network)
Console.WriteLine("\n=== MyMemory (real network) ===");
{
    var settings = new InMemorySettings();
    settings.Current.Translation.ProviderId = "mymemory";
    using var service = new TranslationService(settings);
    foreach (var (text, from) in new[] { ("I'm gonna grab a bite, wanna come?", "en"), ("Where is the nearest train station?", "auto") })
    {
        var ex = await Catch(async () =>
        {
            var r = await service.TranslateAsync(text, from, "ru");
            Console.WriteLine($"  {from}->ru [{r.Elapsed.TotalMilliseconds,5:0} ms] {text}\n      => {r.Text}");
            Check(r.ProviderId == "mymemory" && r.Text.Length > 0 && r.Text != text && r.Text.Any(c => c is >= 'а' and <= 'я'),
                $"real mymemory {from}->ru returned Russian text");
        });
        if (ex is TranslationProviderException or TimeoutException)
        {
            warnings.Add($"MyMemory real-network call {from}->ru failed: {ex.Message}");
            Console.WriteLine($"  [SKIP] network failure: {ex.Message}");
        }
        else if (ex is not null)
        {
            Check(false, $"mymemory {from}->ru threw {ex.GetType().Name}: {ex.Message}");
        }
    }
}

// ---------------------------------------------------------------- MyMemory (fake)
Console.WriteLine("\n=== MyMemory (fake HttpListener) ===");
{
    static string Ok(string text) => JsonSerializer.Serialize(new
    {
        responseData = new { translatedText = text, match = 0.98 },
        quotaFinished = false,
        responseDetails = "",
        responseStatus = 200,
    });
    using var server = new FakeServer((req, n) =>
    {
        var q = Uri.UnescapeDataString(req.Query);
        if (q.Contains("QUOTA"))
            return new FakeResponse(200, "{\"responseData\":{\"translatedText\":\"MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY. NEXT AVAILABLE IN  10 HOURS 05 MINUTES 12 SECONDS\"},\"quotaFinished\":true,\"responseStatus\":429}");
        if (q.Contains("langpair=xx"))
            return new FakeResponse(200, "{\"responseData\":{\"translatedText\":\"'XX' IS AN INVALID SOURCE LANGUAGE\"},\"responseDetails\":\"'XX' IS AN INVALID SOURCE LANGUAGE . EXAMPLE: LANGPAIR=EN|IT\",\"responseStatus\":\"403\"}");
        return new FakeResponse(200, Ok("Я собираюсь перекусить, пойдёшь со мной? It&#39;s ok"));
    });
    using var http = new HttpClient();
    var provider = new MyMemoryProvider(http, new Uri(server.BaseUrl + "/get"));
    var ts = new TranslationSettings();

    var r = await provider.TranslateAsync(new TranslationRequest { Text = "I'm gonna grab a bite, wanna come?", SourceLanguage = "en", TargetLanguage = "ru" }, ts, CancellationToken.None);
    var req = server.Requests.Last();
    Console.WriteLine($"  result: {r}\n  request: {req.Method} {req.Path}{req.Query}");
    Check(r == "Я собираюсь перекусить, пойдёшь со мной? It's ok", "responseData.translatedText parsed, HTML entities decoded");
    var query = Uri.UnescapeDataString(req.Query);
    Check(req.Method == "GET" && req.Path == "/get" && query.Contains("langpair=en|ru") && query.Contains("q=I'm gonna grab a bite, wanna come?"),
        "GET /get?q=…&langpair=en|ru");

    await provider.TranslateAsync(new TranslationRequest { Text = "Hallo", SourceLanguage = "auto", TargetLanguage = "zh" }, ts, CancellationToken.None);
    Check(Uri.UnescapeDataString(server.Requests.Last().Query).Contains("langpair=Autodetect|zh-CN"), "auto -> Autodetect, zh -> zh-CN");

    var before = server.Count;
    var longText = string.Join(" ", Enumerable.Repeat("This sentence is repeated to go over the five hundred character limit.", 25));
    await provider.TranslateAsync(new TranslationRequest { Text = longText, SourceLanguage = "en", TargetLanguage = "ru" }, ts, CancellationToken.None);
    var longReqs = server.Requests.Skip(before).ToArray();
    var qLengths = longReqs.Select(x => Uri.UnescapeDataString(x.Query.Split("q=")[1].Split("&langpair")[0])).Select(s => s.Length).ToArray();
    Check(longReqs.Length >= 4 && qLengths.All(l => l <= 500) && qLengths.All(l => l > 0),
        $"long text ({longText.Length} chars) split into {longReqs.Length} requests of ≤500 chars ({string.Join(",", qLengths)})");

    var ex = await Catch(() => provider.TranslateAsync(new TranslationRequest { Text = "QUOTA test", SourceLanguage = "en", TargetLanguage = "ru" }, ts, CancellationToken.None));
    Console.WriteLine($"  quota: {ex?.Message}");
    Check(ex is TranslationProviderException { IsTransient: false } && ex.Message.Contains("лимит") && ex.Message.Contains("MyMemory"), "MYMEMORY WARNING -> Russian quota message");

    ex = await Catch(() => provider.TranslateAsync(new TranslationRequest { Text = "Hi", SourceLanguage = "xx", TargetLanguage = "ru" }, ts, CancellationToken.None));
    Console.WriteLine($"  bad lang: {ex?.Message}");
    Check(ex is TranslationProviderException { IsTransient: false, StatusCode: System.Net.HttpStatusCode.Forbidden } && ex.Message.Contains("INVALID SOURCE LANGUAGE"),
        "responseStatus \"403\" (string) -> error with responseDetails");
}

// ---------------------------------------------------------------- Google -> MyMemory fallback (fake)
Console.WriteLine("\n=== Google -> MyMemory fallback / circuit breaker (fake) ===");
{
    const string MyMemoryOk = "{\"responseData\":{\"translatedText\":\"Резервный перевод\"},\"responseStatus\":200}";
    const string GoogleOk = "[[[\"Перевод Google\",\"x\",null,null,10]],null,\"en\"]";
    using var memory = new FakeServer((req, n) => new FakeResponse(200, MyMemoryOk));
    using var http = new HttpClient();

    TranslationService Build(FakeServer google, InMemorySettings s) => new(s,
    [
        new GoogleTranslateProvider(http, new Uri(google.BaseUrl + "/translate_a/single")),
        new MyMemoryProvider(http, new Uri(memory.BaseUrl + "/get")),
        new PassthroughProvider(),
    ]);

    // 1) 429 "Sorry" page: no Google retries, immediate fallback, then breaker skips Google.
    using (var google = new FakeServer((req, n) => new FakeResponse(429, "<html><title>Sorry...</title></html>")))
    {
        var settings = new InMemorySettings();
        using var service = Build(google, settings);
        var sw = Stopwatch.StartNew();
        var r1 = await service.TranslateAsync("First line", "en", "ru");
        Console.WriteLine($"  429: '{r1.Text}' via {r1.ProviderId} in {sw.ElapsedMilliseconds} ms; google hits={google.Count}, mymemory hits={memory.Count}");
        Check(r1.ProviderId == "mymemory" && r1.Text == "Резервный перевод" && google.Count == 1, "429 -> fail fast (1 Google request) and fall back to MyMemory");
        var r2 = await service.TranslateAsync("Second line", "en", "ru");
        var r3 = await service.TranslateAsync("Third line", "en", "ru");
        Check(google.Count == 1 && r2.ProviderId == "mymemory" && r3.ProviderId == "mymemory", "circuit open: next lines go straight to MyMemory, Google not called");
        var (ok, msg) = await service.TestProviderAsync();
        Console.WriteLine($"  TestProviderAsync: {ok} {msg}");
        Check(!ok && msg.Contains("MyMemory"), "TestProviderAsync reports Google failure and mentions the MyMemory fallback");
    }

    // 2) Persistent 503: 3 Google attempts, then fallback.
    using (var google = new FakeServer((req, n) => new FakeResponse(503, "unavailable")))
    {
        using var service = Build(google, new InMemorySettings());
        var r = await service.TranslateAsync("Persistent failure", "en", "ru");
        Check(r.ProviderId == "mymemory" && google.Count == 3, $"persistent 503 -> {google.Count} Google attempts then MyMemory");
    }

    // 3) Non-transient Google error (400): no fallback, error surfaces.
    using (var google = new FakeServer((req, n) => new FakeResponse(400, "{\"error\":\"bad request\"}")))
    {
        using var service = Build(google, new InMemorySettings());
        var memBefore = memory.Count;
        var ex = await Catch(() => service.TranslateAsync("Bad", "en", "ru"));
        Check(ex is TranslationProviderException { IsTransient: false } && memory.Count == memBefore, $"non-transient 400 -> no fallback: {ex?.Message}");
    }

    // 4) Healthy Google: no fallback.
    using (var google = new FakeServer((req, n) => new FakeResponse(200, GoogleOk)))
    {
        using var service = Build(google, new InMemorySettings());
        var r = await service.TranslateAsync("Healthy", "en", "ru");
        Check(r.ProviderId == "google" && r.Text == "Перевод Google", "healthy Google is used directly");
    }

    // 5) Selected provider mymemory/others are never redirected.
    using (var google = new FakeServer((req, n) => new FakeResponse(429, "")))
    {
        var settings = new InMemorySettings();
        settings.Current.Translation.ProviderId = "mymemory";
        using var service = Build(google, settings);
        var r = await service.TranslateAsync("Direct", "en", "ru");
        Check(r.ProviderId == "mymemory" && google.Count == 0, "provider 'mymemory' selected directly");
    }
}

// ---------------------------------------------------------------- OpenAI-compatible (fake server)
Console.WriteLine("\n=== OpenAI-compatible (fake HttpListener) ===");
{
    var answers = new Queue<string>(["«Привет, как дела?»", "<think>reasoning…</think>\nПеревод: Я собираюсь перекусить.", "\"Пойдёшь со мной?\""]);
    using var server = new FakeServer((req, n) => new FakeResponse(200, ChatCompletion(answers.Count > 0 ? answers.Dequeue() : "Ок")));
    var settings = new InMemorySettings();
    var t = settings.Current.Translation;
    t.ProviderId = "openai";
    t.OpenAiBaseUrl = server.BaseUrl + "/v1";
    t.OpenAiApiKey = "sk-test-123";
    t.OpenAiModel = "test-model";
    t.ContextSentences = 2;
    using var service = new TranslationService(settings);

    var r1 = await service.TranslateAsync("Hi, how are you?", "en", "ru");
    var r2 = await service.TranslateAsync("I'm gonna grab a bite.", "en", "ru");
    var r3 = await service.TranslateAsync("Wanna come?", "en", "ru");
    Console.WriteLine($"  answers: '{r1.Text}' | '{r2.Text}' | '{r3.Text}'");
    Check(r1.Text == "Привет, как дела?", "«» quotes stripped");
    Check(r2.Text == "Я собираюсь перекусить.", "<think> block and 'Перевод:' prefix stripped");
    Check(r3.Text == "Пойдёшь со мной?", "\"\" quotes stripped");

    var reqs = server.Requests.ToArray();
    Check(reqs.Length == 3 && reqs.All(q => q.Method == "POST" && q.Path == "/v1/chat/completions"), "POST /v1/chat/completions");
    Check(reqs[0].Headers.GetValueOrDefault("Authorization") == "Bearer sk-test-123", "Bearer auth header");
    using (var doc = JsonDocument.Parse(reqs[2].Body))
    {
        var root = doc.RootElement;
        var user = root.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Console.WriteLine("  3rd request user message:\n    " + user.Replace("\n", "\n    "));
        Check(root.GetProperty("model").GetString() == "test-model", "model sent");
        Check(Math.Abs(root.GetProperty("temperature").GetDouble() - 0.2) < 1e-9, "temperature 0.2");
        Check(root.GetProperty("messages")[0].GetProperty("role").GetString() == "system", "system prompt first");
        Check(user.Contains("- Hi, how are you?") && user.Contains("- I'm gonna grab a bite.") && user.Contains("from English into Russian")
              && user.TrimEnd().EndsWith("Wanna come?"), "context lines + language names + new line in user message");
    }
    using (var doc = JsonDocument.Parse(reqs[0].Body))
        Check(!doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!.Contains("Previous lines"), "first request has no context");

    var before = server.Count;
    var again = await service.TranslateAsync("Wanna come?", "en", "ru");
    Check(server.Count == before && again.Text == "Пойдёшь со мной?", "cache hit avoids request");

    await service.TranslateAsync("Wie geht's?", "de", "ru");
    using (var doc = JsonDocument.Parse(server.Requests.Last().Body))
        Check(!doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!.Contains("Previous lines"), "context cleared when source language changes");

    service.ResetContext();
    await service.TranslateAsync("Noch eine Zeile.", "de", "ru");
    using (var doc = JsonDocument.Parse(server.Requests.Last().Body))
        Check(!doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!.Contains("Previous lines"), "context cleared by ResetContext");

    t.OpenAiApiKey = "";
    await service.TranslateAsync("Local server line.", "en", "ru");
    Check(!server.Requests.Last().Headers.ContainsKey("Authorization"), "local server works without key (no auth header)");

    var (ok, msg) = await service.TestProviderAsync();
    Console.WriteLine($"  TestProviderAsync: {ok} {msg}");
    Check(ok, "TestProviderAsync(openai fake) ok");
}

Console.WriteLine("\n=== Retries / errors / timeout (fake) ===");
{
    using var flaky = new FakeServer((req, n) => n == 1
        ? new FakeResponse(503, "{\"error\":{\"message\":\"overloaded\"}}")
        : n == 2 ? new FakeResponse(429, "{\"error\":\"slow down\"}") : new FakeResponse(200, ChatCompletion("Готово")));
    var settings = new InMemorySettings();
    var t = settings.Current.Translation;
    t.ProviderId = "openai";
    t.OpenAiBaseUrl = flaky.BaseUrl; // bare host -> /v1 appended
    t.OpenAiApiKey = "k";
    using var service = new TranslationService(settings);
    var sw = Stopwatch.StartNew();
    var r = await service.TranslateAsync("Done", "en", "ru");
    Check(r.Text == "Готово" && flaky.Count == 3, $"503 then 429 then 200 -> success after {flaky.Count} attempts ({sw.ElapsedMilliseconds} ms)");
    Check(flaky.Requests.All(q => q.Path == "/v1/chat/completions"), "bare host base URL gets /v1/chat/completions");

    using var unauthorized = new FakeServer((req, n) => new FakeResponse(401, "{\"error\":{\"message\":\"Incorrect API key provided\"}}"));
    t.OpenAiBaseUrl = unauthorized.BaseUrl + "/v1";
    var ex = await Catch(() => service.TranslateAsync("Hello", "en", "ru"));
    Console.WriteLine($"  401: {ex?.GetType().Name}: {ex?.Message}");
    Check(ex is TranslationProviderException { IsAuthError: true } && ex.Message.Contains("Неверный API-ключ") && unauthorized.Count == 1,
        "401 -> Russian auth error, not retried");

    using var always500 = new FakeServer((req, n) => new FakeResponse(500, "oops"));
    t.OpenAiBaseUrl = always500.BaseUrl + "/v1";
    ex = await Catch(() => service.TranslateAsync("Hello again", "en", "ru"));
    Check(ex is TranslationProviderException && always500.Count == 3, $"persistent 500 -> gives up after 3 attempts: {ex?.Message}");

    using var slow = new FakeServer((req, n) => new FakeResponse(200, ChatCompletion("поздно"), TimeSpan.FromSeconds(10)));
    t.OpenAiBaseUrl = slow.BaseUrl + "/v1";
    t.TimeoutSeconds = 2;
    sw.Restart();
    ex = await Catch(() => service.TranslateAsync("Slow one", "en", "ru"));
    Console.WriteLine($"  timeout: {ex?.GetType().Name}: {ex?.Message} after {sw.ElapsedMilliseconds} ms, {slow.Count} attempts");
    Check(ex is TimeoutException && slow.Count == 3, "timeout -> TimeoutException after 3 attempts");

    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
    t.TimeoutSeconds = 15;
    sw.Restart();
    ex = await Catch(() => service.TranslateAsync("Cancel me", "en", "ru", cts.Token));
    Check(ex is OperationCanceledException && sw.ElapsedMilliseconds < 2000, $"caller cancellation honoured ({sw.ElapsedMilliseconds} ms)");

    t.OpenAiBaseUrl = "http://127.0.0.1:1/v1"; // refused connection
    t.TimeoutSeconds = 3;
    ex = await Catch(() => service.TranslateAsync("No server", "en", "ru"));
    Check(ex is TranslationProviderException { IsTransient: true }, $"connection refused -> {ex?.Message}");
}

// ---------------------------------------------------------------- DeepL (fake)
Console.WriteLine("\n=== DeepL (fake HttpListener) ===");
{
    using var server = new FakeServer((req, n) => req.Headers.GetValueOrDefault("Authorization") == "DeepL-Auth-Key bad:fx"
        ? new FakeResponse(403, "{\"message\":\"Wrong endpoint\"}")
        : new FakeResponse(200, "{\"translations\":[{\"detected_source_language\":\"EN\",\"text\":\"Я перекушу, пойдёшь?\"}]}"));
    using var http = new HttpClient();
    var provider = new DeepLProvider(http, new Uri(server.BaseUrl + "/v2/translate"));
    var settings = new TranslationSettings { DeepLApiKey = "abc-123:fx" };
    var result = await provider.TranslateAsync(new TranslationRequest
    {
        Text = "I'm gonna grab a bite, wanna come?",
        SourceLanguage = "en",
        TargetLanguage = "ru",
        Context = ["We just finished the match.", "I'm starving."],
    }, settings, CancellationToken.None);
    var req = server.Requests.Single();
    Console.WriteLine($"  result: {result}\n  body: {req.Body}");
    Check(result == "Я перекушу, пойдёшь?", "translation parsed");
    Check(req.Headers.GetValueOrDefault("Authorization") == "DeepL-Auth-Key abc-123:fx", "DeepL-Auth-Key header");
    using (var doc = JsonDocument.Parse(req.Body))
    {
        var root = doc.RootElement;
        Check(root.GetProperty("text")[0].GetString() == "I'm gonna grab a bite, wanna come?", "text array");
        Check(root.GetProperty("target_lang").GetString() == "RU" && root.GetProperty("source_lang").GetString() == "EN", "lang codes RU/EN");
        Check(root.GetProperty("context").GetString() == "We just finished the match. I'm starving.", "context parameter");
    }

    await provider.TranslateAsync(new TranslationRequest { Text = "Hallo", SourceLanguage = "auto", TargetLanguage = "en" }, settings, CancellationToken.None);
    using (var doc = JsonDocument.Parse(server.Requests.Last().Body))
        Check(doc.RootElement.GetProperty("target_lang").GetString() == "EN-US" && !doc.RootElement.TryGetProperty("source_lang", out _)
              && !doc.RootElement.TryGetProperty("context", out _), "auto source omitted, EN -> EN-US, no empty context");
    await provider.TranslateAsync(new TranslationRequest { Text = "Hi", SourceLanguage = "en", TargetLanguage = "zh" }, settings, CancellationToken.None);
    using (var doc = JsonDocument.Parse(server.Requests.Last().Body))
        Check(doc.RootElement.GetProperty("target_lang").GetString() == "ZH-HANS", "ZH -> ZH-HANS");

    var ex = await Catch(() => provider.TranslateAsync(new TranslationRequest { Text = "Hi", SourceLanguage = "en", TargetLanguage = "ru" },
        new TranslationSettings { DeepLApiKey = "bad:fx" }, CancellationToken.None));
    Console.WriteLine($"  403: {ex?.Message}");
    Check(ex is TranslationProviderException && ex.Message == "Неверный API-ключ DeepL.", "403 -> 'Неверный API-ключ DeepL.'");
    Check(DeepLProvider.IsFreeKey("x:fx") && !DeepLProvider.IsFreeKey("x"), "free/pro key detection");
}

// ---------------------------------------------------------------- LibreTranslate (fake)
Console.WriteLine("\n=== LibreTranslate (fake HttpListener) ===");
{
    using var server = new FakeServer((req, n) => req.Body.Contains("\"api_key\":\"wrong\"")
        ? new FakeResponse(400, "{\"error\":\"Invalid API key\"}")
        : new FakeResponse(200, "{\"translatedText\":\"Доброе утро\",\"detectedLanguage\":{\"confidence\":90,\"language\":\"en\"}}"));
    var settings = new InMemorySettings();
    var t = settings.Current.Translation;
    t.ProviderId = "libretranslate";
    t.LibreTranslateUrl = server.BaseUrl + "/";
    using var service = new TranslationService(settings);
    var r = await service.TranslateAsync("Good morning", "auto", "ru");
    var req = server.Requests.Single();
    Console.WriteLine($"  result: {r.Text}  path: {req.Path}  body: {req.Body}");
    Check(r.Text == "Доброе утро" && r.ProviderId == "libretranslate", "translation parsed");
    using (var doc = JsonDocument.Parse(req.Body))
        Check(req.Path == "/translate" && doc.RootElement.GetProperty("source").GetString() == "auto"
              && doc.RootElement.GetProperty("target").GetString() == "ru" && !doc.RootElement.TryGetProperty("api_key", out _),
            "POST /translate with source=auto, no api_key when empty");

    t.LibreTranslateApiKey = "wrong";
    var ex = await Catch(() => service.TranslateAsync("Good evening", "en", "ru"));
    Console.WriteLine($"  bad key: {ex?.Message}");
    Check(ex is TranslationProviderException && ex.Message.Contains("Неверный API-ключ LibreTranslate"), "invalid key -> Russian error");
}

Console.WriteLine("\n== Gemini (fake server) ==");
{
    static string GeminiOk(string text) => JsonSerializer.Serialize(new
    {
        candidates = new[]
        {
            new
            {
                content = new { role = "model", parts = new object[] { new { text = "thinking…", thought = true }, new { text } } },
                finishReason = "STOP",
            },
        },
    });

    using var server = new FakeServer((req, n) => req.Path.Contains("bad-model")
        ? new FakeResponse(404, "{\"error\":{\"code\":404,\"message\":\"models/bad-model is not found\",\"status\":\"NOT_FOUND\"}}")
        : req.Headers.TryGetValue("x-goog-api-key", out var k) && k == "wrong"
            ? new FakeResponse(400, "{\"error\":{\"code\":400,\"message\":\"API key not valid. Please pass a valid API key.\",\"status\":\"INVALID_ARGUMENT\"}}")
            : req.Body.Contains("blocked-line")
                ? new FakeResponse(200, "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}")
                : new FakeResponse(200, GeminiOk("«Я собираюсь перекусить, пойдёшь со мной?»")));
    using var http = new HttpClient();
    var settings = new InMemorySettings();
    var t = settings.Current.Translation;
    t.ProviderId = "gemini";
    t.GeminiApiKey = "test-key";
    t.ContextSentences = 3;
    using var service = new TranslationService(settings,
        [new GeminiProvider(http, new Uri(server.BaseUrl + "/v1beta/")), new PassthroughProvider()]);

    await service.TranslateAsync("Hey there.", "en", "ru");
    var r = await service.TranslateAsync("I'm gonna grab a bite, wanna come?", "en", "ru");
    Check(r.Text == "Я собираюсь перекусить, пойдёшь со мной?" && r.ProviderId == "gemini", "answer parsed, thought part skipped, quotes stripped");

    var req = server.Requests.Last();
    using (var doc = JsonDocument.Parse(req.Body))
    {
        var root = doc.RootElement;
        var userText = root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        Check(req.Method == "POST" && req.Path == "/v1beta/models/gemini-2.5-flash:generateContent", $"endpoint {req.Path}");
        Check(req.Headers.TryGetValue("x-goog-api-key", out var key) && key == "test-key", "x-goog-api-key header");
        Check(root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!.Contains("subtitle translator"),
            "system instruction set");
        Check(userText.Contains("Hey there.") && userText.Contains("from English into Russian"), "context line + languages in prompt");
        Check(root.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32() == 0,
            "thinking disabled for 2.5 flash (latency)");
        Check(root.GetProperty("safetySettings").GetArrayLength() == 4, "safety thresholds relaxed for faithful translation");
    }

    t.GeminiApiKey = "wrong";
    var ex = await Catch(() => service.TranslateAsync("Good night", "en", "ru"));
    Console.WriteLine($"  bad key: {ex?.Message}");
    Check(ex is TranslationProviderException { IsAuthError: true } && ex.Message.Contains("Неверный API-ключ Gemini"), "400 API key not valid -> Russian auth error");

    t.GeminiApiKey = "test-key";
    t.GeminiModel = "bad-model";
    ex = await Catch(() => service.TranslateAsync("Good night!", "en", "ru"));
    Console.WriteLine($"  bad model: {ex?.Message}");
    Check(ex is TranslationProviderException && ex.Message.Contains("«bad-model» не найдена"), "404 -> Russian 'model not found'");

    t.GeminiModel = "gemini-2.5-pro";
    ex = await Catch(() => service.TranslateAsync("blocked-line", "en", "ru"));
    Check(ex is TranslationProviderException && ex.Message.Contains("SAFETY"), "blocked prompt -> clear error");
    using (var doc = JsonDocument.Parse(server.Requests.Last().Body))
        Check(!doc.RootElement.GetProperty("generationConfig").TryGetProperty("thinkingConfig", out _), "no thinkingConfig for non-flash models");
}

foreach (var w in warnings)
    Console.WriteLine("\nWARNING: " + w);
Console.WriteLine(failures == 0 ? "\nALL CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

sealed class InMemorySettings : ISettingsService
{
    public AppSettings Current { get; } = new();
    public string SettingsDirectory => Path.GetTempPath();
    public void Load() { }
    public void Save() => Changed?.Invoke(this, EventArgs.Empty);
    public event EventHandler? Changed;
}
