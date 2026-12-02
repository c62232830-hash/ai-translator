using Translator.Core.Settings;
using Translator.Core.Translation;

namespace Translator.Translation;

/// <summary>"none": no translation, the recognized text is shown as is.</summary>
public sealed class PassthroughProvider : ITranslationProvider
{
    public const string ProviderId = "none";

    public TranslationProviderInfo Info { get; } = new(
        ProviderId,
        "Без перевода",
        "Только распознавание речи: показывается исходный текст без перевода.",
        RequiresApiKey: false,
        SupportsContext: false);

    public Task<string> TranslateAsync(TranslationRequest request, TranslationSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(request.Text);
    }
}
