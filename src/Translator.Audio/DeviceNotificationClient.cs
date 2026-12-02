using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Translator.Audio;

/// <summary>
/// Owns an <see cref="MMDeviceEnumerator"/> registration for endpoint notifications and
/// re-publishes them as .NET events (raised on the COM notification thread; handlers must be cheap).
/// </summary>
internal sealed class DeviceNotificationClient : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator;
    private bool _registered;

    public DeviceNotificationClient()
    {
        _enumerator = new MMDeviceEnumerator();
        _registered = _enumerator.RegisterEndpointNotificationCallback(this) == 0;
    }

    /// <summary>Any topology change (added/removed/state/default).</summary>
    public event Action? Changed;

    public event Action<DataFlow, Role, string?>? DefaultDeviceChanged;

    public event Action<string, DeviceState>? DeviceStateChanged;

    public event Action<string>? DeviceRemoved;

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
        DeviceStateChanged?.Invoke(deviceId, newState);
        Changed?.Invoke();
    }

    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) => Changed?.Invoke();

    void IMMNotificationClient.OnDeviceRemoved(string deviceId)
    {
        DeviceRemoved?.Invoke(deviceId);
        Changed?.Invoke();
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        DefaultDeviceChanged?.Invoke(flow, role, defaultDeviceId);
        Changed?.Invoke();
    }

    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }

    public void Dispose()
    {
        if (_registered)
        {
            try
            {
                _enumerator.UnregisterEndpointNotificationCallback(this);
            }
            catch (Exception)
            {
                // The audio service may already be gone during shutdown; nothing to recover.
            }

            _registered = false;
        }

        _enumerator.Dispose();
    }
}
