using System.Diagnostics;
using System.Net;
using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>
/// Thread-safe translation front-end: picks the provider from settings on every call, keeps a rolling
/// context of recent source sentences, caches repeated lines, applies per-attempt timeouts and retries
/// transient failures with exponential backoff. When Google is rate-limited or keeps failing, the line is
/// translated by MyMemory instead and Google is skipped for <see cref="GoogleCooldown"/> (circuit breaker).
/// </summary>
public sealed class TranslationService : ITranslationService, IDisposable
{
    public const int MaxAttempts = 3;
    /// <summary>How long Google is bypassed (MyMemory used directly) after a rate-limit or persistent failure.</summary>
    public static readonly TimeSpan GoogleCooldown = TimeSpan.FromSeconds(60);
    private const int CacheCapacity = 256;
    private const int MaxContextSentences = 10;
    private const string TestPhrase = "Hello, how are you?";
    private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    private readonly ISettingsService _settings;
    private readonly HttpClient? _ownedHttp;
    private readonly Dictionary<string, ITranslationProvider> _providers;
    private readonly LruCache<string, string> _cache = new(CacheCapacity);
    private long _googleBlockedUntil; // Environment.TickCount64 deadline; 0 = closed breaker

    private readonly Lock _contextLock = new();
    private readonly Queue<string> _context = new();
    private string? _contextSourceLanguage;

    public TranslationService(ISettingsService settings, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (httpClient is null)
            _ownedHttp = httpClient = CreateDefaultHttpClient();

        _settings = settings;
        (_providers, Providers) = Register(
        [
            new GoogleTranslateProvider(httpClient),
            new MyMemoryProvider(httpClient),
            new DeepLProvider(httpClient),
            new OpenAiCompatibleProvider(httpClient),
            new GeminiProvider(httpClient),
            new LibreTranslateProvider(httpClient),
            new PassthroughProvider(),
        ]);
    }

    /// <summary>Uses a custom provider set (alternative endpoints, extra providers, tests). Ids must be unique.
    /// Unknown ProviderId falls back to "google" if present, else the first provider; Google→MyMemory fallback
    /// applies when both ids are registered.</summary>
    public TranslationService(ISettingsService settings, IEnumerable<ITranslationProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(providers);
        _settings = settings;
        (_providers, Providers) = Register(providers.ToArray());
    }

    public IReadOnlyList<TranslationProviderInfo> Providers { get; }

    private static (Dictionary<string, ITranslationProvider>, IReadOnlyList<TranslationProviderInfo>) Register(ITranslationProvider[] providers)
    {
        if (providers.Length == 0)
            throw new ArgumentException("Нужен хотя бы один провайдер перевода.", nameof(providers));
        return (providers.ToDictionary(p => p.Info.Id, StringComparer.OrdinalIgnoreCase),
                providers.Select(p => p.Info).ToArray());
    }

    public async Task<TranslationResult> TranslateAsync(
        string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ct.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();

        var source = NormalizeLanguage(sourceLanguage);
        var target = NormalizeLanguage(targetLanguage);
        if (target == "auto")
            throw new ArgumentException("Язык перевода не может быть «Автоопределение».", nameof(targetLanguage));

        var trimmed = text.Trim();
        if (trimmed.Length == 0 || source == target)
            return new TranslationResult(trimmed, PassthroughProvider.ProviderId, stopwatch.Elapsed);

        var settings = _settings.Current.Translation;
        var provider = ResolveProvider(settings.ProviderId);
        if (provider is PassthroughProvider)
            return new TranslationResult(trimmed, provider.Info.Id, stopwatch.Elapsed);

        var fallback = FallbackFor(provider);
        if (fallback is not null && IsGoogleBlocked())
            (provider, fallback) = (fallback, null);

        var context = TakeContext(source, settings.ContextSentences, provider.Info.SupportsContext);
        var request = new TranslationRequest { Text = trimmed, SourceLanguage = source, TargetLanguage = target, Context = context };

        string translated;
        try
        {
            translated = await TranslateCachedAsync(provider, request, settings, failFastOnRateLimit: fallback is not null, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (fallback is not null && IsFallbackWorthy(ex))
        {
            Volatile.Write(ref _googleBlockedUntil, Environment.TickCount64 + (long)GoogleCooldown.TotalMilliseconds);
            provider = fallback;
            translated = await TranslateCachedAsync(provider, request with { Context = [] }, settings, false, ct).ConfigureAwait(false);
        }

        RememberContext(source, trimmed);
        return new TranslationResult(translated, provider.Info.Id, stopwatch.Elapsed);
    }

    private async Task<string> TranslateCachedAsync(
        ITranslationProvider provider, TranslationRequest request, TranslationSettings settings, bool failFastOnRateLimit, CancellationToken ct)
    {
        var cacheKey = BuildCacheKey(provider, settings, request.SourceLanguage, request.TargetLanguage, request.Text);
        if (_cache.TryGet(cacheKey, out var cached))
            return cached;
        var translated = await ExecuteWithRetryAsync(provider, request, settings, ct, failFastOnRateLimit).ConfigureAwait(false);
        _cache.Set(cacheKey, translated);
        return translated;
    }

    /// <summary>MyMemory backs up Google only (both free, keyless); paid/self-hosted providers report their own errors.</summary>
    private ITranslationProvider? FallbackFor(ITranslationProvider provider) =>
        string.Equals(provider.Info.Id, GoogleTranslateProvider.ProviderId, StringComparison.OrdinalIgnoreCase)
        && _providers.TryGetValue(MyMemoryProvider.ProviderId, out var fallback)
            ? fallback
            : null;

    private bool IsGoogleBlocked() => Environment.TickCount64 < Volatile.Read(ref _googleBlockedUntil);

    private static bool IsFallbackWorthy(Exception ex) =>
        ex is TimeoutException || ex is TranslationProviderException { IsTransient: true };

    public async Task<(bool Ok, string Message)> TestProviderAsync(CancellationToken ct = default)
    {
        var settings = _settings.Current.Translation;
        var provider = ResolveProvider(settings.ProviderId);
        if (provider is PassthroughProvider)
            return (true, "Перевод отключён: будет показываться только распознанный текст.");

        var target = NormalizeLanguage(_settings.Current.General.TargetLanguage);
        if (target is "auto" or "en")
            target = "ru";

        var request = new TranslationRequest { Text = TestPhrase, SourceLanguage = "en", TargetLanguage = target };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await ExecuteWithRetryAsync(provider, request, settings, ct).ConfigureAwait(false);
            return (true, $"{provider.Info.DisplayName} работает: «{TestPhrase}» → «{result}» ({stopwatch.ElapsedMilliseconds} мс).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var note = FallbackFor(provider) is not null && IsFallbackWorthy(ex)
                ? " Пока Google недоступен, строки автоматически переводятся через MyMemory."
                : "";
            return (false, ex.Message + note);
        }
    }

    public void ResetContext()
    {
        lock (_contextLock)
        {
            _context.Clear();
            _contextSourceLanguage = null;
        }
    }

    public void Dispose()
    {
        _ownedHttp?.Dispose();
    }

    private ITranslationProvider ResolveProvider(string? id) =>
        id is not null && _providers.TryGetValue(id.Trim(), out var provider)
            ? provider
            : _providers.TryGetValue(GoogleTranslateProvider.ProviderId, out var google) ? google : _providers.Values.First();

    private async Task<string> ExecuteWithRetryAsync(
        ITranslationProvider provider, TranslationRequest request, TranslationSettings settings, CancellationToken ct,
        bool failFastOnRateLimit = false)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 2, 120));

