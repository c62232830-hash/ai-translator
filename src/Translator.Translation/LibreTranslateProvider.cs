using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>LibreTranslate (self-hosted or public instance) via POST /translate. Supports source "auto".</summary>
public sealed class LibreTranslateProvider : ITranslationProvider
{
    public const string ProviderId = "libretranslate";
    private const string ServiceName = "LibreTranslate";

    private readonly HttpClient _http;

    public LibreTranslateProvider(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "LibreTranslate",
        "Открытый переводчик: можно развернуть свой сервер и переводить полностью офлайн. Публичным серверам может требоваться ключ.",
        RequiresApiKey: false,
        SupportsContext: false);

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var baseUri = ProviderHttp.ParseBaseUrl(settings.LibreTranslateUrl, ServiceName);
        var endpoint = baseUri.AbsolutePath.TrimEnd('/').EndsWith("/translate", StringComparison.OrdinalIgnoreCase)
            ? baseUri
            : ProviderHttp.Combine(baseUri, "translate");

        var body = new JsonObject
        {
            ["q"] = request.Text,
            ["source"] = MapLanguage(request.SourceLanguage),
            ["target"] = MapLanguage(request.TargetLanguage),
            ["format"] = "text",
        };
        var key = (settings.LibreTranslateApiKey ?? "").Trim();
        if (key.Length > 0)
            body["api_key"] = key;

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        var authMessage = key.Length > 0
            ? "Неверный API-ключ LibreTranslate."
            : "Сервер LibreTranslate требует API-ключ. Укажите ключ в настройках или используйте свой сервер.";

        JsonDocument doc;
        try
        {
            doc = await ProviderHttp.SendForJsonAsync(_http, httpRequest, ServiceName, authMessage, ct).ConfigureAwait(false);
        }
        catch (TranslationProviderException ex) when (ex.StatusCode == System.Net.HttpStatusCode.BadRequest
                                                      && ex.Message.Contains("api", StringComparison.OrdinalIgnoreCase)
                                                      && ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase))
        {
            // LibreTranslate reports missing/invalid keys as 400 "Invalid API key" / "Visit … to get an API key".
            throw new TranslationProviderException(authMessage, isTransient: false, ex.StatusCode, innerException: ex);
        }

        using (doc)
        {
            if (doc.RootElement.TryGetProperty("translatedText", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString()!.Trim();
        }
        throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);
    }

    private static string MapLanguage(string code) => code.Trim().ToLowerInvariant() switch
    {
        "" => "auto",
        var c => c,
    };
}
