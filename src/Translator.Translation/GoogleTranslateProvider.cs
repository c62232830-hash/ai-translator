using System.Text;
using System.Text.Json;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// Free Google Translate web endpoint (client=gtx). No key. Text is sent as a POST form body,
/// long input is split on sentence boundaries into chunks below the endpoint's size limit.
/// </summary>
public sealed class GoogleTranslateProvider : ITranslationProvider
{
    public const string ProviderId = "google";
    private const string ServiceName = "Google Translate";
    private const int MaxChunkLength = 4500;

    private readonly HttpClient _http;
    private readonly Uri _endpoint;

    public GoogleTranslateProvider(HttpClient http, Uri? endpoint = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = endpoint ?? new Uri("https://translate.googleapis.com/translate_a/single");
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "Google Переводчик",
        "Бесплатно, без ключа. Быстрый и поддерживает все языки; переводит каждую фразу отдельно, без учёта контекста.",
        RequiresApiKey: false,
        SupportsContext: false);

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var sl = MapLanguage(request.SourceLanguage);
        var tl = MapLanguage(request.TargetLanguage);

        var chunks = TextChunker.Split(request.Text, MaxChunkLength);
        if (chunks.Count == 1)
            return await TranslateChunkAsync(chunks[0], sl, tl, ct).ConfigureAwait(false);

        var parts = new List<string>(chunks.Count);
        foreach (var chunk in chunks)
            parts.Add(await TranslateChunkAsync(chunk, sl, tl, ct).ConfigureAwait(false));
        return TextChunker.Join(parts);
    }

    private async Task<string> TranslateChunkAsync(string text, string sl, string tl, CancellationToken ct)
    {
        var url = new Uri(_endpoint,
            $"?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&ie=UTF-8&oe=UTF-8");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)]),
        };

        try
        {
            using var doc = await ProviderHttp.SendForJsonAsync(_http, request, ServiceName, null, ct).ConfigureAwait(false);
            return ParseResponse(doc.RootElement);
        }
        catch (TranslationProviderException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            throw new TranslationProviderException(
                "Google временно ограничил бесплатные запросы с вашего IP-адреса (429). Подождите несколько минут или выберите другой сервис перевода.",
                isTransient: true, ex.StatusCode, ex.RetryAfter, ex);
        }
    }

    /// <summary>
    /// Response shape: [[["перевод","source",null,null,N], ["…","…"], …], null, "en", …].
    /// Concatenates the first string of every sentence chunk; ignores transliteration rows (null first element).
    /// </summary>
    internal static string ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);

        var sentences = root[0];
        if (sentences.ValueKind == JsonValueKind.Null)
            return "";
        if (sentences.ValueKind != JsonValueKind.Array)
            throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);

        var sb = new StringBuilder();
        foreach (var item in sentences.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 && item[0].ValueKind == JsonValueKind.String)
                sb.Append(item[0].GetString());
        }
        return sb.ToString().Trim();
    }

    private static string MapLanguage(string code) => code.ToLowerInvariant() switch
    {
        "" or "auto" => "auto",
        "zh" => "zh-CN",
        "he" => "iw",
        var c => c,
    };
}