        for (var attempt = 1; ; attempt++)
        {
            Exception failure;
            TimeSpan? retryAfter = null;

            using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                attemptCts.CancelAfter(timeout);
                try
                {
                    return await provider.TranslateAsync(request, settings, attemptCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                {
                    failure = new TimeoutException(
                        $"Сервис «{provider.Info.DisplayName}» не ответил за {timeout.TotalSeconds:0} с.", ex);
                }
                catch (HttpRequestException ex)
                {
                    failure = new TranslationProviderException(
                        $"Нет связи с сервисом «{provider.Info.DisplayName}». Проверьте подключение к интернету или адрес сервера.",
                        isTransient: true, ex.StatusCode, innerException: ex);
                }
                catch (TranslationProviderException ex) when (ex.IsTransient)
                {
                    failure = ex;
                    retryAfter = ex.RetryAfter;
                }
            }

            var rateLimited = failure is TranslationProviderException { StatusCode: HttpStatusCode.TooManyRequests };
            if (attempt >= MaxAttempts || (failFastOnRateLimit && rateLimited))
                throw failure;

            var backoff = BaseRetryDelay * Math.Pow(2, attempt - 1) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 150));
            if (retryAfter is { } ra && ra > backoff)
                backoff = ra;
            if (backoff > MaxRetryDelay)
                backoff = MaxRetryDelay;
            await Task.Delay(backoff, ct).ConfigureAwait(false);
        }
    }

    private IReadOnlyList<string> TakeContext(string source, int requested, bool supported)
    {
        lock (_contextLock)
        {
            if (!string.Equals(_contextSourceLanguage, source, StringComparison.Ordinal))
            {
                _context.Clear();
                _contextSourceLanguage = source;
            }
            var count = Math.Clamp(requested, 0, MaxContextSentences);
            if (!supported || count == 0 || _context.Count == 0)
                return [];
            return _context.Skip(Math.Max(0, _context.Count - count)).ToArray();
        }
    }

    private void RememberContext(string source, string sentence)
    {
        lock (_contextLock)
        {
            if (!string.Equals(_contextSourceLanguage, source, StringComparison.Ordinal))
                return; // language switched while this call was in flight; the sentence belongs to the old context
            _context.Enqueue(sentence);
            while (_context.Count > MaxContextSentences)
                _context.Dequeue();
        }
    }

    private static string BuildCacheKey(
        ITranslationProvider provider, TranslationSettings settings, string source, string target, string text)
    {
        var variant = provider.Info.Id switch
        {
            OpenAiCompatibleProvider.ProviderId => $"{settings.OpenAiBaseUrl}|{settings.OpenAiModel}",
            GeminiProvider.ProviderId => settings.GeminiModel,
            LibreTranslateProvider.ProviderId => settings.LibreTranslateUrl,
            _ => "",
        };
        return string.Join('\u001f', provider.Info.Id, variant, source, target, text);
    }

    private static string NormalizeLanguage(string? code)
    {
        var c = (code ?? "").Trim().ToLowerInvariant();
        return c.Length == 0 ? "auto" : c;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        var client = new HttpClient(handler)
        {
            // Per-attempt timeouts are enforced by TranslationService through cancellation.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ProviderHttp.UserAgent);
        return client;
    }
}
