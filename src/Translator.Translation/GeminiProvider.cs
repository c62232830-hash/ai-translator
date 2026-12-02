using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// Google Gemini via the native Generative Language API (models/{model}:generateContent).
/// Context-aware, same prompt as the OpenAI-compatible provider. Key from https://aistudio.google.com/apikey.
/// </summary>
public sealed class GeminiProvider : ITranslationProvider
{
    public const string ProviderId = "gemini";
    private const string ServiceName = "Google Gemini";
    private const string AuthError = "Неверный API-ключ Gemini. Получите ключ на aistudio.google.com/apikey и укажите его в настройках перевода.";
    private static readonly Uri DefaultBase = new("https://generativelanguage.googleapis.com/v1beta/");

    private static readonly string[] HarmCategories =
    [
        "HARM_CATEGORY_HARASSMENT",
        "HARM_CATEGORY_HATE_SPEECH",
        "HARM_CATEGORY_SEXUALLY_EXPLICIT",
        "HARM_CATEGORY_DANGEROUS_CONTENT",
    ];

    private readonly HttpClient _http;
    private readonly Uri _baseUri;

    public GeminiProvider(HttpClient http, Uri? baseOverride = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _baseUri = baseOverride ?? DefaultBase;
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "Google Gemini (ИИ)",
        "Контекстный ИИ-перевод от Google: естественно переводит сленг, идиомы и диалоги игр. Нужен бесплатный API-ключ из Google AI Studio.",
        RequiresApiKey: true,
        SupportsContext: true);

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var key = (settings.GeminiApiKey ?? "").Trim();
        if (key.Length == 0)
            throw new InvalidOperationException(
                "Не указан API-ключ Gemini. Получите бесплатный ключ на aistudio.google.com/apikey и укажите его в настройках перевода.");

        var model = (settings.GeminiModel ?? "").Trim();
        if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) model = model["models/".Length..];
        if (model.Length == 0)
            throw new InvalidOperationException("Не указана модель Gemini. Укажите её в настройках перевода (например, gemini-2.5-flash).");

        var endpoint = new Uri(_baseUri, $"models/{Uri.EscapeDataString(model)}:generateContent");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(BuildBody(request, model)) };
        httpRequest.Headers.Add("x-goog-api-key", key);

        JsonDocument doc;
        try
        {
            doc = await ProviderHttp.SendForJsonAsync(_http, httpRequest, ServiceName, AuthError, ct).ConfigureAwait(false);
        }
        catch (TranslationProviderException ex) when (ex.StatusCode == HttpStatusCode.BadRequest
            && (ex.Message.Contains("API key", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("API_KEY", StringComparison.Ordinal)))
        {
            // Gemini reports an invalid key as 400 INVALID_ARGUMENT rather than 401.
            throw new TranslationProviderException(AuthError, isTransient: false, HttpStatusCode.Forbidden, innerException: ex);
        }
        catch (TranslationProviderException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new TranslationProviderException(
                $"Модель Gemini «{model}» не найдена. Укажите доступную модель в настройках перевода (например, gemini-2.5-flash).",
                isTransient: false, HttpStatusCode.NotFound, innerException: ex);
        }

        using (doc)
        {
            var text = ExtractText(doc.RootElement, out var blockReason);
            if (text is null)
                throw new TranslationProviderException(
                    blockReason is null
                        ? $"{ServiceName}: неожиданный формат ответа."
                        : $"{ServiceName} отказался переводить эту фразу ({blockReason}).",
                    isTransient: false);

            var cleaned = OpenAiCompatibleProvider.CleanAnswer(text, request.Text);
            if (cleaned.Length == 0)
                throw new TranslationProviderException($"{ServiceName}: модель вернула пустой ответ.", isTransient: true);
            return cleaned;
        }
    }

    internal static JsonObject BuildBody(TranslationRequest request, string model)
    {
        var generationConfig = new JsonObject { ["temperature"] = 0.2, ["candidateCount"] = 1 };
        // Flash 2.5 models think by default; for one-line translation that only adds latency.
        if (model.StartsWith("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase))
            generationConfig["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = 0 };

        var safety = new JsonArray();
        foreach (var category in HarmCategories)
            safety.Add(new JsonObject { ["category"] = category, ["threshold"] = "BLOCK_NONE" });

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = OpenAiCompatibleProvider.SystemPrompt }),
            },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = OpenAiCompatibleProvider.BuildUserMessage(request) }),
            }),
            ["generationConfig"] = generationConfig,
            // Movies and games contain violence and swearing; the user asked for a faithful translation.
            ["safetySettings"] = safety,
        };
    }

    /// <summary>Joins the non-thought text parts of the first candidate; reports a block reason when there is none.</summary>
    internal static string? ExtractText(JsonElement root, out string? blockReason)
    {
        blockReason = null;
        if (root.TryGetProperty("promptFeedback", out var feedback)
            && feedback.TryGetProperty("blockReason", out var reason) && reason.ValueKind == JsonValueKind.String)
            blockReason = reason.GetString();

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
            return null;

        var first = candidates[0];
        if (first.TryGetProperty("finishReason", out var finish) && finish.ValueKind == JsonValueKind.String
            && finish.GetString() is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "RECITATION")
            blockReason ??= finish.GetString();

        if (!first.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
            return null;

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
            if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) sb.Append(t.GetString());
        }
        return sb.Length == 0 ? null : sb.ToString();
    }
}
