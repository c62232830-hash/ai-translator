using System.Text.RegularExpressions;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace Translator.Recognition;

/// <summary>
/// Process-wide Whisper.net native runtime setup. The native library is chosen once per process
/// (Whisper.net limitation): with GPU enabled the order is CUDA → Vulkan → CPU, otherwise CPU only.
/// Native log output is captured to find out which compute device whisper.cpp actually initialized.
/// </summary>
internal static partial class WhisperRuntime
{
    private static readonly Lock Sync = new();
    private static readonly Lock CaptureScope = new();
    private static readonly List<string> Captured = [];
    private static bool _configured;
    private static bool _capturing;

    /// <summary>The native library variant that was loaded, or null before the first model load.</summary>
    public static RuntimeLibrary? LoadedLibrary => RuntimeOptions.LoadedLibrary;

    /// <summary>Configures the library search order. Only the first call has an effect.</summary>
    public static void EnsureConfigured(bool preferGpu)
    {
        lock (Sync)
        {
            if (_configured) return;
            _configured = true;
            RuntimeOptions.RuntimeLibraryOrder = preferGpu
                ? [RuntimeLibrary.Cuda, RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
                : [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
            LogProvider.AddLogger(OnNativeLog);
        }
    }

    /// <summary>Runs <paramref name="action"/> while collecting native log lines.</summary>
    public static (T Result, IReadOnlyList<string> Log) Capture<T>(Func<T> action)
    {
        // Model loads are serialized process-wide so captured lines belong to exactly one load.
        lock (CaptureScope)
        {
            lock (Sync)
            {
                Captured.Clear();
                _capturing = true;
            }
            try
            {
                var result = action();
                lock (Sync) return (result, Captured.ToArray());
            }
            finally
            {
                lock (Sync) _capturing = false;
            }
        }
    }

    /// <summary>
    /// Determines the effective compute backend from the loaded library and the model-load log:
    /// whisper.cpp reports where the weights were placed ("whisper_model_load: Vulkan0 total size = …")
    /// and the device list ("ggml_vulkan: 0 = NVIDIA GeForce RTX 5060 (NVIDIA) | …").
    /// </summary>
    public static (string Backend, string? Device) DetectBackend(bool gpuRequested, IReadOnlyList<string> log)
    {
        if (!gpuRequested) return ("CPU", null);

        var library = LoadedLibrary switch
        {
            RuntimeLibrary.Cuda => "CUDA",
            RuntimeLibrary.Vulkan => "Vulkan",
            _ => null,
        };
        if (library is null) return ("CPU", null);

        string? device = null;
        var weightsOnGpu = false;
        foreach (var line in log)
        {
            if (WeightsOnGpuRegex().IsMatch(line)) weightsOnGpu = true;
            var m = DeviceRegex().Match(line);
            if (m.Success && device is null) device = m.Groups["dev"].Value.Trim();
        }
        return weightsOnGpu ? (library, device) : ("CPU", null);
    }

    private static void OnNativeLog(WhisperLogLevel level, string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (Sync)
        {
            if (_capturing && Captured.Count < 2000) Captured.Add(message.TrimEnd());
        }
    }

    [GeneratedRegex(@"(?:CUDA|Vulkan)\d+\s+total size", RegexOptions.IgnoreCase)]
    private static partial Regex WeightsOnGpuRegex();

    // "ggml_vulkan: 0 = NVIDIA GeForce RTX 5060 (NVIDIA) | uma: 0 …" / "  Device 0: NVIDIA GeForce RTX 5060, compute capability 12.0"
    [GeneratedRegex(@"(?:ggml_vulkan:\s*\d+\s*=|Device\s+\d+:)\s*(?<dev>[^|(,\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceRegex();
}
