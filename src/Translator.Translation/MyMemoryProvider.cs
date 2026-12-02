using System.Net;
using System.Text.Json;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// MyMemory public API (GET /get?q=…&amp;langpair=src|tgt). Free, no key, documented; 500 characters per request,
/// so longer text is split on sentence boundaries. Unknown source language uses "Autodetect".
/// Also used by <see cref="TranslationService"/> as the automatic fallback when Google is rate-limited.
/// </summary>
public sealed class MyMemoryProvider : ITranslationProvider
{
    public const string ProviderId = "mymemory";
    private const string ServiceName = "MyMemory";
    private const int MaxChunkLength = 480; // API limit is 500 chars; keep a margin for trimming differences

    private readonly HttpClient _http;
    private readonly Uri _endpoint;

    public MyMemoryProvider(HttpClient http, Uri? endpoint = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = endpoint ?? new Uri("https://api.mymemory.translated.net/get");
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "MyMemory",
        "Бесплатно, без ключа (около 5000 слов в день с одного IP). Официальный открытый API; используется как резерв, когда Google недоступен.",
        RequiresApiKey: false,
        SupportsContext: false);

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var langPair = MapLanguage(request.SourceLanguage, isSource: true) + "|" + MapLanguage(request.TargetLanguage, isSource: false);
        var chunks = TextChunker.Split(request.Text, MaxChunkLength);
        var parts = new List<string>(chunks.Count);
        foreach (var chunk in chunks)
            parts.Add(await TranslateChunkAsync(chunk, langPair, ct).ConfigureAwait(false));
        return TextChunker.Join(parts);
    }

    private async Task<string> TranslateChunkAsync(string text, string langPair, CancellationToken ct)
    {
        var url = new Uri(_endpoint, $"?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString(langPair)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var doc = await ProviderHttp.SendForJsonAsync(_http, request, ServiceName, null, ct).ConfigureAwait(false);
        return ParseResponse(doc.RootElement);
    }

    /// <summary>
    /// {"responseData":{"translatedText":"…"},"responseStatus":200,"responseDetails":"","quotaFinished":false,…}.
    /// Errors come back with HTTP 200 and responseStatus 4xx (as number or string); quota exhaustion as
    /// responseStatus 429 and/or a "MYMEMORY WARNING" text instead of a translation.
    /// </summary>
    internal static string ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);

        var status = ReadStatus(root);
        var details = root.TryGetProperty("responseDetails", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
        string? translated = null;
        if (root.TryGetProperty("responseData", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("translatedText", out var t) && t.ValueKind == JsonValueKind.String)
        {
            translated = t.GetString();
        }

        var quotaFinished = root.TryGetProperty("quotaFinished", out var q) && q.ValueKind == JsonValueKind.True;
        if (quotaFinished || status == 429
            || (translated ?? "").StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)
            || details.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
        {
            throw new TranslationProviderException(
                "Исчерпан дневной лимит бесплатных переводов MyMemory для вашего IP-адреса. Лимит обновится завтра; пока выберите другой сервис перевода.",
                isTransient: false, HttpStatusCode.TooManyRequests);
        }

        if (status is >= 500)
            throw new TranslationProviderException($"Сервис {ServiceName} временно недоступен ({status}).", isTransient: true, (HttpStatusCode)status);
        if (status is not null and not 200)
        {
            var suffix = string.IsNullOrWhiteSpace(details) ? "" : $" ({details.Trim()})";
            throw new TranslationProviderException($"Ошибка сервиса {ServiceName} ({status}){suffix}.", isTransient: false, (HttpStatusCode)status);
        }
        if (translated is null)
            throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);

        return WebUtility.HtmlDecode(translated).Trim();
    }

    private static int? ReadStatus(JsonElement root)
    {
        if (!root.TryGetProperty("responseStatus", out var s))
            return null;
        if (s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n))
            return n;
        if (s.ValueKind == JsonValueKind.String && int.TryParse(s.GetString(), out var parsed))
            return parsed;
        return null;
    }

    private static string MapLanguage(string code, bool isSource) => code.Trim().ToLowerInvariant() switch
    {
        "" or "auto" when isSource => "Autodetect",
        "zh" => "zh-CN",
        "pt" => "pt-PT",
        var c => c,
    };
}
