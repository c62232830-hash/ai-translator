using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// Any OpenAI-compatible Chat Completions endpoint: OpenAI, OpenRouter, Ollama (http://localhost:11434/v1), LM Studio, etc.
/// Context-aware: previous lines are given to the model as context only; it returns just the new line's translation.
/// </summary>
public sealed partial class OpenAiCompatibleProvider : ITranslationProvider
{
    public const string ProviderId = "openai";
    private const string ServiceName = "OpenAI-совместимый ИИ";

    private readonly HttpClient _http;

    public OpenAiCompatibleProvider(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "ИИ-переводчик (OpenAI-совместимый)",
        "Самый «живой» перевод сленга и идиом с учётом контекста. OpenAI, OpenRouter или локальные Ollama / LM Studio (для локальных ключ не нужен).",
        RequiresApiKey: true,
        SupportsContext: true);

    internal const string SystemPrompt =
        """
        You are a professional subtitle translator and simultaneous interpreter.
        Translate the line given by the user into the requested target language.
        Rules:
        - Preserve the meaning, tone, register and emotion of the speaker.
        - Translate idioms, slang and colloquialisms naturally, using natural equivalents in the target language, never word-for-word.
        - Keep names of people, places, brands and games as they are (transliterate only when that is the usual convention).
        - The text comes from speech recognition and may contain small recognition errors; infer the intended meaning.
        - Previous lines, if provided, are ONLY context for pronouns, gender, terminology and coherence. Never translate or repeat them.
        - Output ONLY the translation of the new line: no quotes, no explanations, no notes, no prefixes like "Translation:".
        """;

    public async Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(request.Text))
            return request.Text;

        var endpoint = ResolveEndpoint(settings.OpenAiBaseUrl);
        var key = (settings.OpenAiApiKey ?? "").Trim();
        if (key.Length == 0 && !ProviderHttp.IsLocalHost(endpoint))
            throw new InvalidOperationException(
                "Не указан API-ключ для ИИ-переводчика (OpenAI-совместимого сервиса). Укажите ключ в настройках перевода или используйте локальный сервер (Ollama, LM Studio).");

        var model = (settings.OpenAiModel ?? "").Trim();
        if (model.Length == 0)
            throw new InvalidOperationException("Не указана модель для ИИ-переводчика. Укажите название модели в настройках перевода.");

        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.2,
            ["stream"] = false,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = BuildUserMessage(request) }),
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        if (key.Length > 0)
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var doc = await ProviderHttp.SendForJsonAsync(
            _http, httpRequest, ServiceName, "Неверный API-ключ ИИ-переводчика (OpenAI-совместимого сервиса).", ct).ConfigureAwait(false);

        var content = ExtractContent(doc.RootElement)
            ?? throw new TranslationProviderException($"{ServiceName}: неожиданный формат ответа.", isTransient: false);
        var cleaned = CleanAnswer(content, request.Text);
        if (cleaned.Length == 0)
            throw new TranslationProviderException($"{ServiceName}: модель вернула пустой ответ.", isTransient: true);
        return cleaned;
    }

    /// <summary>"https://api.openai.com/v1" → ".../v1/chat/completions"; a bare host gets "/v1"; a full URL is kept.</summary>
    internal static Uri ResolveEndpoint(string? baseUrl)
    {
        var uri = ProviderHttp.ParseBaseUrl(baseUrl, ServiceName);
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return uri;
        if (path.Length == 0)
            uri = ProviderHttp.Combine(uri, "v1");
        return ProviderHttp.Combine(uri, "chat/completions");
    }

    internal static string BuildUserMessage(TranslationRequest request)
    {
        var sb = new StringBuilder();
        var source = LanguageName(request.SourceLanguage);
        var target = LanguageName(request.TargetLanguage);

        if (request.Context.Count > 0)
        {
            sb.AppendLine("Previous lines (context only, do NOT translate them):");
            foreach (var line in request.Context)
                sb.Append("- ").AppendLine(line);
            sb.AppendLine();
        }

        sb.Append(source is null
            ? $"Translate the following new line into {target}."
            : $"Translate the following new line from {source} into {target}.");
        sb.AppendLine(" Reply with the translation only.");
        sb.AppendLine();
        sb.AppendLine("New line:");
        sb.Append(request.Text.Trim());
        return sb.ToString();
    }

    private static string? ExtractContent(JsonElement root)
    {
        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content))
            {
                if (content.ValueKind == JsonValueKind.String)
                    return content.GetString();
                if (content.ValueKind == JsonValueKind.Array)
                {
                    // Some gateways return content parts: [{"type":"text","text":"…"}].
                    var sb = new StringBuilder();
                    foreach (var part in content.EnumerateArray())
                        if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                            sb.Append(t.GetString());
                    return sb.ToString();
                }
            }
            if (first.TryGetProperty("text", out var legacy) && legacy.ValueKind == JsonValueKind.String)
                return legacy.GetString();
        }
        return null;
    }

    /// <summary>Removes reasoning blocks, "Translation:" prefixes and wrapping quotes the model may add.</summary>
    internal static string CleanAnswer(string answer, string original)
    {
        var s = ThinkBlockRegex().Replace(answer, "").Trim();
        s = PrefixRegex().Replace(s, "").Trim();

        var originalTrimmed = original.Trim();
        for (var i = 0; i < 2 && s.Length >= 2; i++)
        {
            var (open, close) = (s[0], s[^1]);
            var wrapped = (open, close) is ('"', '"') or ('«', '»') or ('“', '”') or ('„', '“') or ('\'', '\'') or ('`', '`');
            if (!wrapped || originalTrimmed.StartsWith(open))
                break;
            s = s[1..^1].Trim();
        }
        return s;
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"^\s*(?:translation|translated text|перевод|переклад|übersetzung|traduction|traducción)\s*(?:\([^)]*\))?\s*[:：]\s*",
        RegexOptions.IgnoreCase)]
    private static partial Regex PrefixRegex();

    /// <summary>English language names give LLMs the clearest instruction; null for "auto".</summary>
    internal static string? LanguageName(string code) => code.Trim().ToLowerInvariant() switch
    {
        "" or "auto" => null,
        "uk" => "Ukrainian",
        "ru" => "Russian",
        "en" => "English",
        "de" => "German",
        "fr" => "French",
        "es" => "Spanish",
        "it" => "Italian",
        "pt" => "Portuguese",
        "pl" => "Polish",
        "cs" => "Czech",
        "nl" => "Dutch",
        "sv" => "Swedish",
        "fi" => "Finnish",
        "tr" => "Turkish",
        "ja" => "Japanese",
        "ko" => "Korean",
        "zh" => "Chinese (Simplified)",
        "ar" => "Arabic",
        "hi" => "Hindi",
        "he" => "Hebrew",
        "el" => "Greek",
        "ro" => "Romanian",
        "hu" => "Hungarian",
        "bg" => "Bulgarian",
        "kk" => "Kazakh",
        "be" => "Belarusian",
        "vi" => "Vietnamese",
        "id" => "Indonesian",
        "th" => "Thai",
        var c => c,
    };
}
