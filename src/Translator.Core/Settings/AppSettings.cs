using Translator.Core.Audio;

namespace Translator.Core.Settings;

/// <summary>All user settings. Plain mutable POCO serialized to JSON by ISettingsService.</summary>
public sealed class AppSettings
{
    public GeneralSettings General { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public RecognitionSettings Recognition { get; set; } = new();
    public TranslationSettings Translation { get; set; } = new();
    public OverlaySettings Overlay { get; set; } = new();
    public GamingSettings Gaming { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
}

public sealed class GeneralSettings
{
    /// <summary>ISO 639-1 or "auto".</summary>
    public string SourceLanguage { get; set; } = "auto";
    public string TargetLanguage { get; set; } = "ru";
    public bool SaveHistory { get; set; } = true;
    public bool StartMinimizedToTray { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowOverlayOnStart { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    /// <summary>Check GitHub Releases for a new version at startup (at most once per 12 h).</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>Version the user chose to skip ("Пропустить эту версию").</summary>
    public string? SkippedUpdateVersion { get; set; }
}

public sealed class AudioSettings
{
    public CaptureSource Source { get; set; } = CaptureSource.System;
    public string? MicrophoneDeviceId { get; set; }
    public string? LoopbackDeviceId { get; set; }
    public float MicrophoneGain { get; set; } = 1.0f;
    public float Sensitivity { get; set; } = 0.6f;
    public bool NoiseSuppression { get; set; } = true;
    /// <summary>End-of-speech silence, the main latency knob (ms).</summary>
    public int EndOfSpeechSilenceMs { get; set; } = 600;
    public int MaxSegmentMs { get; set; } = 12000;
    public bool ShowPartialResults { get; set; } = true;
    public int PartialIntervalMs { get; set; } = 1500;
}

public sealed class RecognitionSettings
{
    public string ModelId { get; set; } = "large-v3-turbo-q5_0";
    public bool UseGpu { get; set; } = true;
    /// <summary>Results below this confidence are shown dimmed and marked as uncertain (0..1).</summary>
    public float MinConfidence { get; set; } = 0.35f;
}

public sealed class TranslationSettings
{
    /// <summary>"google", "mymemory", "deepl", "openai", "gemini", "libretranslate", "none".</summary>
    public string ProviderId { get; set; } = "google";
    public int ContextSentences { get; set; } = 3;
    public bool TranslatePartials { get; set; } = false;
    public string DeepLApiKey { get; set; } = "";
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAiApiKey { get; set; } = "";
    public string OpenAiModel { get; set; } = "gpt-4o-mini";
    /// <summary>Google AI Studio key (https://aistudio.google.com/apikey).</summary>
    public string GeminiApiKey { get; set; } = "";
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string LibreTranslateUrl { get; set; } = "https://libretranslate.com";
    public string LibreTranslateApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 15;
}

public enum OverlayPosition { Custom, BottomCenter, TopCenter, BottomLeft, BottomRight }

public sealed class OverlaySettings
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 760;
    public double Height { get; set; } = 220;
    public double Opacity { get; set; } = 0.85;
    public double FontSize { get; set; } = 20;
    public bool ShowOriginal { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public int MaxLines { get; set; } = 6;
}

public sealed class GamingSettings
{
    public OverlayPosition Position { get; set; } = OverlayPosition.BottomCenter;
    public double FontSize { get; set; } = 26;
    public double Opacity { get; set; } = 0.75;
    public bool ShowOriginal { get; set; } = false;
    /// <summary>Mouse clicks pass through the overlay to the game.</summary>
    public bool ClickThrough { get; set; } = true;
    public int MaxLines { get; set; } = 2;
    /// <summary>Seconds after which an idle subtitle line fades away (0 = never).</summary>
    public int FadeAfterSeconds { get; set; } = 8;
    public double OffsetY { get; set; } = 120;
}

/// <summary>Hotkeys as strings like "Ctrl+Shift+T". Registered globally via RegisterHotKey, so only the exact combo is taken.</summary>
public sealed class HotkeySettings
{
    public string ToggleTranslation { get; set; } = "Ctrl+Shift+T";
    public string ToggleOverlay { get; set; } = "Ctrl+Shift+O";
    public string ToggleGamingMode { get; set; } = "Ctrl+Shift+G";
    public string ToggleOriginal { get; set; } = "Ctrl+Shift+H";
    public string CopyLastTranslation { get; set; } = "Ctrl+Shift+C";
}

public interface ISettingsService
{
    AppSettings Current { get; }
    string SettingsDirectory { get; }
    void Load();
    /// <summary>Persists Current (atomic write) and raises Changed.</summary>
    void Save();
    event EventHandler? Changed;
}
