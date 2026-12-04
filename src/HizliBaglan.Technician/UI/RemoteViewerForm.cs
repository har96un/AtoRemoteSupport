using System.Collections.Specialized;
using System.Drawing;
using System.Runtime.InteropServices;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Technician.Services;

namespace HizliBaglan.Technician.UI;

public sealed class RemoteViewerForm : Form
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const long AutoDownloadMaxBytes = 50L * 1024 * 1024;

    private readonly RemoteSession _session;
    private readonly RemoteCanvasControl _canvas = new();
    private readonly ComboBox _cmbMonitor = new();
    private readonly ComboBox _cmbQuality = new();
    private readonly Button _btnScale = new();
    private readonly Button _btnViewOnly = new();
    private readonly Button _btnChat = new();
    private readonly Button _btnNudge = new();
    private readonly Label _lblStats = new();
    private readonly Panel _pnlPromptBanner = new();
    private readonly Label _lblPromptText = new();
    private readonly Button _btnPromptDownload = new();
    private readonly Panel _pnlTransferBar = new();
    private readonly ProgressBar _transferProgress = new();
    private readonly Label _lblTransferText = new();
    private readonly Button _btnCancelTransfer = new();
    private readonly System.Windows.Forms.Timer _statsTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _nudgeCooldownTimer = new() { Interval = 1000 };
    private readonly HashSet<ushort> _pressedKeys = [];
    private readonly KeyUpMessageFilter _keyUpFilter;

    private ChatForm? _chatForm;
    private FileManagerForm? _fileManagerForm;
    private int _unreadChatCount;
    private int _nudgeCooldownRemaining;
    private bool _viewOnlyMode;
    private bool _adjustingToolbarHeight;
    private Point _lastSentMouseClientPt = new(-1, -1);
    private uint _pendingPromptBatchId;
    private uint _activeTransferBatchId;
    private long _pendingPromptTotalBytes;
    private bool _clipboardFromRemote;
    private DateTime _suppressClipUntilUtc = DateTime.MinValue;
    private string _lastLocalText = string.Empty;
    private bool _isFullscreen;
    private FormWindowState _prevWindowState;
    private FormBorderStyle _prevBorderStyle;
    private int _framesThisSecond;
    private long _lastBytesReceived;
    private DateTime _lastMouseMoveUtc = DateTime.MinValue;
    private bool _closingBySessionEnd;

    public RemoteViewerForm(RemoteSession session)
    {
        _session = session;
        _keyUpFilter = new KeyUpMessageFilter(this);
        Text = $"AtoRemoteSupport — {session.HostMachineName} ({AuthCrypto.FormatDeviceId(session.DeviceId)})";
        Size = new Size(1360, 780);
        MinimumSize = new Size(1080, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 21, 27);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9f);
        AllowDrop = true;
        KeyPreview = true;

        BuildUi();
        HookSessionEvents();

        Application.AddMessageFilter(_keyUpFilter);
        HandleCreated += (_, _) => AddClipboardFormatListener(Handle);
        HandleDestroyed += (_, _) => RemoveClipboardFormatListener(Handle);
        Deactivate += (_, _) =>
        {
            _lastSentMouseClientPt = new Point(-1, -1);
            ReleaseAllRemoteKeys();
        };
        _canvas.LostFocus += (_, _) => ReleaseAllRemoteKeys();
        _canvas.MouseLeave += (_, _) => _lastSentMouseClientPt = new Point(-1, -1);
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();
        _nudgeCooldownTimer.Tick += (_, _) => OnNudgeCooldownTick();
    }

    private void BuildUi()
    {
        var toolbar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = Color.FromArgb(30, 35, 44),
            Padding = new Padding(8, 6, 8, 6)
        };

        var rightPanel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 290,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        var btnClose = new Button
        {
            Text = "Bağlantıyı Kes",
            Size = new Size(108, 28),
            Location = new Point(182, 1),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        StyleToolbarBtn(btnClose, Color.FromArgb(180, 45, 55));
        btnClose.Click += (_, _) => Close();
        rightPanel.Controls.Add(btnClose);

        _lblStats.Location = new Point(0, 1);
        _lblStats.Size = new Size(176, 28);
        _lblStats.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _lblStats.TextAlign = ContentAlignment.MiddleRight;
        _lblStats.ForeColor = Color.FromArgb(165, 215, 255);
        _lblStats.Text = "0 FPS | 0 KB/s";
        rightPanel.Controls.Add(_lblStats);

        toolbar.Controls.Add(rightPanel);

        var flowLeft = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            AutoScroll = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        void AdjustToolbarHeight()
        {
            if (_adjustingToolbarHeight || IsDisposed)
                return;

            int maxBottom = 0;
            foreach (Control c in flowLeft.Controls)
            {
                int b = c.Bottom + c.Margin.Bottom;
                if (b > maxBottom)
                    maxBottom = b;
            }

            int targetHeight = Math.Max(42, maxBottom + toolbar.Padding.Vertical);
            if (toolbar.Height != targetHeight)
            {
                _adjustingToolbarHeight = true;
                try { toolbar.Height = targetHeight; }
                finally { _adjustingToolbarHeight = false; }
            }
        }

        flowLeft.Layout += (_, _) => AdjustToolbarHeight();
        toolbar.SizeChanged += (_, _) => AdjustToolbarHeight();
        Shown += (_, _) => AdjustToolbarHeight();

        _cmbMonitor.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMonitor.BackColor = Color.FromArgb(44, 50, 62);
        _cmbMonitor.ForeColor = Color.White;
        _cmbMonitor.Width = 118;
        _cmbMonitor.Margin = new Padding(0, 2, 4, 2);
        foreach (var m in _session.Monitors) _cmbMonitor.Items.Add(m.Name);
        if (_cmbMonitor.Items.Count == 0) _cmbMonitor.Items.Add("Ana Ekran");
        _cmbMonitor.SelectedIndex = 0;
        _cmbMonitor.SelectedIndexChanged += (_, _) => SendVideoSettings();
        flowLeft.Controls.Add(_cmbMonitor);

        _cmbQuality.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbQuality.BackColor = Color.FromArgb(44, 50, 62);
        _cmbQuality.ForeColor = Color.White;
        _cmbQuality.Width = 102;
        _cmbQuality.Margin = new Padding(0, 2, 4, 2);
        _cmbQuality.Items.AddRange(["Dengeli", "Yüksek Netlik", "Düşük Veri"]);
        _cmbQuality.SelectedIndex = 0;
        _cmbQuality.SelectedIndexChanged += (_, _) => SendVideoSettings();
        flowLeft.Controls.Add(_cmbQuality);

        _btnScale.Text = "Sığdır";
        _btnScale.Size = new Size(52, 28);
        _btnScale.Margin = new Padding(0, 1, 4, 2);
        StyleToolbarBtn(_btnScale, Color.FromArgb(52, 62, 80));
        _btnScale.Click += (_, _) =>
        {
            _canvas.FitToScreen = !_canvas.FitToScreen;
            _btnScale.Text = _canvas.FitToScreen ? "Sığdır" : "1:1";
        };
        flowLeft.Controls.Add(_btnScale);

        var btnAltTab = MakeToolBtn("Alt+Tab", 58, () =>
        {
            if (_viewOnlyMode) return;
            _session.SendSpecialAction(SpecialActionKind.AltTab);
        });
        flowLeft.Controls.Add(btnAltTab);

        var btnTaskMgr = MakeToolBtn("Görev Yön.", 76, () =>
        {
            if (_viewOnlyMode) return;
            _session.SendSpecialAction(SpecialActionKind.TaskManager);
        });
        flowLeft.Controls.Add(btnTaskMgr);

        var btnFiles = MakeToolBtn("Dosya Yöneticisi", 106, OpenOrFocusFileManager, Color.FromArgb(46, 115, 220));
        flowLeft.Controls.Add(btnFiles);

        var btnRefresh = MakeToolBtn("Yenile", 52, () => _session.SendSpecialAction(SpecialActionKind.RefreshKeyFrame));
        flowLeft.Controls.Add(btnRefresh);

        var btnFullscreen = MakeToolBtn("Tam Ekran", 72, ToggleFullscreen);
        flowLeft.Controls.Add(btnFullscreen);

        var btnResetKeys = MakeToolBtn("Klavye Sıfırla", 86, ReleaseAllRemoteKeys);
        flowLeft.Controls.Add(btnResetKeys);

        _btnViewOnly.Text = "Sadece İzle";
        _btnViewOnly.Size = new Size(112, 28);
        _btnViewOnly.Margin = new Padding(0, 1, 4, 2);
        StyleToolbarBtn(_btnViewOnly, Color.FromArgb(52, 62, 80));
        _btnViewOnly.Click += (_, _) => ToggleViewOnlyMode();
        flowLeft.Controls.Add(_btnViewOnly);

        _btnChat.Text = "Sohbet";
        _btnChat.Size = new Size(80, 28);
        _btnChat.Margin = new Padding(0, 1, 4, 2);
        StyleToolbarBtn(_btnChat, Color.FromArgb(52, 62, 80));
        _btnChat.Click += (_, _) => OpenOrFocusChat();
        flowLeft.Controls.Add(_btnChat);

        _btnNudge.Text = "⚡ Titret";
        _btnNudge.Size = new Size(72, 28);
        _btnNudge.Margin = new Padding(0, 1, 0, 2);
        StyleToolbarBtn(_btnNudge, Color.FromArgb(145, 75, 195));
        _btnNudge.Click += (_, _) => SendNudgeWithCooldown();
        flowLeft.Controls.Add(_btnNudge);

        toolbar.Controls.Add(flowLeft);
        flowLeft.BringToFront();

        Controls.Add(toolbar);

        // Prompt banner for >50MB remote clipboard files
        _pnlPromptBanner.Dock = DockStyle.Top;
        _pnlPromptBanner.Height = 36;
        _pnlPromptBanner.BackColor = Color.FromArgb(40, 85, 145);
        _pnlPromptBanner.Visible = false;
        _pnlPromptBanner.Padding = new Padding(10, 4, 10, 4);

        _btnPromptDownload.Text = "Panoya İndir";
        _btnPromptDownload.Dock = DockStyle.Right;
        _btnPromptDownload.Width = 110;
        StyleToolbarBtn(_btnPromptDownload, Color.FromArgb(30, 145, 90));
        _btnPromptDownload.Click += (_, _) =>
        {
            _pnlPromptBanner.Visible = false;
            _session.RequestClipboardFiles(_pendingPromptBatchId, _pendingPromptTotalBytes);
        };
        _pnlPromptBanner.Controls.Add(_btnPromptDownload);

        _lblPromptText.Dock = DockStyle.Fill;
        _lblPromptText.TextAlign = ContentAlignment.MiddleLeft;
        _pnlPromptBanner.Controls.Add(_lblPromptText);
        Controls.Add(_pnlPromptBanner);

        // Bottom transfer bar
        _pnlTransferBar.Dock = DockStyle.Bottom;
        _pnlTransferBar.Height = 32;
        _pnlTransferBar.BackColor = Color.FromArgb(30, 35, 44);
        _pnlTransferBar.Visible = false;
        _pnlTransferBar.Padding = new Padding(10, 3, 10, 3);

        var transferLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        transferLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        transferLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        transferLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        transferLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblTransferText.Dock = DockStyle.Fill;
        _lblTransferText.TextAlign = ContentAlignment.MiddleLeft;
        _lblTransferText.AutoEllipsis = true;
        transferLayout.Controls.Add(_lblTransferText, 0, 0);

        _transferProgress.Dock = DockStyle.Fill;
        _transferProgress.Margin = new Padding(6, 3, 6, 3);
        transferLayout.Controls.Add(_transferProgress, 1, 0);

        _btnCancelTransfer.Text = "İptal";
        _btnCancelTransfer.Size = new Size(64, 24);
        _btnCancelTransfer.Margin = new Padding(2, 1, 0, 1);
        StyleToolbarBtn(_btnCancelTransfer, Color.FromArgb(180, 45, 55));
        _btnCancelTransfer.Click += (_, _) =>
        {
            if (_activeTransferBatchId != 0)
                _session.CancelTransfers(_activeTransferBatchId);
        };
        transferLayout.Controls.Add(_btnCancelTransfer, 2, 0);

        _pnlTransferBar.Controls.Add(transferLayout);
        Controls.Add(_pnlTransferBar);

        // Canvas
        _canvas.Dock = DockStyle.Fill;
        _canvas.AllowDrop = true;
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.MouseDown += Canvas_MouseDown;
        _canvas.MouseUp += Canvas_MouseUp;
        _canvas.MouseWheel += Canvas_MouseWheel;
        _canvas.DragEnter += Canvas_DragEnter;
        _canvas.DragDrop += Canvas_DragDrop;
        _canvas.RawKeyEvent += (vk, scan, isUp, ext) =>
        {
            if (_viewOnlyMode) return;
            if (isUp)
            {
                _pressedKeys.Remove(vk);
                _session.SendKey(vk, scan, true, ext);
            }
        };
        Controls.Add(_canvas);
        _canvas.BringToFront();
    }

    private void HookSessionEvents()
    {
        _session.FrameReceived += frame =>
        {
            if (IsDisposed) return;
            _canvas.ApplyVideoFrame(frame);
            _session.SendFrameAck(frame.FrameId);
            Interlocked.Increment(ref _framesThisSecond);
        };

        _session.CursorPositionReceived += (nx, ny, vis, byCustomer) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() => _canvas.UpdateRemoteCursor(nx, ny, vis, byCustomer));
        };

        _session.ClipboardTextReceived += text =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                _suppressClipUntilUtc = DateTime.UtcNow.AddMilliseconds(500);
                _lastLocalText = text;
                _clipboardFromRemote = true;
                RetryClipboard(() => System.Windows.Forms.Clipboard.SetText(text));
            });
        };

        _session.ClipboardFilesAnnounced += (batchId, totalBytes, files) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (totalBytes <= AutoDownloadMaxBytes)
                {
                    _session.RequestClipboardFiles(batchId, totalBytes);
                }
                else
                {
                    _pendingPromptBatchId = batchId;
                    _pendingPromptTotalBytes = totalBytes;
                    _lblPromptText.Text = $"Uzak panoda {files.Count} dosya ({totalBytes / (1024.0 * 1024):F1} MB) kopyalandı.";
                    _pnlPromptBanner.Visible = true;
                }
            });
        };

        _session.ClipboardFilesDownloaded += (batchId, localPaths) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                _suppressClipUntilUtc = DateTime.UtcNow.AddMilliseconds(800);
                _clipboardFromRemote = true;
                var col = new StringCollection();
                col.AddRange(localPaths);
                RetryClipboard(() => System.Windows.Forms.Clipboard.SetFileDropList(col));
                if (_activeTransferBatchId == batchId)
                    _activeTransferBatchId = 0;
                _pnlTransferBar.Visible = false;
            });
        };

        _session.TransferProgress += (batchId, done, total, name) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                _activeTransferBatchId = batchId;
                int pct = total > 0 ? (int)Math.Clamp((done * 100) / total, 0, 100) : 100;
                _pnlTransferBar.Visible = pct < 100;
                _transferProgress.Value = pct;
                double speed = _session.GetBatchSpeedBytesPerSec(batchId);
                _lblTransferText.Text = $"Dosya aktarımı ({pct}% | {TransferPathHelper.FormatTransferSpeed(speed)}): {name}";
            });
        };

        _session.TransferBatchCompleted += (batchId, _, _) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (_activeTransferBatchId == batchId || _activeTransferBatchId == 0)
                {
                    _activeTransferBatchId = 0;
                    _pnlTransferBar.Visible = false;
                }
            });
        };

        _session.ChatMessageReceived += (sender, text, ts) =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                EnsureChatForm();
                string displaySender = string.IsNullOrWhiteSpace(sender) ? _session.HostMachineName : sender;
                _chatForm!.AppendMessage(displaySender, text, isSelf: false, ts);
                if (!_chatForm.Visible || !_chatForm.ContainsFocus)
                {
                    _unreadChatCount++;
                    UpdateChatButton();
                }
            });
        };

        _session.SessionEnded += reason =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                _closingBySessionEnd = true;
                MessageBox.Show(this, $"Oturum sonlandı: {reason}", "AtoRemoteSupport", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            });
        };
    }

    private void SendVideoSettings()
    {
        byte mon = (byte)Math.Max(0, _cmbMonitor.SelectedIndex);
        QualityPreset preset = _cmbQuality.SelectedIndex switch
        {
            1 => QualityPreset.HighClarity,
            2 => QualityPreset.LowBandwidth,
            _ => QualityPreset.Balanced
        };
        byte maxFps = preset switch
        {
            QualityPreset.HighClarity => (byte)60,
            QualityPreset.LowBandwidth => (byte)25,
            _ => (byte)45
        };
        _session.SendVideoSettings(mon, preset, maxFps);
    }

    private void Canvas_MouseMove(object? sender, MouseEventArgs e)
    {
        _canvas.SetLocalMousePoint(e.Location);
        if (_viewOnlyMode) return;
        if (Form.ActiveForm != this && e.Button == MouseButtons.None) return;
        if (e.Location == _lastSentMouseClientPt) return;
        if ((DateTime.UtcNow - _lastMouseMoveUtc).TotalMilliseconds < 10) return;
        if (_canvas.TryMapPointToNormalized(e.Location, out float nx, out float ny))
        {
            _lastMouseMoveUtc = DateTime.UtcNow;
            _lastSentMouseClientPt = e.Location;
            _session.SendMouse(MouseActionKind.Move, nx, ny);
        }
    }

    private void Canvas_MouseDown(object? sender, MouseEventArgs e)
    {
        _canvas.Focus();
        if (_viewOnlyMode) return;
        if (!_canvas.TryMapPointToNormalized(e.Location, out float nx, out float ny)) return;
        var kind = e.Button switch
        {
            MouseButtons.Left => MouseActionKind.LeftDown,
            MouseButtons.Right => MouseActionKind.RightDown,
            MouseButtons.Middle => MouseActionKind.MiddleDown,
            MouseButtons.XButton1 => MouseActionKind.XButton1Down,
            MouseButtons.XButton2 => MouseActionKind.XButton2Down,
            _ => MouseActionKind.Move
        };
        _session.SendMouse(kind, nx, ny);
    }

    private void Canvas_MouseUp(object? sender, MouseEventArgs e)
    {
        if (_viewOnlyMode) return;
        if (!_canvas.TryMapPointToNormalized(e.Location, out float nx, out float ny)) return;
        var kind = e.Button switch
        {
            MouseButtons.Left => MouseActionKind.LeftUp,
            MouseButtons.Right => MouseActionKind.RightUp,
            MouseButtons.Middle => MouseActionKind.MiddleUp,
            MouseButtons.XButton1 => MouseActionKind.XButton1Up,
            MouseButtons.XButton2 => MouseActionKind.XButton2Up,
            _ => MouseActionKind.Move
        };
        _session.SendMouse(kind, nx, ny);
    }

    private void Canvas_MouseWheel(object? sender, MouseEventArgs e)
    {
        if (_viewOnlyMode) return;
        if (_canvas.TryMapPointToNormalized(e.Location, out float nx, out float ny))
            _session.SendMouse(MouseActionKind.Wheel, nx, ny, (short)e.Delta);
    }

    private void Canvas_DragEnter(object? sender, DragEventArgs e)
    {
        if (_viewOnlyMode) return;
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void Canvas_DragDrop(object? sender, DragEventArgs e)
    {
        if (_viewOnlyMode) return;
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            uint batchId = _session.UploadPaths(files, triggerPaste: true);
            if (batchId != 0)
                _activeTransferBatchId = batchId;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F11)
        {
            ToggleFullscreen();
            return true;
        }

        if (!_viewOnlyMode && _canvas.Focused && (msg.Msg == WM_KEYDOWN || msg.Msg == WM_SYSKEYDOWN))
        {
            if (keyData == (Keys.Control | Keys.V) && TryInterceptLocalFilePaste())
            {
                ReleaseAllRemoteKeys();
                return true;
            }

            ForwardRawKeyMessage(msg, isKeyUp: false);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            OnLocalClipboardUpdated();
        }
        else if (!_viewOnlyMode && _canvas.Focused && (m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYUP))
        {
            ForwardRawKeyMessage(m, isKeyUp: true);
        }
        base.WndProc(ref m);
    }

    private void ForwardRawKeyMessage(Message m, bool isKeyUp)
    {
        if (_viewOnlyMode) return;
        ushort vk = (ushort)((long)m.WParam & 0xFFFF);
        long lp = (long)m.LParam;
        ushort scan = (ushort)((lp >> 16) & 0xFF);
        bool ext = (lp & (1L << 24)) != 0;
        if (isKeyUp) _pressedKeys.Remove(vk);
        else _pressedKeys.Add(vk);
        _session.SendKey(vk, scan, isKeyUp, ext);
    }

    private void ReleaseAllRemoteKeys()
    {
        _pressedKeys.Clear();
        _session.SendSpecialAction(SpecialActionKind.ReleaseAllKeys);
    }

    private void ToggleViewOnlyMode()
    {
        _viewOnlyMode = !_viewOnlyMode;
        if (_viewOnlyMode)
        {
            ReleaseAllRemoteKeys();
            _lastSentMouseClientPt = new Point(-1, -1);
            _btnViewOnly.Text = "Sadece İzle: AÇIK";
            _btnViewOnly.BackColor = Color.FromArgb(205, 130, 20);
            _canvas.Cursor = Cursors.Default;
        }
        else
        {
            _btnViewOnly.Text = "Sadece İzle";
            _btnViewOnly.BackColor = Color.FromArgb(52, 62, 80);
            _canvas.Cursor = Cursors.Default;
        }
    }

    private void OpenOrFocusFileManager()
    {
        if (_fileManagerForm is { IsDisposed: false })
        {
            if (!_fileManagerForm.Visible)
                _fileManagerForm.Show(this);
            if (_fileManagerForm.WindowState == FormWindowState.Minimized)
                _fileManagerForm.WindowState = FormWindowState.Normal;
            _fileManagerForm.BringToFront();
            _fileManagerForm.Activate();
            return;
        }

        _fileManagerForm = new FileManagerForm(_session);
        _fileManagerForm.FormClosed += (_, _) => _fileManagerForm = null;
        _fileManagerForm.Show(this);
    }

    private void EnsureChatForm()
    {
        if (_chatForm is { IsDisposed: false })
            return;

        _chatForm = new ChatForm(_session.HostMachineName, _session.DeviceId);
        _chatForm.MessageSubmitted += text =>
        {
            _session.SendChatMessage(text);
            _chatForm?.AppendMessage(_session.TechnicianName, text, isSelf: true);
        };
        _chatForm.NudgeRequested += SendNudgeWithCooldown;
        _chatForm.Activated += (_, _) => ResetChatUnread();
        _chatForm.VisibleChanged += (_, _) =>
        {
            if (_chatForm?.Visible == true)
                ResetChatUnread();
        };
        _chatForm.SetNudgeCooldownRemaining(_nudgeCooldownRemaining);
    }

    private void OpenOrFocusChat()
    {
        EnsureChatForm();
        if (!_chatForm!.Visible)
            _chatForm.Show(this);
        if (_chatForm.WindowState == FormWindowState.Minimized)
            _chatForm.WindowState = FormWindowState.Normal;
        _chatForm.Activate();
        ResetChatUnread();
    }

    private void ResetChatUnread()
    {
        if (_unreadChatCount == 0) return;
        _unreadChatCount = 0;
        UpdateChatButton();
    }

    private void UpdateChatButton()
    {
        if (_unreadChatCount > 0)
        {
            _btnChat.Text = $"Sohbet ({_unreadChatCount})";
            _btnChat.BackColor = Color.FromArgb(205, 130, 20);
        }
        else
        {
            _btnChat.Text = "Sohbet";
            _btnChat.BackColor = Color.FromArgb(52, 62, 80);
        }
    }

    private void SendNudgeWithCooldown()
    {
        if (_nudgeCooldownRemaining > 0)
            return;

        _session.SendNudge();
        EnsureChatForm();
        _chatForm!.AppendSystemMessage("⚡ Titretme gönderildi.");

        _nudgeCooldownRemaining = 5;
        UpdateNudgeButtons();
        _nudgeCooldownTimer.Stop();
        _nudgeCooldownTimer.Start();
    }

    private void OnNudgeCooldownTick()
    {
        if (_nudgeCooldownRemaining > 0)
            _nudgeCooldownRemaining--;

        if (_nudgeCooldownRemaining <= 0)
        {
            _nudgeCooldownRemaining = 0;
            _nudgeCooldownTimer.Stop();
        }

        UpdateNudgeButtons();
    }

    private void UpdateNudgeButtons()
    {
        if (_nudgeCooldownRemaining > 0)
        {
            _btnNudge.Enabled = false;
            _btnNudge.Text = $"⚡ {_nudgeCooldownRemaining}s";
            _btnNudge.BackColor = Color.FromArgb(85, 65, 110);
        }
        else
        {
            _btnNudge.Enabled = true;
            _btnNudge.Text = "⚡ Titret";
            _btnNudge.BackColor = Color.FromArgb(145, 75, 195);
        }

        if (_chatForm is { IsDisposed: false })
            _chatForm.SetNudgeCooldownRemaining(_nudgeCooldownRemaining);
    }

    private bool TryInterceptLocalFilePaste()
    {
        if (_clipboardFromRemote) return false;
        try
        {
            if (System.Windows.Forms.Clipboard.ContainsFileDropList())
            {
                var list = System.Windows.Forms.Clipboard.GetFileDropList();
                if (list.Count > 0)
                {
                    var arr = new string[list.Count];
                    list.CopyTo(arr, 0);
                    uint batchId = _session.UploadPaths(arr, triggerPaste: true);
                    if (batchId != 0)
                        _activeTransferBatchId = batchId;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private void OnLocalClipboardUpdated()
    {
        if (DateTime.UtcNow < _suppressClipUntilUtc) return;
        _clipboardFromRemote = false;

        try
        {
            if (System.Windows.Forms.Clipboard.ContainsText())
            {
                string txt = System.Windows.Forms.Clipboard.GetText();
                if (!string.IsNullOrEmpty(txt) && txt != _lastLocalText)
                {
                    _lastLocalText = txt;
                    _session.SendClipboardText(txt);
                }
            }
        }
        catch { }
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _prevWindowState = WindowState;
            _prevBorderStyle = FormBorderStyle;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            FormBorderStyle = _prevBorderStyle;
            WindowState = _prevWindowState;
            _isFullscreen = false;
        }
    }

    private void UpdateStats()
    {
        int fps = Interlocked.Exchange(ref _framesThisSecond, 0);
        long bytesNow = _session.BytesReceived;
        long delta = Math.Max(0, bytesNow - _lastBytesReceived);
        _lastBytesReceived = bytesNow;
        string res = _canvas.FrameWidth > 0 ? $"{_canvas.FrameWidth}x{_canvas.FrameHeight} | " : "";
        _lblStats.Text = $"{res}{fps} FPS | {delta / 1024.0:F0} KB/s";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        Application.RemoveMessageFilter(_keyUpFilter);
        _statsTimer.Stop();
        _statsTimer.Dispose();
        _nudgeCooldownTimer.Stop();
        _nudgeCooldownTimer.Dispose();
        if (_chatForm is not null && !_chatForm.IsDisposed)
        {
            _chatForm.AllowRealClose = true;
            _chatForm.Close();
            _chatForm.Dispose();
            _chatForm = null;
        }
        if (_fileManagerForm is not null && !_fileManagerForm.IsDisposed)
        {
            _fileManagerForm.Close();
            _fileManagerForm.Dispose();
            _fileManagerForm = null;
        }
        if (!_closingBySessionEnd)
        {
            ReleaseAllRemoteKeys();
            _session.EndSession();
        }
        _session.Dispose();
        base.OnFormClosing(e);
    }

    private sealed class KeyUpMessageFilter(RemoteViewerForm owner) : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m)
        {
            if (!owner._viewOnlyMode && (m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYUP) && !owner._canvas.Focused && owner._pressedKeys.Count > 0)
            {
                ushort vk = (ushort)((long)m.WParam & 0xFFFF);
                if (owner._pressedKeys.Contains(vk))
                    owner.ForwardRawKeyMessage(m, isKeyUp: true);
            }
            return false;
        }
    }

    private static Button MakeToolBtn(string text, int w, Action onClick, Color? back = null)
    {
        var b = new Button { Text = text, Size = new Size(w, 28), Margin = new Padding(0, 1, 4, 2) };
        StyleToolbarBtn(b, back ?? Color.FromArgb(52, 62, 80));
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void StyleToolbarBtn(Button btn, Color back)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = back;
        btn.ForeColor = Color.White;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderSize = 0;
    }

    private static void RetryClipboard(Action action)
    {
        for (int i = 0; i < 6; i++)
        {
            try { action(); return; }
            catch (ExternalException) { Thread.Sleep(25); }
            catch { return; }
        }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
