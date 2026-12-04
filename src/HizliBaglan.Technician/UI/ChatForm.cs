using System.Drawing;
using HizliBaglan.Core.Security;

namespace HizliBaglan.Technician.UI;

public sealed class ChatForm : Form
{
    private readonly RichTextBox _rtbMessages = new();
    private readonly TextBox _txtInput = new();
    private readonly Button _btnSend = new();
    private readonly Button _btnNudge = new();

    private Font _normalFont = null!;
    private Font _boldFont = null!;
    private Font _italicFont = null!;
    private Font _timeFont = null!;

    public bool AllowRealClose { get; set; }

    public event Action<string>? MessageSubmitted;
    public event Action? NudgeRequested;

    public ChatForm(string hostMachineName, string deviceId)
    {
        Text = $"Sohbet — {hostMachineName} ({AuthCrypto.FormatDeviceId(deviceId)})";
        Size = new Size(380, 480);
        MinimumSize = new Size(320, 360);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        _normalFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        _boldFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _italicFont = new Font("Segoe UI", 9f, FontStyle.Italic);
        _timeFont = new Font("Segoe UI", 8f, FontStyle.Regular);

        BuildUi();
    }

    private void BuildUi()
    {
        var inputBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 76,
            BackColor = Color.FromArgb(24, 27, 34),
            Padding = new Padding(10, 8, 10, 10)
        };

        var btnPanel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 148,
            Padding = new Padding(8, 0, 0, 0)
        };

        _btnNudge.Text = "⚡ Titret";
        _btnNudge.Dock = DockStyle.Left;
        _btnNudge.Width = 68;
        StyleActionButton(_btnNudge, Color.FromArgb(145, 75, 195));
        _btnNudge.Click += (_, _) => NudgeRequested?.Invoke();

        _btnSend.Text = "Gönder";
        _btnSend.Dock = DockStyle.Right;
        _btnSend.Width = 68;
        StyleActionButton(_btnSend, Color.FromArgb(46, 115, 220));
        _btnSend.Click += (_, _) => SubmitCurrentInput();

        btnPanel.Controls.Add(_btnNudge);
        btnPanel.Controls.Add(_btnSend);
        inputBar.Controls.Add(btnPanel);

        var txtContainer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(32, 36, 46),
            Padding = new Padding(6, 5, 6, 5)
        };

        _txtInput.Dock = DockStyle.Fill;
        _txtInput.Multiline = true;
        _txtInput.AcceptsReturn = true;
        _txtInput.ScrollBars = ScrollBars.Vertical;
        _txtInput.BorderStyle = BorderStyle.None;
        _txtInput.BackColor = Color.FromArgb(32, 36, 46);
        _txtInput.ForeColor = Color.White;
        _txtInput.Font = _normalFont;
        _txtInput.PlaceholderText = "Mesaj yazın... (Enter: gönder, Shift+Enter: satır)";
        _txtInput.KeyDown += TxtInput_KeyDown;
        txtContainer.Controls.Add(_txtInput);
        inputBar.Controls.Add(txtContainer);

        var logContainer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(24, 27, 34),
            Padding = new Padding(10, 10, 10, 0)
        };

        _rtbMessages.Dock = DockStyle.Fill;
        _rtbMessages.ReadOnly = true;
        _rtbMessages.BackColor = Color.FromArgb(32, 36, 46);
        _rtbMessages.ForeColor = Color.FromArgb(235, 240, 248);
        _rtbMessages.BorderStyle = BorderStyle.None;
        _rtbMessages.ScrollBars = RichTextBoxScrollBars.Vertical;
        _rtbMessages.WordWrap = true;
        _rtbMessages.DetectUrls = true;
        _rtbMessages.TabStop = false;
        logContainer.Controls.Add(_rtbMessages);

        Controls.Add(inputBar);
        Controls.Add(logContainer);
        logContainer.BringToFront();

        Shown += (_, _) => _txtInput.Focus();
    }

    private void TxtInput_KeyDown(object? sender, KeyEventArgs e)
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
        _txtInput.Focus();
        MessageSubmitted?.Invoke(text);
    }

    public void AppendMessage(string sender, string text, bool isSelf, long? unixMs = null)
    {
        if (IsDisposed) return;
        string trimmed = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return;

        DateTime localTime = unixMs.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(unixMs.Value).LocalDateTime
            : DateTime.Now;

        string headerName = isSelf
            ? "Siz"
            : string.IsNullOrWhiteSpace(sender) ? "Müşteri" : $"Müşteri ({sender.Trim()})";
        Color headerColor = isSelf
            ? Color.FromArgb(115, 225, 155)
            : Color.FromArgb(110, 185, 255);

        AppendFormattedLine(
            $"[{localTime:HH:mm}] ",
            $"{headerName}: ",
            headerColor,
            trimmed,
            Color.FromArgb(235, 240, 248),
            _normalFont);
    }

    public void AppendSystemMessage(string text)
    {
        if (IsDisposed) return;
        string trimmed = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return;

        AppendFormattedLine(
            $"[{DateTime.Now:HH:mm}] ",
            string.Empty,
            Color.FromArgb(255, 190, 90),
            trimmed,
            Color.FromArgb(255, 190, 90),
            _italicFont);
    }

    public void SetNudgeCooldownRemaining(int seconds)
    {
        if (IsDisposed) return;
        if (seconds > 0)
        {
            _btnNudge.Enabled = false;
            _btnNudge.Text = $"{seconds}s";
            _btnNudge.BackColor = Color.FromArgb(85, 65, 110);
        }
        else
        {
            _btnNudge.Enabled = true;
            _btnNudge.Text = "⚡ Titret";
            _btnNudge.BackColor = Color.FromArgb(145, 75, 195);
        }
    }

    private void AppendFormattedLine(
        string timePrefix,
        string header,
        Color headerColor,
        string body,
        Color bodyColor,
        Font bodyFont)
    {
        if (_rtbMessages.TextLength > 0)
            _rtbMessages.AppendText(Environment.NewLine);

        _rtbMessages.SelectionStart = _rtbMessages.TextLength;
        _rtbMessages.SelectionLength = 0;
        _rtbMessages.SelectionFont = _timeFont;
        _rtbMessages.SelectionColor = Color.FromArgb(135, 145, 165);
        _rtbMessages.AppendText(timePrefix);

        if (!string.IsNullOrEmpty(header))
        {
            _rtbMessages.SelectionStart = _rtbMessages.TextLength;
            _rtbMessages.SelectionLength = 0;
            _rtbMessages.SelectionFont = _boldFont;
            _rtbMessages.SelectionColor = headerColor;
            _rtbMessages.AppendText(header);
        }

        _rtbMessages.SelectionStart = _rtbMessages.TextLength;
        _rtbMessages.SelectionLength = 0;
        _rtbMessages.SelectionFont = bodyFont;
        _rtbMessages.SelectionColor = bodyColor;
        _rtbMessages.AppendText(body);

        _rtbMessages.SelectionStart = _rtbMessages.TextLength;
        _rtbMessages.ScrollToCaret();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowRealClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _normalFont.Dispose();
            _boldFont.Dispose();
            _italicFont.Dispose();
            _timeFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private static void StyleActionButton(Button btn, Color back)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = back;
        btn.ForeColor = Color.White;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderSize = 0;
    }
}
