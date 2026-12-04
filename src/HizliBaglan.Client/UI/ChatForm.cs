using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace HizliBaglan.Client.UI;

public sealed class ChatForm : Form
{
    private const int ShakeTotalSteps = 18;
    private const int ShakeIntervalMs = 35;

    private static readonly byte[] NudgeWavBuffer = BuildNudgeWav();
    private static readonly GCHandle NudgeWavPin = GCHandle.Alloc(NudgeWavBuffer, GCHandleType.Pinned);

    private readonly RichTextBox _rtbHistory = new();
    private readonly TextBox _txtInput = new();
    private readonly Button _btnSend = new();
    private readonly System.Windows.Forms.Timer _shakeTimer = new() { Interval = ShakeIntervalMs };

    private bool _isShaking;
    private int _shakeStep;
    private Point _shakeOrigin;

    public bool AllowRealClose { get; set; }
    public event Action<string>? MessageSubmitted;

    public ChatForm(string techName)
    {
        string displayTech = string.IsNullOrWhiteSpace(techName) ? "Teknisyen" : techName.Trim();
        Text = $"AtoRemoteSupport — Sohbet ({displayTech})";
        Size = new Size(380, 480);
        MinimumSize = new Size(320, 360);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi();

        _shakeTimer.Tick += OnShakeTick;
    }

    private void BuildUi()
    {
        var bottomPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 76,
            Padding = new Padding(10, 8, 10, 10),
            BackColor = Color.FromArgb(24, 27, 34)
        };

        _btnSend.Text = "Gönder";
        _btnSend.Dock = DockStyle.Right;
        _btnSend.Width = 84;
        _btnSend.FlatStyle = FlatStyle.Flat;
        _btnSend.BackColor = Color.FromArgb(46, 115, 220);
        _btnSend.ForeColor = Color.White;
        _btnSend.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnSend.Cursor = Cursors.Hand;
        _btnSend.FlatAppearance.BorderSize = 0;
        _btnSend.Click += (_, _) => SubmitCurrentInput();

        var spacer = new Panel
        {
            Dock = DockStyle.Right,
            Width = 8,
            BackColor = Color.Transparent
        };

        _txtInput.Dock = DockStyle.Fill;
        _txtInput.Multiline = true;
        _txtInput.AcceptsReturn = true;
        _txtInput.WordWrap = true;
        _txtInput.ScrollBars = ScrollBars.Vertical;
        _txtInput.BackColor = Color.FromArgb(32, 36, 46);
        _txtInput.ForeColor = Color.White;
        _txtInput.BorderStyle = BorderStyle.FixedSingle;
        _txtInput.Font = new Font("Segoe UI", 9.5f);
        _txtInput.KeyDown += OnInputKeyDown;

        bottomPanel.Controls.Add(_txtInput);
        bottomPanel.Controls.Add(spacer);
        bottomPanel.Controls.Add(_btnSend);

