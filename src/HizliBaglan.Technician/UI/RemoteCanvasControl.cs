using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Video;

namespace HizliBaglan.Technician.UI;

public sealed class RemoteCanvasControl : Control
{
    private Bitmap? _surface;
    private readonly object _surfaceLock = new();
    private bool _fitToScreen = true;
    private float _remoteCursorX;
    private float _remoteCursorY;
    private bool _remoteCursorVisible;
    private bool _remoteCursorByCustomer;
    private Point _localMouseClientPt = new(-1000, -1000);
    private DateTime _lastRemoteCursorDrawUtc = DateTime.MinValue;

    public bool FitToScreen
    {
        get => _fitToScreen;
        set
        {
            _fitToScreen = value;
            UpdateScrollSize();
            Invalidate();
        }
    }

    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }

    public event Action<ushort, ushort, bool, bool>? RawKeyEvent;

    public RemoteCanvasControl()
    {
        SetStyle(
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.Opaque |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Black;
        TabStop = true;
    }

    public void ApplyVideoFrame(VideoFrameData frame)
    {
        lock (_surfaceLock)
        {
            if (_surface is null || _surface.Width != frame.Width || _surface.Height != frame.Height)
            {
                _surface?.Dispose();
                _surface = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
                FrameWidth = frame.Width;
                FrameHeight = frame.Height;
                BeginInvoke(UpdateScrollSize);
            }

            foreach (var t in frame.Tiles)
            {
                int x = Math.Clamp((int)t.X, 0, frame.Width - 1);
                int y = Math.Clamp((int)t.Y, 0, frame.Height - 1);
                int w = Math.Min((int)t.W, frame.Width - x);
                int h = Math.Min((int)t.H, frame.Height - y);
                if (w <= 0 || h <= 0) continue;

                var rect = new Rectangle(x, y, w, h);
                switch (t.Encoding)
                {
                    case TileEncoding.Solid when t.Data.Length >= 4:
                    {
                        uint bgra = BinaryPrimitives.ReadUInt32LittleEndian(t.Data);
                        var bd = _surface.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            unsafe
                            {
                                byte* pBase = (byte*)bd.Scan0;
                                for (int row = 0; row < h; row++)
                                {
                                    uint* pRow = (uint*)(pBase + row * bd.Stride);
                                    new Span<uint>(pRow, w).Fill(bgra);
                                }
                            }
                        }
                        finally { _surface.UnlockBits(bd); }
                        break;
                    }
                    case TileEncoding.DeflateBgr24:
                    {
                        var bd = _surface.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            unsafe
                            {
                                var span = new Span<byte>((void*)bd.Scan0, bd.Stride * h);
                                TileDiffer.DecompressDeflateBgr24ToBgra32(t.Data, span, bd.Stride, w, h);
                            }
                        }
                        finally { _surface.UnlockBits(bd); }
                        break;
                    }
                    case TileEncoding.Jpeg:
                    {
                        using var ms = new MemoryStream(t.Data, writable: false);
                        using var tileBmp = new Bitmap(ms);
                        using var g = Graphics.FromImage(_surface);
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImageUnscaled(tileBmp, x, y);
                        break;
                    }
                }
            }
        }

        Invalidate();
    }

    public void SetLocalMousePoint(Point pt) => _localMouseClientPt = pt;

    public void UpdateRemoteCursor(float normX, float normY, bool visible, bool byCustomer)
    {
        _remoteCursorX = normX;
        _remoteCursorY = normY;
        _remoteCursorVisible = visible;
        _remoteCursorByCustomer = byCustomer;
        if ((DateTime.UtcNow - _lastRemoteCursorDrawUtc).TotalMilliseconds >= 16)
        {
            _lastRemoteCursorDrawUtc = DateTime.UtcNow;
            Invalidate();
        }
    }

    public bool TryMapPointToNormalized(Point clientPt, out float normX, out float normY)
    {
        normX = 0;
        normY = 0;
        if (FrameWidth <= 0 || FrameHeight <= 0) return false;

        Rectangle dst = GetDrawRect();
        if (dst.Width <= 0 || dst.Height <= 0) return false;

        float nx = (clientPt.X - dst.X) / (float)dst.Width;
        float ny = (clientPt.Y - dst.Y) / (float)dst.Height;
        normX = Math.Clamp(nx, 0f, 1f);
        normY = Math.Clamp(ny, 0f, 1f);
        return true;
    }

    private Rectangle GetDrawRect()
    {
        if (FrameWidth <= 0 || FrameHeight <= 0) return ClientRectangle;
        if (!_fitToScreen)
        {
            int x = Math.Max(0, (ClientSize.Width - FrameWidth) / 2);
            int y = Math.Max(0, (ClientSize.Height - FrameHeight) / 2);
            return new Rectangle(x, y, FrameWidth, FrameHeight);
        }

        float scale = Math.Min(ClientSize.Width / (float)FrameWidth, ClientSize.Height / (float)FrameHeight);
        int dw = Math.Max(1, (int)Math.Round(FrameWidth * scale));
        int dh = Math.Max(1, (int)Math.Round(FrameHeight * scale));
        int dx = (ClientSize.Width - dw) / 2;
        int dy = (ClientSize.Height - dh) / 2;
        return new Rectangle(dx, dy, dw, dh);
    }

    private void UpdateScrollSize()
    {
        // Hook for future 1:1 scrollable container if placed inside a Panel
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(15, 17, 22));
        lock (_surfaceLock)
        {
            if (_surface is null)
            {
                using var br = new SolidBrush(Color.FromArgb(160, 170, 185));
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                e.Graphics.DrawString("Görüntü bekleniyor...", Font, br, ClientRectangle, sf);
                return;
            }

            Rectangle dst = GetDrawRect();
            e.Graphics.InterpolationMode = _fitToScreen ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_surface, dst);

            if (_remoteCursorVisible && dst.Width > 0 && dst.Height > 0)
            {
                float cx = dst.X + _remoteCursorX * dst.Width;
                float cy = dst.Y + _remoteCursorY * dst.Height;
                float distSq = (cx - _localMouseClientPt.X) * (cx - _localMouseClientPt.X) +
                               (cy - _localMouseClientPt.Y) * (cy - _localMouseClientPt.Y);

                // Draw distinct orange remote pointer when customer moves it or when separated from local pointer
                if (_remoteCursorByCustomer || distSq > 24f * 24f)
                {
                    DrawRemotePointer(e.Graphics, cx, cy, _remoteCursorByCustomer);
                }
            }
        }
    }

    private void DrawRemotePointer(Graphics g, float x, float y, bool showBadge)
    {
        var oldSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        PointF[] arrow =
        [
            new(x, y),
            new(x, y + 18f),
            new(x + 4.8f, y + 13.8f),
            new(x + 8.5f, y + 21f),
            new(x + 11.2f, y + 19.6f),
            new(x + 7.6f, y + 12.6f),
            new(x + 13.4f, y + 12.4f)
        ];

        using var fill = new SolidBrush(Color.FromArgb(255, 122, 26));
        using var outline = new Pen(Color.FromArgb(20, 22, 28), 1.8f);
        g.FillPolygon(fill, arrow);
        g.DrawPolygon(outline, arrow);

        if (showBadge)
        {
            using var badgeFont = new Font("Segoe UI", 7.5f, FontStyle.Bold);
            using var badgeBg = new SolidBrush(Color.FromArgb(220, 255, 110, 20));
            using var badgeFg = new SolidBrush(Color.White);
            var rect = new RectangleF(x + 14f, y + 14f, 52f, 16f);
            g.FillRectangle(badgeBg, rect);
            g.DrawString("Müşteri", badgeFont, badgeFg, rect.X + 4f, rect.Y + 1.5f);
        }

        g.SmoothingMode = oldSmooth;
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void WndProc(ref Message m)
    {
        const int WM_KEYDOWN = 0x0100;
        const int WM_KEYUP = 0x0101;
        const int WM_SYSKEYDOWN = 0x0104;
        const int WM_SYSKEYUP = 0x0105;

        if (m.Msg is WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP)
        {
            ushort vk = (ushort)((long)m.WParam & 0xFFFF);
            long lp = (long)m.LParam;
            ushort scan = (ushort)((lp >> 16) & 0xFF);
            bool ext = (lp & (1L << 24)) != 0;
            bool isUp = m.Msg is WM_KEYUP or WM_SYSKEYUP;
            RawKeyEvent?.Invoke(vk, scan, isUp, ext);
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_surfaceLock)
            {
                _surface?.Dispose();
                _surface = null;
            }
        }
        base.Dispose(disposing);
    }
}
