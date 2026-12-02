using Translator.Core.Settings;

namespace Translator.Core.Translation;

public sealed record TranslationRequest
{
    public required string Text { get; init; }
    /// <summary>ISO 639-1 or "auto".</summary>
    public required string SourceLanguage { get; init; }
    public required string TargetLanguage { get; init; }
    /// <summary>Previous original sentences (oldest first) for context-aware providers.</summary>
    public IReadOnlyList<string> Context { get; init; } = [];
}

public sealed record TranslationResult(string Text, string ProviderId, TimeSpan Elapsed);

public sealed record TranslationProviderInfo(
    string Id,
    string DisplayName,
    string Description,
    bool RequiresApiKey,
    bool SupportsContext);

public interface ITranslationProvider
{
    TranslationProviderInfo Info { get; }
    Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct);
}

public interface ITranslationService
{
    IReadOnlyList<TranslationProviderInfo> Providers { get; }
    /// <summary>Translates using the provider selected in settings, with retries and the rolling context.
    /// Identical source/target language returns the text unchanged.</summary>
    Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default);
    /// <summary>Quick connectivity/credential check of the selected provider.</summary>
    Task<(bool Ok, string Message)> TestProviderAsync(CancellationToken ct = default);
    void ResetContext();
}