        var historyContainer = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 10, 10, 2),
            BackColor = Color.FromArgb(24, 27, 34)
        };

        _rtbHistory.Dock = DockStyle.Fill;
        _rtbHistory.ReadOnly = true;
        _rtbHistory.DetectUrls = true;
        _rtbHistory.WordWrap = true;
        _rtbHistory.ScrollBars = RichTextBoxScrollBars.Vertical;
        _rtbHistory.BorderStyle = BorderStyle.None;
        _rtbHistory.BackColor = Color.FromArgb(32, 36, 46);
        _rtbHistory.ForeColor = Color.FromArgb(235, 240, 248);
        _rtbHistory.Font = new Font("Segoe UI", 9.5f);

        historyContainer.Controls.Add(_rtbHistory);

        Controls.Add(historyContainer);
        Controls.Add(bottomPanel);
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Shift)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
            SubmitCurrentInput();
        }
    }

    private void SubmitCurrentInput()
    {
        string text = _txtInput.Text.Trim();
        if (string.IsNullOrEmpty(text))
            return;

        _txtInput.Clear();
        MessageSubmitted?.Invoke(text);
    }

    public void AppendMessage(string sender, string text, bool isSelf, long? unixMs = null)
    {
        if (IsDisposed) return;

        string timeStr = FormatTimestamp(unixMs);
        string headerName = isSelf
            ? "Siz"
            : (string.IsNullOrWhiteSpace(sender) ? "Teknisyen" : sender);
        Color headerColor = isSelf
            ? Color.FromArgb(115, 225, 155)
            : Color.FromArgb(110, 185, 255);

        _rtbHistory.SelectionStart = _rtbHistory.TextLength;
        _rtbHistory.SelectionLength = 0;

        AppendColored($"[{timeStr}] ", Color.FromArgb(145, 155, 175), FontStyle.Regular);
        AppendColored($"{headerName}: ", headerColor, FontStyle.Bold);
        AppendColored($"{text}\n", Color.FromArgb(235, 240, 248), FontStyle.Regular);

        _rtbHistory.SelectionStart = _rtbHistory.TextLength;
        _rtbHistory.ScrollToCaret();
    }

    public void AppendSystemMessage(string text)
    {
        if (IsDisposed) return;

        string timeStr = FormatTimestamp(null);
        _rtbHistory.SelectionStart = _rtbHistory.TextLength;
        _rtbHistory.SelectionLength = 0;

        AppendColored($"[{timeStr}] {text}\n", Color.FromArgb(255, 190, 90), FontStyle.Italic);

        _rtbHistory.SelectionStart = _rtbHistory.TextLength;
        _rtbHistory.ScrollToCaret();
    }

    public void TriggerNudge(string techName)
    {
        if (IsDisposed) return;

        string displayTech = string.IsNullOrWhiteSpace(techName) ? "Teknisyen" : techName.Trim();

        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;

        Show();
        Activate();
        TopMost = true;
        TopMost = false;

        FlashTaskbarWindow();
        AppendSystemMessage($"⚡ {displayTech} sizi titretti!");
        PlayNudgeSound();
        StartShake();
    }

    private void StartShake()
    {
        if (!_isShaking)
        {
            _shakeOrigin = Location;
            _isShaking = true;
        }
        _shakeStep = 0;
        _shakeTimer.Start();
    }

    private void OnShakeTick(object? sender, EventArgs e)
    {
        _shakeStep++;
        if (_shakeStep >= ShakeTotalSteps)
        {
            _shakeTimer.Stop();
            _isShaking = false;
            Location = _shakeOrigin;
            return;
        }

        int dx = (_shakeStep % 2 == 0 ? 12 : -12);
        int dy = ((_shakeStep / 2) % 2 == 0 ? 10 : -10);
        Location = new Point(_shakeOrigin.X + dx, _shakeOrigin.Y + dy);
    }

    private void AppendColored(string text, Color color, FontStyle style)
    {
        _rtbHistory.SelectionStart = _rtbHistory.TextLength;
        _rtbHistory.SelectionLength = 0;
        _rtbHistory.SelectionColor = color;
        using var font = new Font(_rtbHistory.Font, style);
        _rtbHistory.SelectionFont = font;
        _rtbHistory.AppendText(text);
    }

    private static string FormatTimestamp(long? unixMs)
    {
        DateTime localTime = unixMs.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(unixMs.Value).ToLocalTime().DateTime
            : DateTime.Now;
        return localTime.ToString("HH:mm");
    }

    private void FlashTaskbarWindow()
    {
        try
        {
            if (!IsHandleCreated) return;
            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = Handle,
                dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
                uCount = 4,
                dwTimeout = 0
            };
            FlashWindowEx(ref info);
        }
        catch { }
    }

    private static void PlayNudgeSound()
    {
        try
        {
            PlaySound(NudgeWavPin.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch { }
    }

    private static byte[] BuildNudgeWav()
    {
        const int sampleRate = 22050;
        const int durationMs = 450;
        int sampleCount = (sampleRate * durationMs) / 1000;
        int dataBytes = sampleCount * 2;
        byte[] wav = new byte[44 + dataBytes];

        using var ms = new MemoryStream(wav);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / sampleRate;
            double norm = (double)i / sampleCount;
            double env = norm < 0.08 ? norm / 0.08 : (1.0 - norm);
            double trill = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 24.0 * t);
            double tone1 = Math.Sin(2.0 * Math.PI * 440.0 * t);
            double tone2 = Math.Sin(2.0 * Math.PI * 620.0 * t);
            double sampleVal = (0.55 * tone1 + 0.45 * tone2) * env * trill;
            short pcm = (short)Math.Clamp(sampleVal * 18000.0, short.MinValue, short.MaxValue);
            bw.Write(pcm);
        }

        return wav;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowRealClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _shakeTimer.Stop();
        if (_isShaking)
        {
            _isShaking = false;
            Location = _shakeOrigin;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _shakeTimer.Stop();
            _shakeTimer.Tick -= OnShakeTick;
            _shakeTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private const uint FLASHW_ALL = 0x00000003;
    private const uint FLASHW_TIMERNOFG = 0x0000000C;
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);
}
