using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// DeepL API v2. Keys ending in ":fx" use the Free endpoint, others the Pro endpoint.
/// Previous sentences are passed through the <c>context</c> parameter (not translated, not billed).
/// </summary>
public sealed class DeepLProvider : ITranslationProvider
{
    public const string ProviderId = "deepl";
    private const string ServiceName = "DeepL";

    private static readonly Uri FreeEndpoint = new("https://api-free.deepl.com/v2/translate");
    private static readonly Uri ProEndpoint = new("https://api.deepl.com/v2/translate");

    private readonly HttpClient _http;
    private readonly Uri? _endpointOverride;

    /// <param name="endpointOverride">Full /v2/translate URL to use instead of the key-based choice (tests, proxies).</param>
    public DeepLProvider(HttpClient http, Uri? endpointOverride = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpointOverride = endpointOverride;
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "DeepL",
        "Очень естественный перевод, учитывает предыдущие фразы. Нужен API-ключ (бесплатный тариф — 500 000 символов в месяц).",
        RequiresApiKey: true,
        SupportsContext: true);

    public static bool IsFreeKey(string key) => key.Trim().EndsWith(":fx", StringComparison.OrdinalIgnoreCase);

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);

        var key = (settings.DeepLApiKey ?? "").Trim();
        if (key.Length == 0)
            throw new InvalidOperationException("Не указан API-ключ DeepL. Укажите ключ в настройках перевода или выберите другой сервис.");
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var body = new JsonObject
        {
            ["text"] = new JsonArray(request.Text),
            ["target_lang"] = MapTargetLanguage(request.TargetLanguage),
        };
        var source = MapSourceLanguage(request.SourceLanguage);
        if (source is not null)
            body["source_lang"] = source;
        if (request.Context.Count > 0)
            body["context"] = string.Join(" ", request.Context);

        var endpoint = _endpointOverride ?? (IsFreeKey(key) ? FreeEndpoint : ProEndpoint);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(body),
        };
        httpRequest.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key);

        using var doc = await ProviderHttp.SendForJsonAsync(_http, httpRequest, ServiceName, "Неверный API-ключ DeepL.", ct)
            .ConfigureAwait(false);

        if (doc.RootElement.TryGetProperty("translations", out var translations)
            && translations.ValueKind == JsonValueKind.Array
            && translations.GetArrayLength() > 0
            && translations[0].TryGetProperty("text", out var text)
            && text.ValueKind == JsonValueKind.String)
        {
            return text.GetString()!.Trim();
        }
        throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);
    }

    /// <summary>DeepL source languages have no regional variants; "auto" means omit source_lang.</summary>
    internal static string? MapSourceLanguage(string code)
    {
        var c = code.Trim().ToLowerInvariant();
        if (c is "" or "auto")
            return null;
        var dash = c.IndexOf('-');
        return (dash > 0 ? c[..dash] : c).ToUpperInvariant();
    }

    /// <summary>Target languages: EN/PT/ZH require a variant.</summary>
    internal static string MapTargetLanguage(string code) => code.Trim().ToLowerInvariant() switch
    {
        "en" => "EN-US",
        "pt" => "PT-PT",
        "zh" => "ZH-HANS",
        var c => c.ToUpperInvariant(),
    };
}
