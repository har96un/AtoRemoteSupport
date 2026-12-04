using System.Runtime.InteropServices;
using System.Text;
using HizliBaglan.Client.Config;

namespace HizliBaglan.Client.Service;

/// <summary>
/// Pure Win32 Windows Service host for AtoRemoteSupportService.
/// Runs as LocalSystem and spawns/monitors an elevated --system-agent child
/// inside the active Windows console session (Winlogon / UAC / user desktop).
/// </summary>
public static class WindowsServiceHost
{
    public const string ServiceName = "AtoRemoteSupportService";

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_START_PENDING = 0x00000002;
    private const uint SERVICE_STOP_PENDING = 0x00000003;
    private const uint SERVICE_RUNNING = 0x00000004;

    private const uint SERVICE_ACCEPT_STOP = 0x00000001;
    private const uint SERVICE_ACCEPT_SHUTDOWN = 0x00000004;
    private const uint SERVICE_ACCEPT_SESSIONCHANGE = 0x00000080;

    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_CONTROL_INTERROGATE = 0x00000004;
    private const uint SERVICE_CONTROL_SHUTDOWN = 0x00000005;
    private const uint SERVICE_CONTROL_SESSIONCHANGE = 0x0000000E;

    private const uint NO_ERROR = 0;
    private const uint INVALID_SESSION_ID = 0xFFFFFFFF;
    private const uint WAIT_TIMEOUT = 0x00000102;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int TOKEN_SESSION_ID = 12;
    private const int SECURITY_IMPERSONATION = 2;
    private const int TOKEN_PRIMARY = 1;
    private const uint CREATE_NO_WINDOW = 0x08000000;

    private static readonly ManualResetEvent _stopEvent = new(false);
    private static readonly AutoResetEvent _sessionChangedEvent = new(false);

    // Keep delegates pinned in static fields for the lifetime of the service dispatch.
    private static ServiceMainProc? _serviceMainDelegate;
    private static HandlerExProc? _handlerExDelegate;

    private static IntPtr _statusHandle;
    private static uint _checkPoint = 1;
    private static IntPtr _childProcessHandle;
    private static uint _childSessionId = INVALID_SESSION_ID;

    public static void Run()
    {
        _serviceMainDelegate = ServiceMain;
        IntPtr serviceNamePtr = Marshal.StringToHGlobalUni(ServiceName);
        try
        {
            var table = new SERVICE_TABLE_ENTRYW[2];
            table[0] = new SERVICE_TABLE_ENTRYW
            {
                lpServiceName = serviceNamePtr,
                lpServiceProc = Marshal.GetFunctionPointerForDelegate(_serviceMainDelegate)
            };
            table[1] = default;

            StartServiceCtrlDispatcherW(table);
        }
        finally
        {
            Marshal.FreeHGlobal(serviceNamePtr);
        }
    }

    private static void ServiceMain(uint dwArgc, IntPtr lpszArgv)
    {
        _stopEvent.Reset();
        _handlerExDelegate = ServiceControlHandler;
        _statusHandle = RegisterServiceCtrlHandlerExW(ServiceName, _handlerExDelegate, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
            return;

        ReportStatus(SERVICE_START_PENDING, NO_ERROR, 3000);

        try
        {
            ReportStatus(SERVICE_RUNNING, NO_ERROR, 0);
            MonitorLoop();
        }
        catch
        {
            // Ensure SCM is always notified of stop even on unexpected failure.
        }
        finally
        {
            TerminateChildProcess();
            ReportStatus(SERVICE_STOPPED, NO_ERROR, 0);
        }
    }

    private static uint ServiceControlHandler(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
    {
        switch (dwControl)
        {
            case SERVICE_CONTROL_STOP:
            case SERVICE_CONTROL_SHUTDOWN:
                ReportStatus(SERVICE_STOP_PENDING, NO_ERROR, 5000);
                _stopEvent.Set();
                return NO_ERROR;

            case SERVICE_CONTROL_SESSIONCHANGE:
                _sessionChangedEvent.Set();
                return NO_ERROR;

            case SERVICE_CONTROL_INTERROGATE:
                return NO_ERROR;

            default:
                return NO_ERROR;
        }
    }

    private static void MonitorLoop()
    {
        string exePath = Environment.ProcessPath ?? ClientConfig.InstalledExePath;
        WaitHandle[] waitHandles = [_stopEvent, _sessionChangedEvent];

        while (!_stopEvent.WaitOne(0))
        {
            uint activeSessionId = WTSGetActiveConsoleSessionId();

            if (_childProcessHandle != IntPtr.Zero)
            {
                uint waitRes = WaitForSingleObject(_childProcessHandle, 0);
                if (waitRes != WAIT_TIMEOUT)
                {
                    // Child exited on its own
                    CloseHandle(_childProcessHandle);
                    _childProcessHandle = IntPtr.Zero;
                    _childSessionId = INVALID_SESSION_ID;
                }
                else if (activeSessionId == INVALID_SESSION_ID || activeSessionId != _childSessionId)
                {
                    // Active console session changed or disconnected
                    TerminateChildProcess();
                }
            }

            if (activeSessionId != INVALID_SESSION_ID && _childProcessHandle == IntPtr.Zero)
            {
                if (!LaunchSystemAgentInSession(exePath, activeSessionId, out IntPtr hProcess))
                {
                    // Back off briefly before retry if launch failed
                    if (WaitHandle.WaitAny(waitHandles, 3000) == 0)
                        break;
                    continue;
                }

                _childProcessHandle = hProcess;
                _childSessionId = activeSessionId;
            }

            int signaled = WaitHandle.WaitAny(waitHandles, 2000);
            if (signaled == 0)
                break;
        }
    }

    private static bool LaunchSystemAgentInSession(string exePath, uint sessionId, out IntPtr hProcess)
    {
        hProcess = IntPtr.Zero;
        IntPtr hCurrentToken = IntPtr.Zero;
        IntPtr hDupToken = IntPtr.Zero;

        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), MAXIMUM_ALLOWED, out hCurrentToken))
                return false;

