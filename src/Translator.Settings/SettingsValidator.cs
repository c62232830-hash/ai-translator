using Translator.Core.Settings;

namespace Translator.Settings;

/// <summary>Repairs null sections/strings and clamps every numeric setting into its supported range, in place.</summary>
public static class SettingsValidator
{
    public static void Normalize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var defaults = new AppSettings();

        settings.General ??= new GeneralSettings();
        settings.Audio ??= new AudioSettings();
        settings.Recognition ??= new RecognitionSettings();
        settings.Translation ??= new TranslationSettings();
        settings.Overlay ??= new OverlaySettings();
        settings.Gaming ??= new GamingSettings();
        settings.Hotkeys ??= new HotkeySettings();

        NormalizeGeneral(settings.General, defaults.General);
        NormalizeAudio(settings.Audio, defaults.Audio);
        NormalizeRecognition(settings.Recognition, defaults.Recognition);
        NormalizeTranslation(settings.Translation, defaults.Translation);
        NormalizeOverlay(settings.Overlay, defaults.Overlay);
        NormalizeGaming(settings.Gaming, defaults.Gaming);
        NormalizeHotkeys(settings.Hotkeys, defaults.Hotkeys);
    }

    private static void NormalizeGeneral(GeneralSettings s, GeneralSettings d)
    {
        s.SourceLanguage = NonEmpty(s.SourceLanguage, d.SourceLanguage);
        s.TargetLanguage = NonEmpty(s.TargetLanguage, d.TargetLanguage);
    }

    private static void NormalizeAudio(AudioSettings s, AudioSettings d)
    {
        if (!Enum.IsDefined(s.Source)) s.Source = d.Source;
        s.MicrophoneGain = Clamp(s.MicrophoneGain, 0.1f, 4f, d.MicrophoneGain);
        s.Sensitivity = Clamp(s.Sensitivity, 0f, 1f, d.Sensitivity);
        s.EndOfSpeechSilenceMs = Math.Clamp(s.EndOfSpeechSilenceMs, 200, 3000);
        s.MaxSegmentMs = Math.Clamp(s.MaxSegmentMs, 3000, 30000);
        s.PartialIntervalMs = s.PartialIntervalMs <= 0 ? 0 : Math.Clamp(s.PartialIntervalMs, 500, 5000);
    }

    private static void NormalizeRecognition(RecognitionSettings s, RecognitionSettings d)
    {
        s.ModelId = NonEmpty(s.ModelId, d.ModelId);
        s.MinConfidence = Clamp(s.MinConfidence, 0f, 1f, d.MinConfidence);
    }

    private static void NormalizeTranslation(TranslationSettings s, TranslationSettings d)
    {
        s.ProviderId = NonEmpty(s.ProviderId, d.ProviderId).Trim().ToLowerInvariant();
        s.ContextSentences = Math.Clamp(s.ContextSentences, 0, 10);
        s.TimeoutSeconds = Math.Clamp(s.TimeoutSeconds, 3, 60);
        s.DeepLApiKey = (s.DeepLApiKey ?? "").Trim();
        s.OpenAiApiKey = (s.OpenAiApiKey ?? "").Trim();
        s.GeminiApiKey = (s.GeminiApiKey ?? "").Trim();
        s.GeminiModel = NonEmpty(s.GeminiModel, d.GeminiModel).Trim();
        s.LibreTranslateApiKey = (s.LibreTranslateApiKey ?? "").Trim();
        s.OpenAiBaseUrl = NonEmpty(s.OpenAiBaseUrl, d.OpenAiBaseUrl).Trim();
        s.OpenAiModel = NonEmpty(s.OpenAiModel, d.OpenAiModel).Trim();
        s.LibreTranslateUrl = NonEmpty(s.LibreTranslateUrl, d.LibreTranslateUrl).Trim();
    }

    private static void NormalizeOverlay(OverlaySettings s, OverlaySettings d)
    {
        // NaN Left/Top means "not positioned yet"; infinities are never valid.
        if (double.IsInfinity(s.Left)) s.Left = double.NaN;
        if (double.IsInfinity(s.Top)) s.Top = double.NaN;
        s.Width = Clamp(s.Width, 200, 10000, d.Width);
        s.Height = Clamp(s.Height, 60, 10000, d.Height);
        s.Opacity = Clamp(s.Opacity, 0.2, 1, d.Opacity);
        s.FontSize = Clamp(s.FontSize, 10, 72, d.FontSize);
        s.MaxLines = Math.Clamp(s.MaxLines, 1, 50);
    }

    private static void NormalizeGaming(GamingSettings s, GamingSettings d)
    {
        if (!Enum.IsDefined(s.Position)) s.Position = d.Position;
        s.FontSize = Clamp(s.FontSize, 10, 72, d.FontSize);
        s.Opacity = Clamp(s.Opacity, 0.2, 1, d.Opacity);
        s.MaxLines = Math.Clamp(s.MaxLines, 1, 10);
        s.FadeAfterSeconds = Math.Clamp(s.FadeAfterSeconds, 0, 600);
        s.OffsetY = Clamp(s.OffsetY, 0, 5000, d.OffsetY);
    }

    private static void NormalizeHotkeys(HotkeySettings s, HotkeySettings d)
    {
        // Empty string is a legitimate "unassigned" value; only null is repaired.
        s.ToggleTranslation ??= d.ToggleTranslation;
        s.ToggleOverlay ??= d.ToggleOverlay;
        s.ToggleGamingMode ??= d.ToggleGamingMode;
        s.ToggleOriginal ??= d.ToggleOriginal;
        s.CopyLastTranslation ??= d.CopyLastTranslation;
    }

    private static string NonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static float Clamp(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
