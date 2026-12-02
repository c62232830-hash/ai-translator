using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Translator.Translation;

/// <summary>Shared HTTP plumbing for providers: sending, status-code mapping to Russian errors, JSON parsing.</summary>
internal static class ProviderHttp
{
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RealtimeTranslator/1.0";

    /// <summary>Sends the request and returns the parsed JSON body, or throws <see cref="TranslationProviderException"/>.</summary>
    /// <param name="serviceName">Name used in error messages, e.g. "DeepL".</param>
    /// <param name="authErrorMessage">Message for 401/403; null means a generic "access denied" text.</param>
    public static async Task<JsonDocument> SendForJsonAsync(
        HttpClient http,
        HttpRequestMessage request,
        string serviceName,
        string? authErrorMessage,
        CancellationToken ct)
    {
        if (!request.Headers.UserAgent.Any())
            request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw CreateError(response, body, serviceName, authErrorMessage);

        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new TranslationProviderException(
                $"{serviceName}: сервер вернул некорректный ответ.", isTransient: false, response.StatusCode, innerException: ex);
        }
    }

    private static TranslationProviderException CreateError(
        HttpResponseMessage response, string body, string serviceName, string? authErrorMessage)
    {
        var status = response.StatusCode;
        var code = (int)status;
        var detail = ExtractErrorDetail(body);
        var suffix = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
        TimeSpan? retryAfter = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => null,
        };

        return code switch
        {
            401 or 403 => new TranslationProviderException(
                authErrorMessage ?? $"Доступ к сервису {serviceName} запрещён ({code}){suffix}.", false, status),
            404 => new TranslationProviderException(
                $"Адрес сервиса {serviceName} не найден (404). Проверьте URL в настройках{suffix}.", false, status),
            456 => new TranslationProviderException(
                $"Исчерпан лимит символов {serviceName} на текущий период.", false, status),
            429 => new TranslationProviderException(
                $"Слишком много запросов к {serviceName} (429). Повторите позже{suffix}.", true, status, retryAfter),
            >= 500 => new TranslationProviderException(
                $"Сервис {serviceName} временно недоступен ({code}){suffix}.", true, status, retryAfter),
            408 => new TranslationProviderException(
                $"Сервис {serviceName} не дождался запроса (408).", true, status),
            _ => new TranslationProviderException(
                $"Ошибка сервиса {serviceName} ({code}){suffix}.", false, status),
        };
    }

    /// <summary>Pulls a human-readable message out of common error-body shapes; falls back to a short raw excerpt.</summary>
    private static string ExtractErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String)
                        return Shorten(error.GetString());
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var em) && em.ValueKind == JsonValueKind.String)
                        return Shorten(em.GetString());
                }
                if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    return Shorten(message.GetString());
                if (root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
                    return Shorten(d.GetString());
            }
        }
        catch (JsonException)
        {
            // Not JSON (HTML error page etc.) — fall through to the raw excerpt.
        }
        return body.TrimStart().StartsWith('<') ? "" : Shorten(body);
    }

    private static string Shorten(string? s)
    {
        s = (s ?? "").Trim().ReplaceLineEndings(" ");
        return s.Length <= 200 ? s : s[..200] + "…";
    }

    /// <summary>True for localhost, loopback, private-range IPv4 and *.local hosts (local LLM servers need no key).</summary>
    public static bool IsLocalHost(Uri uri)
    {
        if (uri.IsLoopback)
            return true;
        var host = uri.IdnHost;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
            return true;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal)
                return true;
            var b = ip.GetAddressBytes();
            if (b.Length == 4)
                return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
        }
        return false;
    }

    /// <summary>Parses a user-entered base URL ("localhost:11434/v1", "https://x/"), adding http(s):// if missing.</summary>
    public static Uri ParseBaseUrl(string? raw, string serviceName)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0)
            throw new InvalidOperationException($"Не указан адрес сервиса {serviceName}. Укажите URL в настройках перевода.");
        if (!s.Contains("://", StringComparison.Ordinal))
            s = (s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || s.StartsWith("127.", StringComparison.Ordinal) ? "http://" : "https://") + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException($"Некорректный адрес сервиса {serviceName}: «{raw}».");
        return uri;
    }

    /// <summary>Appends a relative path to a base URI, keeping the base path ("http://h/v1" + "chat/completions").</summary>
    public static Uri Combine(Uri baseUri, string relative)
    {
        var left = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new Uri(left + "/" + relative.TrimStart('/') + baseUri.Query);
    }
}
