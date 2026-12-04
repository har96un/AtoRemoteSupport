using System.Runtime.InteropServices;

namespace HizliBaglan.Client.SystemIntegration;

/// <summary>
/// Cross-privilege single-instance guard for a Windows user session.
/// Allows a standard user process in the same session to detect and signal
/// a SYSTEM-owned --system-agent instance without UnauthorizedAccessException.
/// </summary>
public sealed class SessionSingleInstance : IDisposable
{
    public const string DefaultAppKey = "AtoRemoteSupport_Client";

    private const uint SDDL_REVISION_1 = 1;
    private const int ERROR_ALREADY_EXISTS = 183;
    private const int ERROR_ACCESS_DENIED = 5;
    private const uint EVENT_MODIFY_STATE = 0x0002;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint INFINITE = 0xFFFFFFFF;
    private const uint WAIT_OBJECT_0 = 0;

    // Mutex: MUTEX_ALL_ACCESS (0x001F0001 = STANDARD_RIGHTS_ALL | MUTEX_MODIFY_STATE)
    private const string MutexSddl = "D:(A;;0x001F0001;;;AU)";
    // Event: EVENT_ALL_ACCESS (0x001F0003 = STANDARD_RIGHTS_ALL | EVENT_MODIFY_STATE | 0x0001)
    private const string EventSddl = "D:(A;;0x001F0003;;;AU)";

    private readonly IntPtr _hMutex;
    private readonly IntPtr _hActivateEvent;
    private readonly IntPtr _hStopEvent;
    private readonly Mutex? _fallbackMutex;
    private readonly EventWaitHandle? _fallbackActivateEvent;
    private readonly ManualResetEventSlim? _fallbackStopEvent;
    private readonly bool _usingWin32;

    private Thread? _listenerThread;
    private int _disposed;

    public bool IsPrimaryInstance { get; }

    public SessionSingleInstance(string appKey = DefaultAppKey)
    {
        string mutexName = $@"Local\{appKey}_Mutex";
        string activateName = $@"Local\{appKey}_Activate";

        if (TryInitWin32(mutexName, activateName, out _hMutex, out _hActivateEvent, out _hStopEvent, out bool isPrimary))
        {
            _usingWin32 = true;
            IsPrimaryInstance = isPrimary;
            if (!isPrimary)
                SignalActivationWin32(activateName);
            return;
        }

        // Managed fallback if SDDL creation fails
        _fallbackStopEvent = new ManualResetEventSlim(false);
        try
        {
            _fallbackMutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out isPrimary);
        }
        catch (UnauthorizedAccessException)
        {
            isPrimary = false;
        }

        try
        {
            _fallbackActivateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
        }
        catch (UnauthorizedAccessException)
        {
            _fallbackActivateEvent = null;
        }

