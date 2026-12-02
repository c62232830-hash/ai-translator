using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Recognition;

namespace Translator.App.Services;

/// <summary>Read-only facts about the recognizer for the UI (GPU device, fallback reason) and the
/// "GPU enabled at process start" flag: the native Whisper runtime is chosen once per process,
/// so turning GPU on after starting on CPU requires an app restart.</summary>
public sealed class RecognitionInfo
{
    private readonly ISpeechRecognizer _recognizer;

    public RecognitionInfo(ISpeechRecognizer recognizer, ISettingsService settings)
    {
        _recognizer = recognizer;
        GpuEnabledAtStartup = settings.Current.Recognition.UseGpu;
    }

    public bool GpuEnabledAtStartup { get; }
    public bool IsLoaded => _recognizer.IsLoaded;
    public string Backend => _recognizer.Backend;
    public string? GpuDevice => (_recognizer as WhisperRecognizer)?.GpuDevice;
    public string? GpuFallbackReason => (_recognizer as WhisperRecognizer)?.GpuFallbackReason;
}
