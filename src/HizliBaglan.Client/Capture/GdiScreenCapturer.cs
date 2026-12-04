using System.Drawing;
using System.Runtime.InteropServices;
using HizliBaglan.Client.SystemIntegration;
using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Client.Capture;

public sealed class GdiScreenCapturer : IScreenCapturer
{
    private IntPtr _hdcScreen;
    private IntPtr _hdcMem;
    private IntPtr _hBitmap;
    private IntPtr _hOldBitmap;
    private IntPtr _dibBits;
    private int _allocWidth;
    private int _allocHeight;

    public string EngineName => "GDI-DIB";

    public int MonitorCount => Screen.AllScreens.Length;

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var screens = Screen.AllScreens;
        var list = new List<MonitorInfo>(screens.Length);
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            list.Add(new MonitorInfo(i, $"Ekran {i + 1} ({s.Bounds.Width}x{s.Bounds.Height})", s.Bounds.Width, s.Bounds.Height, s.Primary));
        }
        return list;
    }

    public Rectangle GetMonitorBounds(int monitorIndex)
    {
        var screens = Screen.AllScreens;
        if (screens.Length == 0) return new Rectangle(0, 0, 1920, 1080);
        int idx = Math.Clamp(monitorIndex, 0, screens.Length - 1);
        return screens[idx].Bounds;
    }

    public CaptureResult Capture(int monitorIndex, ref byte[] bgraBuffer, int timeoutMs)
    {
        if (DesktopHelper.SyncThreadToInputDesktop())
            ReleaseGdiResources();

        Rectangle bounds = GetMonitorBounds(monitorIndex);
        int w = bounds.Width;
        int h = bounds.Height;
        if (w <= 0 || h <= 0) return new CaptureResult(false, false, 0, 0, 0);

        EnsureSurface(w, h);
        int stride = w * 4;
        int needed = stride * h;
        if (bgraBuffer.Length < needed)
            bgraBuffer = new byte[needed];

        if (!BitBlt(_hdcMem, 0, 0, w, h, _hdcScreen, bounds.X, bounds.Y, SRCCOPY | CAPTUREBLT))
        {
            return new CaptureResult(false, false, w, h, stride);
        }

        Marshal.Copy(_dibBits, bgraBuffer, 0, needed);
        return new CaptureResult(true, false, w, h, stride);
    }

    internal static void DrawHardwareCursor(IntPtr hdc, Rectangle monitorBounds)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(out ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return;

        if (!monitorBounds.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y))
            return;

        int x = ci.ptScreenPos.X - monitorBounds.X;
        int y = ci.ptScreenPos.Y - monitorBounds.Y;
        if (GetIconInfo(ci.hCursor, out ICONINFO ii))
        {
            x -= ii.xHotspot;
            y -= ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }

        DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
    }

    private void EnsureSurface(int w, int h)
    {
        if (_hdcMem != IntPtr.Zero && _allocWidth == w && _allocHeight == h)
            return;

        ReleaseGdiResources();
        _hdcScreen = GetDC(IntPtr.Zero);
        _hdcMem = CreateCompatibleDC(_hdcScreen);

        var bmi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // Top-down DIB matching DXGI BGRA layout
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB
        };

        _hBitmap = CreateDIBSection(_hdcMem, ref bmi, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
        _hOldBitmap = SelectObject(_hdcMem, _hBitmap);
        _allocWidth = w;
        _allocHeight = h;
    }

    private void ReleaseGdiResources()
    {
        if (_hdcMem != IntPtr.Zero && _hOldBitmap != IntPtr.Zero)
            SelectObject(_hdcMem, _hOldBitmap);
        if (_hBitmap != IntPtr.Zero) DeleteObject(_hBitmap);
        if (_hdcMem != IntPtr.Zero) DeleteDC(_hdcMem);
        if (_hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _hdcScreen);

        _hOldBitmap = IntPtr.Zero;
        _hBitmap = IntPtr.Zero;
        _hdcMem = IntPtr.Zero;
        _hdcScreen = IntPtr.Zero;
        _dibBits = IntPtr.Zero;
        _allocWidth = 0;
        _allocHeight = 0;
    }

    public void Dispose() => ReleaseGdiResources();

    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
    private const int BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int CURSOR_SHOWING = 0x00000001;
    private const uint DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
        public uint bmiColors;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, int rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(out CURSORINFO pci);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
}