            if (!DuplicateTokenEx(
                hCurrentToken,
                MAXIMUM_ALLOWED,
                IntPtr.Zero,
                SECURITY_IMPERSONATION,
                TOKEN_PRIMARY,
                out hDupToken))
            {
                return false;
            }

            if (!SetTokenInformation(hDupToken, TOKEN_SESSION_ID, ref sessionId, sizeof(uint)))
                return false;

            var si = new STARTUPINFOW
            {
                cb = Marshal.SizeOf<STARTUPINFOW>(),
                lpDesktop = @"winsta0\default"
            };

            var cmdLine = new StringBuilder($"\"{exePath}\" --system-agent");
            string? workingDir = Path.GetDirectoryName(exePath);

            if (!CreateProcessAsUserW(
                hDupToken,
                exePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                CREATE_NO_WINDOW,
                IntPtr.Zero,
                workingDir,
                ref si,
                out PROCESS_INFORMATION pi))
            {
                return false;
            }

            if (pi.hThread != IntPtr.Zero)
                CloseHandle(pi.hThread);

            hProcess = pi.hProcess;
            return hProcess != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (hDupToken != IntPtr.Zero) CloseHandle(hDupToken);
            if (hCurrentToken != IntPtr.Zero) CloseHandle(hCurrentToken);
        }
    }

    private static void TerminateChildProcess()
    {
        if (_childProcessHandle == IntPtr.Zero)
            return;

        try
        {
            if (WaitForSingleObject(_childProcessHandle, 0) == WAIT_TIMEOUT)
            {
                TerminateProcess(_childProcessHandle, 0);
                WaitForSingleObject(_childProcessHandle, 3000);
            }
        }
        catch { }
        finally
        {
            CloseHandle(_childProcessHandle);
            _childProcessHandle = IntPtr.Zero;
            _childSessionId = INVALID_SESSION_ID;
        }
    }

    private static void ReportStatus(uint currentState, uint win32ExitCode, uint waitHint)
    {
        if (_statusHandle == IntPtr.Zero)
            return;

        var status = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = currentState,
            dwControlsAccepted = currentState == SERVICE_START_PENDING || currentState == SERVICE_STOPPED
                ? 0
                : SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN | SERVICE_ACCEPT_SESSIONCHANGE,
            dwWin32ExitCode = win32ExitCode,
            dwServiceSpecificExitCode = 0,
            dwCheckPoint = currentState is SERVICE_RUNNING or SERVICE_STOPPED ? 0 : _checkPoint++,
            dwWaitHint = waitHint
        };

        SetServiceStatus(_statusHandle, ref status);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainProc(uint dwArgc, IntPtr lpszArgv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint HandlerExProc(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_TABLE_ENTRYW
    {
        public IntPtr lpServiceName;
        public IntPtr lpServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceCtrlDispatcherW([In] SERVICE_TABLE_ENTRYW[] lpServiceStartTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string lpServiceName, HandlerExProc lpHandlerProc, IntPtr lpContext);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetServiceStatus(IntPtr hServiceStatus, ref SERVICE_STATUS lpServiceStatus);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int ImpersonationLevel,
        int TokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        ref uint TokenInformation,
        uint TokenInformationLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        StringBuilder? lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
