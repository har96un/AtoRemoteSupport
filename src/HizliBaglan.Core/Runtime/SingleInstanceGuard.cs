namespace HizliBaglan.Core.Runtime;

/// <summary>
/// Ensures only a single instance of an application runs per user session,
/// and wakes the existing instance when a duplicate launch is attempted.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private Thread? _listenerThread;
    private int _disposed;

    public bool IsPrimaryInstance { get; }

    public SingleInstanceGuard(string appKey)
    {
        _mutex = new Mutex(initiallyOwned: true, name: $@"Local\{appKey}_Mutex", createdNew: out bool isPrimary);
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{appKey}_Activate");
        IsPrimaryInstance = isPrimary;

        if (!isPrimary)
        {
            try { _activateEvent.Set(); } catch { }
        }
    }

    public void StartActivationListener(Action onActivate)
    {
        if (!IsPrimaryInstance || _listenerThread is not null)
            return;

        _listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _activateEvent, _stopEvent.WaitHandle };
            while (Volatile.Read(ref _disposed) == 0)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 1 || Volatile.Read(ref _disposed) != 0)
                    break;

                try { onActivate(); } catch { }
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceListener"
        };
        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _stopEvent.Set();
        try { _listenerThread?.Join(500); } catch { }

        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }

        _mutex.Dispose();
        _activateEvent.Dispose();
        _stopEvent.Dispose();
    }
}