        IsPrimaryInstance = isPrimary;
        if (!isPrimary)
        {
            try { _fallbackActivateEvent?.Set(); } catch { }
        }
    }

    public void StartActivationListener(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        if (!IsPrimaryInstance || _listenerThread is not null || Volatile.Read(ref _disposed) != 0)
            return;

        if (_usingWin32 && (_hActivateEvent == IntPtr.Zero || _hStopEvent == IntPtr.Zero))
            return;
        if (!_usingWin32 && (_fallbackActivateEvent is null || _fallbackStopEvent is null))
            return;

        _listenerThread = new Thread(() =>
        {
            if (_usingWin32)
            {
                IntPtr[] handles = [_hActivateEvent, _hStopEvent];
                while (Volatile.Read(ref _disposed) == 0)
                {
                    uint res = WaitForMultipleObjects(2, handles, false, INFINITE);
                    if (res != WAIT_OBJECT_0 || Volatile.Read(ref _disposed) != 0)
                        break;

                    try { onActivate(); } catch { }
                }
            }
            else
            {
                var handles = new WaitHandle[] { _fallbackActivateEvent!, _fallbackStopEvent!.WaitHandle };
                while (Volatile.Read(ref _disposed) == 0)
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 1 || Volatile.Read(ref _disposed) != 0)
                        break;

                    try { onActivate(); } catch { }
                }
            }
        })
        {
            IsBackground = true,
            Name = "SessionSingleInstanceListener"
        };
        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_usingWin32)
        {
            if (_hStopEvent != IntPtr.Zero)
                SetEvent(_hStopEvent);

            try { _listenerThread?.Join(500); } catch { }

            if (IsPrimaryInstance && _hMutex != IntPtr.Zero)
            {
                try { ReleaseMutex(_hMutex); } catch { }
            }

            if (_hMutex != IntPtr.Zero) CloseHandle(_hMutex);
            if (_hActivateEvent != IntPtr.Zero) CloseHandle(_hActivateEvent);
            if (_hStopEvent != IntPtr.Zero) CloseHandle(_hStopEvent);
        }
        else
        {
            _fallbackStopEvent?.Set();
            try { _listenerThread?.Join(500); } catch { }

            if (IsPrimaryInstance && _fallbackMutex is not null)
            {
                try { _fallbackMutex.ReleaseMutex(); } catch { }
            }

            _fallbackMutex?.Dispose();
            _fallbackActivateEvent?.Dispose();
            _fallbackStopEvent?.Dispose();
        }
    }

    private static bool TryInitWin32(
        string mutexName,
        string activateName,
        out IntPtr hMutex,
        out IntPtr hActivateEvent,
        out IntPtr hStopEvent,
        out bool isPrimary)
    {
        hMutex = IntPtr.Zero;
        hActivateEvent = IntPtr.Zero;
        hStopEvent = IntPtr.Zero;
        isPrimary = false;

        IntPtr pMutexSd = IntPtr.Zero;
        IntPtr pEventSd = IntPtr.Zero;

        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(MutexSddl, SDDL_REVISION_1, out pMutexSd, IntPtr.Zero))
                return false;

            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(EventSddl, SDDL_REVISION_1, out pEventSd, IntPtr.Zero))
                return false;

            var mutexSa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = pMutexSd,
                bInheritHandle = false
            };

            hMutex = CreateMutexW(ref mutexSa, true, mutexName);
            int mutexErr = Marshal.GetLastWin32Error();

            if (hMutex == IntPtr.Zero)
            {
                if (mutexErr == ERROR_ACCESS_DENIED)
                {
                    isPrimary = false;
                    return true;
                }
                return false;
            }

            isPrimary = mutexErr != ERROR_ALREADY_EXISTS;

            if (isPrimary)
            {
                var eventSa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = pEventSd,
                    bInheritHandle = false
                };

                hActivateEvent = CreateEventW(ref eventSa, false, false, activateName);
                hStopEvent = CreateEventW(IntPtr.Zero, true, false, null);
                if (hActivateEvent == IntPtr.Zero || hStopEvent == IntPtr.Zero)
                {
                    if (hActivateEvent != IntPtr.Zero) CloseHandle(hActivateEvent);
                    if (hStopEvent != IntPtr.Zero) CloseHandle(hStopEvent);
                    try { ReleaseMutex(hMutex); } catch { }
                    CloseHandle(hMutex);
                    hMutex = IntPtr.Zero;
                    hActivateEvent = IntPtr.Zero;
                    hStopEvent = IntPtr.Zero;
                    return false;
                }
            }

            return true;
        }
        finally
        {
            if (pMutexSd != IntPtr.Zero) LocalFree(pMutexSd);
            if (pEventSd != IntPtr.Zero) LocalFree(pEventSd);
        }
    }

    private static void SignalActivationWin32(string activateName)
    {
        IntPtr hEvent = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, false, activateName);
        if (hEvent == IntPtr.Zero)
            hEvent = OpenEventW(EVENT_MODIFY_STATE, false, activateName);

        if (hEvent != IntPtr.Zero)
        {
            try { SetEvent(hEvent); }
            finally { CloseHandle(hEvent); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string StringSecurityDescriptor,
        uint StringSDRevision,
        out IntPtr SecurityDescriptor,
        IntPtr SecurityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateMutexW(ref SECURITY_ATTRIBUTES lpMutexAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInitialOwner, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseMutex(IntPtr hMutex);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(ref SECURITY_ATTRIBUTES lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(IntPtr lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenEventW(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(uint nCount, IntPtr[] lpHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
