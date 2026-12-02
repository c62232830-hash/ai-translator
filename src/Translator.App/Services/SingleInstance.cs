namespace Translator.App.Services;

/// <summary>Named-mutex single instance guard. A second launch signals the first one (named event) and exits.</summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\AITranslator.RealtimeTranslator.SingleInstance";
    private const string EventName = @"Local\AITranslator.RealtimeTranslator.Activate";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly bool _owns;
    private RegisteredWaitHandle? _wait;

    public SingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out _owns);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
    }

    public bool IsFirstInstance => _owns;

    /// <summary>Called by a second instance: asks the first one to show its window.</summary>
    public void SignalFirstInstance()
    {
        try { _activate.Set(); } catch { /* first instance might be closing */ }
    }

    /// <summary>Invokes <paramref name="onActivate"/> (on a thread-pool thread) whenever another instance starts.</summary>
    public void ListenForActivation(Action onActivate)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => onActivate(), null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        if (_owns)
        {
            try { _mutex.ReleaseMutex(); } catch { /* not owned by this thread anymore */ }
        }
        _mutex.Dispose();
        _activate.Dispose();
    }
}
