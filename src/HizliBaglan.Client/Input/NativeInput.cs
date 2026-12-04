using System.Drawing;
using System.Runtime.InteropServices;
using HizliBaglan.Client.SystemIntegration;
using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Client.Input;

public static class NativeInput
{
    public static void HandleMouseEvent(Rectangle monitorBounds, MouseActionKind kind, float normX, float normY, short wheelDelta)
    {
        DesktopHelper.SyncThreadToInputDesktop();
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        double px = monitorBounds.X + Math.Clamp(normX, 0f, 1f) * Math.Max(1, monitorBounds.Width - 1);
        double py = monitorBounds.Y + Math.Clamp(normY, 0f, 1f) * Math.Max(1, monitorBounds.Height - 1);

        int absX = (int)Math.Round(((px - vx) * 65535.0) / Math.Max(1, vw - 1));
        int absY = (int)Math.Round(((py - vy) * 65535.0) / Math.Max(1, vh - 1));
        absX = Math.Clamp(absX, 0, 65535);
        absY = Math.Clamp(absY, 0, 65535);

        uint flags = MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_MOVE;
        uint mouseData = 0;

        switch (kind)
        {
            case MouseActionKind.LeftDown: flags |= MOUSEEVENTF_LEFTDOWN; break;
            case MouseActionKind.LeftUp: flags |= MOUSEEVENTF_LEFTUP; break;
            case MouseActionKind.RightDown: flags |= MOUSEEVENTF_RIGHTDOWN; break;
            case MouseActionKind.RightUp: flags |= MOUSEEVENTF_RIGHTUP; break;
            case MouseActionKind.MiddleDown: flags |= MOUSEEVENTF_MIDDLEDOWN; break;
            case MouseActionKind.MiddleUp: flags |= MOUSEEVENTF_MIDDLEUP; break;
            case MouseActionKind.Wheel:
                flags |= MOUSEEVENTF_WHEEL;
                mouseData = unchecked((uint)(int)wheelDelta);
                break;
            case MouseActionKind.HWheel:
                flags |= MOUSEEVENTF_HWHEEL;
                mouseData = unchecked((uint)(int)wheelDelta);
                break;
            case MouseActionKind.XButton1Down:
                flags |= MOUSEEVENTF_XDOWN;
                mouseData = 1;
                break;
            case MouseActionKind.XButton1Up:
                flags |= MOUSEEVENTF_XUP;
                mouseData = 1;
                break;
            case MouseActionKind.XButton2Down:
                flags |= MOUSEEVENTF_XDOWN;
                mouseData = 2;
                break;
            case MouseActionKind.XButton2Up:
                flags |= MOUSEEVENTF_XUP;
                mouseData = 2;
                break;
        }

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new INPUTUNION
            {
                mi = new MOUSEINPUT
                {
                    dx = absX,
                    dy = absY,
                    mouseData = mouseData,
                    dwFlags = flags
                }
            }
        };

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public static void HandleKeyEvent(ushort vk, ushort scanCode, bool isKeyUp, bool isExtended)
    {
        DesktopHelper.SyncThreadToInputDesktop();
        uint flags = 0;
        if (isKeyUp) flags |= KEYEVENTF_KEYUP;
        if (isExtended) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scanCode,
                    dwFlags = flags
                }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public static void HandleSpecialAction(SpecialActionKind action)
    {
        DesktopHelper.SyncThreadToInputDesktop();
        switch (action)
        {
            case SpecialActionKind.AltTab:
                SendCombo(0x12 /*VK_MENU*/, 0x09 /*VK_TAB*/);
                break;
            case SpecialActionKind.WinD:
                SendCombo(0x5B /*VK_LWIN*/, 0x44 /*D*/);
                break;
            case SpecialActionKind.TaskManager:
                SendCombo(0x11 /*VK_CONTROL*/, 0x10 /*VK_SHIFT*/, 0x1B /*VK_ESCAPE*/);
                break;
            case SpecialActionKind.CtrlV:
                SendCtrlV();
                break;
        }
    }

    public static void SendCtrlV() => SendCombo(0x11 /*VK_CONTROL*/, 0x56 /*V*/);

    public static bool TryGetCursorPositionPixels(out int x, out int y)
    {
        DesktopHelper.SyncThreadToInputDesktop();
        if (GetCursorPos(out POINT pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = 0;
        y = 0;
        return false;
    }

    public static bool GetCursorPositionNormalized(Rectangle monitorBounds, out float normX, out float normY, out bool inside)
    {
        DesktopHelper.SyncThreadToInputDesktop();
        normX = 0f;
        normY = 0f;
        inside = false;
        if (!GetCursorPos(out POINT pt))
            return false;

        inside = monitorBounds.Contains(pt.X, pt.Y);
        normX = Math.Clamp((pt.X - monitorBounds.X) / (float)Math.Max(1, monitorBounds.Width - 1), 0f, 1f);
        normY = Math.Clamp((pt.Y - monitorBounds.Y) / (float)Math.Max(1, monitorBounds.Height - 1), 0f, 1f);
        return true;
    }

    public static void ReleaseKeys(IEnumerable<ushort> trackedKeys)
    {
        var toRelease = new HashSet<ushort>(trackedKeys)
        {
            0x10, 0xA0, 0xA1, // Shift, LShift, RShift
            0x11, 0xA2, 0xA3, // Ctrl, LCtrl, RCtrl
            0x12, 0xA4, 0xA5, // Alt, LAlt, RAlt
            0x5B, 0x5C        // LWin, RWin
        };

        var inputs = new INPUT[toRelease.Count];
        int i = 0;
        foreach (ushort vk in toRelease)
        {
            uint flags = KEYEVENTF_KEYUP;
            if (vk is 0xA3 or 0xA5 or 0x5B or 0x5C)
                flags |= KEYEVENTF_EXTENDEDKEY;

            inputs[i++] = new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        dwFlags = flags
                    }
                }
            };
        }
        if (inputs.Length > 0)
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendCombo(params ushort[] vks)
    {
        var inputs = new INPUT[vks.Length * 2];
        for (int i = 0; i < vks.Length; i++)
        {
            inputs[i] = new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vks[i] } }
            };
        }
        for (int i = 0; i < vks.Length; i++)
        {
            int idx = vks.Length + i;
            inputs[idx] = new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vks[vks.Length - 1 - i],
                        dwFlags = KEYEVENTF_KEYUP
                    }
                }
            };
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
