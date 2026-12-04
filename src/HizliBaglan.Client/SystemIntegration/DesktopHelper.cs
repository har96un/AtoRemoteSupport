using System.Runtime.InteropServices;

namespace HizliBaglan.Client.SystemIntegration;

/// <summary>
/// Synchronizes the calling worker thread with the active Windows input desktop
/// (e.g. Default, Winlogon, or UAC secure desktop) when running as SYSTEM.
/// </summary>
public static class DesktopHelper
{
    private const uint DESKTOP_ALL_ACCESS = 0x000F01FF;
    private const int UOI_NAME = 2;

    /// <summary>
    /// Ensures the current thread is attached to the active input desktop.
    /// Returns <c>true</c> if the thread switched to a different desktop; otherwise <c>false</c>.
    /// Never throws.
    /// </summary>
    public static bool SyncThreadToInputDesktop()
    {
        IntPtr hInputDesk = IntPtr.Zero;
        try
        {
            hInputDesk = OpenInputDesktop(0, false, DESKTOP_ALL_ACCESS);
            if (hInputDesk == IntPtr.Zero)
                return false;

            IntPtr hThreadDesk = GetThreadDesktop(GetCurrentThreadId());
            string? currentName = GetDesktopName(hThreadDesk);
            string? inputName = GetDesktopName(hInputDesk);

            if (string.IsNullOrEmpty(inputName) ||
                string.Equals(currentName, inputName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return SetThreadDesktop(hInputDesk);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (hInputDesk != IntPtr.Zero)
            {
                try { CloseDesktop(hInputDesk); } catch { }
            }
        }
    }

    private static unsafe string? GetDesktopName(IntPtr hDesk)
    {
        if (hDesk == IntPtr.Zero)
            return null;

        byte* buffer = stackalloc byte[512];
        if (!GetUserObjectInformationW(hDesk, UOI_NAME, (IntPtr)buffer, 512, out uint needed) || needed == 0)
            return null;

        return Marshal.PtrToStringUni((IntPtr)buffer);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, [MarshalAs(UnmanagedType.Bool)] bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, IntPtr pvInfo, uint nLength, out uint lpnLengthNeeded);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr hDesktop);
}
