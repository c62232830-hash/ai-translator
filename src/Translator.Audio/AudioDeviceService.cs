using NAudio.CoreAudioApi;
using Translator.Core.Audio;

namespace Translator.Audio;

/// <summary>
/// Enumerates active WASAPI endpoints. Microphone = capture endpoints, SystemLoopback = render
/// endpoints (captured via loopback). Raises <see cref="DevicesChanged"/> (debounced) on a
/// background thread when the topology or default devices change.
/// </summary>
public sealed class AudioDeviceService : IAudioDeviceService, IDisposable
{
    private const int DebounceMs = 300;

    private readonly DeviceNotificationClient? _notifications;
    private readonly Timer _debounce;
    private int _disposed;

    public AudioDeviceService()
    {
        _debounce = new Timer(_ => RaiseChanged(), null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            _notifications = new DeviceNotificationClient();
            _notifications.Changed += OnTopologyChanged;
        }
        catch (Exception)
        {
            // Audio service unavailable (e.g. stripped-down Windows): enumeration still works lazily.
            _notifications = null;
        }
    }

    public event EventHandler? DevicesChanged;

    public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioDeviceKind kind)
    {
        var flow = ToFlow(kind);
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = TryGetDefaultId(enumerator, flow);
            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    string id = device.ID;
                    result.Add(new AudioDeviceInfo(id, SafeName(device), kind, id == defaultId));
                }
            }
        }
        catch (Exception)
        {
            return result;
        }

        result.Sort((a, b) => a.IsDefault != b.IsDefault
            ? (a.IsDefault ? -1 : 1)
            : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    public AudioDeviceInfo? GetDefault(AudioDeviceKind kind)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(ToFlow(kind), Role.Multimedia);
            return new AudioDeviceInfo(device.ID, SafeName(device), kind, true);
        }
        catch (Exception)
        {
            return null; // no default endpoint of this kind
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_notifications is not null)
        {
            _notifications.Changed -= OnTopologyChanged;
            _notifications.Dispose();
        }

        _debounce.Dispose();
    }

    internal static DataFlow ToFlow(AudioDeviceKind kind) =>
        kind == AudioDeviceKind.Microphone ? DataFlow.Capture : DataFlow.Render;

    internal static string SafeName(MMDevice device)
    {
        try
        {
            return device.FriendlyName;
        }
        catch (Exception)
        {
            return device.ID;
        }
    }

    private static string? TryGetDefaultId(MMDeviceEnumerator enumerator, DataFlow flow)
    {
        try
        {
            if (!enumerator.HasDefaultAudioEndpoint(flow, Role.Multimedia))
            {
                return null;
            }

            using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return device.ID;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnTopologyChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _debounce.Change(DebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // Raced with Dispose.
        }
    }

    private void RaiseChanged()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
