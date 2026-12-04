using System.Drawing;
using HizliBaglan.Client.Clipboard;
using HizliBaglan.Client.Config;
using HizliBaglan.Client.Service;
using HizliBaglan.Client.Services;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Updates;

namespace HizliBaglan.Client.UI;

public sealed class ClientMainForm : Form
{
    private readonly ClientConfig _config;
    private readonly ClipboardMonitor _clipboard;
    private readonly HostAgent _agent;
    private readonly NotifyIcon _trayIcon;
    private readonly bool _startMinimized;
    private readonly bool _isSystemAgent;
    private readonly bool _isInstalledMode;
    private bool _initialHideDone;

    private readonly Label _lblStatusDot = new();
    private readonly Label _lblStatusText = new();
    private readonly TextBox _txtDeviceId = new();
    private readonly TextBox _txtPassword = new();
    private readonly CheckBox _chkFixedPwd = new();
    private Button _btnSavePwd = null!;
    private readonly TextBox _txtCustomerName = new();
    private readonly TextBox _txtCallNote = new();
    private Button _btnServiceCall = null!;
    private readonly Label _lblCallStatus = new();
    private readonly Panel _pnlActiveSession = new();
    private readonly Label _lblSessionInfo = new();
    private Button _btnChat = null!;
    private ChatForm? _chatForm;
    private int _unreadChatCount;
    private string? _activeTechName;
    private bool _startupUpdateChecked;
    private bool _allowClose;

    public ClientMainForm() : this(false, false) { }

    public ClientMainForm(bool startMinimized, bool isSystemAgent, bool? forceInstalledUiForTest = null)
    {
        _startMinimized = startMinimized;
        _isSystemAgent = isSystemAgent;
        _isInstalledMode = forceInstalledUiForTest ?? (isSystemAgent || ClientInstaller.IsInstalled());

        _config = ClientConfig.Load(useMachineScope: isSystemAgent);
        _clipboard = new ClipboardMonitor(this);
        _agent = new HostAgent(_config, _clipboard);

        Text = "AtoRemoteSupport — Uzak Destek";
        ClientSize = new Size(440, 565);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        if (_startMinimized)
        {
            Opacity = 0;
            ShowInTaskbar = false;
        }

        _trayIcon = new NotifyIcon
        {
            Text = _isSystemAgent ? "AtoRemoteSupport (Servis)" : "AtoRemoteSupport",
            Icon = SystemIcons.Application,
            Visible = true
        };
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Pencereyi Aç", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add("Çıkış", null, (_, _) => ExitApp());
        _trayIcon.ContextMenuStrip = trayMenu;
        _trayIcon.DoubleClick += (_, _) => RestoreWindow();

        BuildUi();
        WireEvents();

        _agent.Start();
    }

    private void BuildUi()
    {
        int pad = 18;
        int w = ClientSize.Width - pad * 2;
        int y = 14;

        // Top Header + Status
        var lblTitle = new Label
        {
            Text = "AtoRemoteSupport",
            Font = new Font("Segoe UI", 14.5f, FontStyle.Bold),
            ForeColor = Color.White,
            Location = new Point(pad, y),
            AutoSize = true
        };
        Controls.Add(lblTitle);

        _lblStatusDot.Text = "●";
        _lblStatusDot.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        _lblStatusDot.ForeColor = Color.Orange;
        _lblStatusDot.Location = new Point(pad + 190, y + 6);
        _lblStatusDot.AutoSize = true;
        Controls.Add(_lblStatusDot);

        _lblStatusText.Text = "Sunucuya bağlanılıyor...";
        _lblStatusText.ForeColor = Color.FromArgb(185, 195, 210);
        _lblStatusText.Location = new Point(pad + 208, y + 7);
        _lblStatusText.Size = new Size(w - 208, 22);
        Controls.Add(_lblStatusText);

        y += 42;

        // Active Session Banner (hidden initially)
        _pnlActiveSession.Location = new Point(pad, y);
        _pnlActiveSession.Size = new Size(w, 46);
        _pnlActiveSession.BackColor = Color.FromArgb(175, 45, 55);
        _pnlActiveSession.Visible = false;

        _lblSessionInfo.Text = "Teknisyen bağlı";
        _lblSessionInfo.ForeColor = Color.White;
        _lblSessionInfo.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _lblSessionInfo.Location = new Point(10, 13);
        _lblSessionInfo.Size = new Size(w - 226, 22);
        _lblSessionInfo.AutoEllipsis = true;
        _pnlActiveSession.Controls.Add(_lblSessionInfo);

        _btnChat = MakeButton("Sohbet", new Point(w - 210, 8), new Size(94, 30), Color.FromArgb(52, 62, 80));
        _btnChat.Click += (_, _) => OpenOrFocusChat();
        _pnlActiveSession.Controls.Add(_btnChat);

        var btnDisconnect = new Button
        {
            Text = "Bağlantıyı Kes",
            Location = new Point(w - 110, 8),
            Size = new Size(102, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(120, 20, 28),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btnDisconnect.FlatAppearance.BorderSize = 0;
        btnDisconnect.Click += (_, _) => _agent.DisconnectActiveSession();
        _pnlActiveSession.Controls.Add(btnDisconnect);
        Controls.Add(_pnlActiveSession);

        // Credentials Card
        var cardCreds = CreateCard(pad, y, w, 178);
        Controls.Add(cardCreds);

        var lblIdCap = new Label { Text = "CİHAZ ID'NİZ", ForeColor = Color.FromArgb(135, 150, 175), Font = new Font("Segoe UI", 8f, FontStyle.Bold), Location = new Point(14, 12), AutoSize = true };
        cardCreds.Controls.Add(lblIdCap);

        _txtDeviceId.Text = AuthCrypto.FormatDeviceId(_config.DeviceId);
        _txtDeviceId.ReadOnly = true;
        _txtDeviceId.BorderStyle = BorderStyle.None;
        _txtDeviceId.BackColor = cardCreds.BackColor;
        _txtDeviceId.ForeColor = Color.FromArgb(90, 195, 255);
        _txtDeviceId.Font = new Font("Consolas", 18f, FontStyle.Bold);
        _txtDeviceId.Location = new Point(14, 30);
        _txtDeviceId.Size = new Size(210, 32);
        cardCreds.Controls.Add(_txtDeviceId);

        var btnCopyId = MakeButton("ID Kopyala", new Point(w - 105, 28), new Size(90, 30), Color.FromArgb(52, 62, 80));
        btnCopyId.Click += (_, _) =>
        {
            try { System.Windows.Forms.Clipboard.SetText(AuthCrypto.FormatDeviceId(_config.DeviceId)); } catch { }
        };
        cardCreds.Controls.Add(btnCopyId);

        var lblPwdCap = new Label { Text = "BAĞLANTI ŞİFRESİ", ForeColor = Color.FromArgb(135, 150, 175), Font = new Font("Segoe UI", 8f, FontStyle.Bold), Location = new Point(14, 78), AutoSize = true };
        cardCreds.Controls.Add(lblPwdCap);

        _txtPassword.Text = _agent.CurrentPassword;
        _txtPassword.ReadOnly = !_config.UseFixedPassword;
        _txtPassword.BackColor = Color.FromArgb(24, 27, 34);
        _txtPassword.ForeColor = Color.White;
        _txtPassword.BorderStyle = BorderStyle.FixedSingle;
        _txtPassword.Font = new Font("Consolas", 14f, FontStyle.Bold);
        _txtPassword.Location = new Point(14, 98);
        _txtPassword.Size = new Size(160, 30);
        cardCreds.Controls.Add(_txtPassword);

        var btnRefreshPwd = MakeButton("Yenile", new Point(182, 98), new Size(76, 30), Color.FromArgb(52, 62, 80));
        btnRefreshPwd.Click += (_, _) =>
        {
            _txtPassword.Text = _agent.RefreshDynamicPassword();
        };
        cardCreds.Controls.Add(btnRefreshPwd);

        _btnSavePwd = MakeButton("Kaydet", new Point(266, 98), new Size(76, 30), Color.FromArgb(46, 115, 220));
        _btnSavePwd.Visible = _config.UseFixedPassword;
        _btnSavePwd.Click += (_, _) =>
        {
            _agent.UpdatePasswordSettings(_chkFixedPwd.Checked, _txtPassword.Text);
            _txtPassword.Text = _agent.CurrentPassword;
        };
        cardCreds.Controls.Add(_btnSavePwd);

        _chkFixedPwd.Text = "Sabit şifre kullan (kendi cihazım için)";
        _chkFixedPwd.Checked = _config.UseFixedPassword;
        _chkFixedPwd.ForeColor = Color.FromArgb(190, 200, 215);
        _chkFixedPwd.Location = new Point(14, 140);
        _chkFixedPwd.AutoSize = true;
        _chkFixedPwd.CheckedChanged += (_, _) =>
        {
            _txtPassword.ReadOnly = !_chkFixedPwd.Checked;
            _btnSavePwd.Visible = _chkFixedPwd.Checked;
            _agent.UpdatePasswordSettings(_chkFixedPwd.Checked, _txtPassword.Text);
            _txtPassword.Text = _agent.CurrentPassword;
        };
        cardCreds.Controls.Add(_chkFixedPwd);

        y += 192;

        // Service Call Card
        var cardCall = CreateCard(pad, y, w, 210);
        Controls.Add(cardCall);

        var lblCallTitle = new Label
        {
            Text = "SERVİS ÇAĞRISI OLUŞTUR (ŞİFRESİZ DESTEK)",
            ForeColor = Color.FromArgb(100, 220, 155),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Location = new Point(14, 12),
            AutoSize = true
        };
        cardCall.Controls.Add(lblCallTitle);

        cardCall.Controls.Add(new Label { Text = "Adınız / Firma:", ForeColor = Color.FromArgb(185, 195, 210), Location = new Point(14, 40), AutoSize = true });
        _txtCustomerName.Text = _config.CustomerName;
        _txtCustomerName.BackColor = Color.FromArgb(24, 27, 34);
        _txtCustomerName.ForeColor = Color.White;
        _txtCustomerName.BorderStyle = BorderStyle.FixedSingle;
        _txtCustomerName.Location = new Point(14, 60);
        _txtCustomerName.Size = new Size(w - 28, 26);
        cardCall.Controls.Add(_txtCustomerName);

        cardCall.Controls.Add(new Label { Text = "Kısa Not / Sorun:", ForeColor = Color.FromArgb(185, 195, 210), Location = new Point(14, 92), AutoSize = true });
        _txtCallNote.PlaceholderText = "Örn: Fatura yazdırma hatası...";
        _txtCallNote.BackColor = Color.FromArgb(24, 27, 34);
        _txtCallNote.ForeColor = Color.White;
        _txtCallNote.BorderStyle = BorderStyle.FixedSingle;
        _txtCallNote.Location = new Point(14, 112);
        _txtCallNote.Size = new Size(w - 28, 26);
        cardCall.Controls.Add(_txtCallNote);

        _btnServiceCall = MakeButton("Servis Çağrısı Gönder", new Point(14, 148), new Size(w - 28, 36), Color.FromArgb(30, 145, 90));
        _btnServiceCall.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _btnServiceCall.Click += (_, _) =>
        {
            bool nextState = !_agent.IsServiceCallActive;
            _agent.SetServiceCall(nextState, _txtCustomerName.Text, _txtCallNote.Text);
        };
        cardCall.Controls.Add(_btnServiceCall);

        _lblCallStatus.Text = "Çağrı gönderildiğinde teknisyen direkt bağlanabilir.";
        _lblCallStatus.ForeColor = Color.FromArgb(150, 160, 180);
        _lblCallStatus.Font = new Font("Segoe UI", 8.5f);
        _lblCallStatus.Location = new Point(14, 188);
        _lblCallStatus.Size = new Size(w - 28, 18);
        cardCall.Controls.Add(_lblCallStatus);

        // Install Status Card / Bar
        y += 222;
        var cardInstall = CreateCard(pad, y, w, 44);
        Controls.Add(cardInstall);

        if (_isInstalledMode)
        {
            var lblInstalled = new Label
            {
                Text = "✓ Kurulu Mod (Servis + UAC Aktif)",
                ForeColor = Color.FromArgb(85, 220, 145),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Location = new Point(12, 13),
                Size = new Size(w - 106, 20),
                AutoEllipsis = true
            };
            cardInstall.Controls.Add(lblInstalled);

            var btnUninstall = MakeButton("Kaldır", new Point(w - 90, 7), new Size(80, 30), Color.FromArgb(175, 45, 55));
            btnUninstall.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            btnUninstall.Click += (_, _) => PromptAndUninstall();
            cardInstall.Controls.Add(btnUninstall);
        }
        else
        {
            var btnInstall = MakeButton("Bu Bilgisayara Kur (Servis + UAC)", new Point(8, 6), new Size(w - 16, 32), Color.FromArgb(46, 115, 220));
            btnInstall.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnInstall.Click += (_, _) => PromptAndInstall();
            cardInstall.Controls.Add(btnInstall);
        }

        // Compact Footer: Version + Check Updates
        var lblVersion = new Label
        {
            Text = $"v{GetCurrentVersionString()}",
            ForeColor = Color.FromArgb(135, 150, 175),
            Font = new Font("Segoe UI", 8.5f),
            Location = new Point(pad, 530),
            AutoSize = true
        };
        Controls.Add(lblVersion);

        var btnCheckUpdate = MakeButton("Güncelleme Denetle", new Point(pad + w - 150, 524), new Size(150, 30), Color.FromArgb(52, 62, 80));
        btnCheckUpdate.Click += (_, _) => OpenUpdateDialog();
        Controls.Add(btnCheckUpdate);
    }

    private void WireEvents()
    {
        _agent.RelayStatusChanged += (msg, ok) => BeginInvoke(() =>
        {
            _lblStatusText.Text = msg;
            _lblStatusDot.ForeColor = ok ? Color.FromArgb(65, 210, 120) : Color.Orange;
        });

        _agent.ServiceCallStatusChanged += active => BeginInvoke(() =>
        {
            if (active)
            {
                _btnServiceCall.Text = "Çağrı Aktif — İptal Et";
                _btnServiceCall.BackColor = Color.FromArgb(190, 95, 30);
                _lblCallStatus.Text = "Teknisyen sırasına eklendi. Teknisyen izin istemeden bağlanabilir.";
                _lblCallStatus.ForeColor = Color.FromArgb(100, 225, 155);
            }
            else
            {
                _btnServiceCall.Text = "Servis Çağrısı Gönder";
                _btnServiceCall.BackColor = Color.FromArgb(30, 145, 90);
                _lblCallStatus.Text = "Çağrı gönderildiğinde teknisyen direkt bağlanabilir.";
                _lblCallStatus.ForeColor = Color.FromArgb(150, 160, 180);
            }
        });

        _agent.ActiveSessionChanged += techName => BeginInvoke(() =>
        {
            if (string.IsNullOrEmpty(techName))
            {
                _activeTechName = null;
                _pnlActiveSession.Visible = false;
                CloseAndDisposeChatForm();
            }
            else
            {
                _activeTechName = techName;
                _unreadChatCount = 0;
                UpdateChatBadge();
                _lblSessionInfo.Text = $"Teknisyen Bağlı: {techName}";
                _pnlActiveSession.Visible = true;
                _pnlActiveSession.BringToFront();
            }
        });

        _agent.ChatMessageReceived += (senderName, text, sentUnixMs) => BeginInvoke(() =>
        {
            if (IsDisposed || string.IsNullOrEmpty(_activeTechName))
                return;

            var chat = EnsureChatForm();
            bool wasHidden = !chat.Visible;
            bool isFocused = chat.Visible && chat.WindowState != FormWindowState.Minimized && Form.ActiveForm == chat;

            chat.AppendMessage(senderName, text, isSelf: false, sentUnixMs);

            if (wasHidden)
            {
                chat.Show();
                chat.BringToFront();
                chat.Activate();
                ResetUnreadChat();
            }
            else if (!isFocused)
            {
                _unreadChatCount++;
                UpdateChatBadge();
            }
        });

        _agent.NudgeReceived += techName => BeginInvoke(() =>
        {
            if (IsDisposed || string.IsNullOrEmpty(_activeTechName))
                return;

            var chat = EnsureChatForm();
            chat.TriggerNudge(techName);
            ResetUnreadChat();
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_startMinimized && !_initialHideDone)
        {
            _initialHideDone = true;
            Hide();
            Opacity = 1;
            ShowInTaskbar = true;
        }
        if (!_startupUpdateChecked)
        {
            _startupUpdateChecked = true;
            _ = CheckForUpdatesOnStartupAsync();
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.UpdateManifestUrl))
            return;

        try
        {
            using var svc = new UpdateService();
            var result = await svc.CheckForUpdateAsync(
                _config.UpdateManifestUrl.Trim(),
                GetCurrentVersionString(),
                isTechnician: false);

            if (IsDisposed || !IsHandleCreated)
                return;

            if (result.IsUpdateAvailable && result.Artifact is not null)
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed) return;

                    string notesPart = string.IsNullOrWhiteSpace(result.Notes)
                        ? string.Empty
                        : $"\n\nYenilikler:\n{result.Notes}";

                    string prompt = $"Yeni bir güncelleme mevcut: v{result.LatestVersion} (Mevcut: v{result.CurrentVersion}){notesPart}\n\nŞimdi güncellemek ister misiniz?";
                    var answer = MessageBox.Show(
                        this,
                        prompt,
                        "AtoRemoteSupport — Güncelleme Mevcut",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);

                    if (answer == DialogResult.Yes)
                    {
                        using var dlg = new UpdateDialog(
                            _config,
                            GetCurrentVersionString(),
                            ExitApp,
                            result,
                            autoStartUpdate: true);
                        dlg.ShowDialog(this);
                    }
                });
            }
        }
        catch { }
    }

    private ChatForm EnsureChatForm()
    {
        if (_chatForm is null || _chatForm.IsDisposed)
        {
            _chatForm = new ChatForm(_activeTechName ?? "Teknisyen");
            _chatForm.MessageSubmitted += text =>
            {
                _agent.SendChatMessage(text);
                _chatForm?.AppendMessage("Siz", text, isSelf: true);
            };
            _chatForm.Activated += (_, _) => ResetUnreadChat();
            _chatForm.VisibleChanged += (_, _) =>
            {
                if (_chatForm is { Visible: true } && _chatForm.WindowState != FormWindowState.Minimized)
                    ResetUnreadChat();
            };
        }
        return _chatForm;
    }

    private void OpenOrFocusChat()
    {
        if (string.IsNullOrEmpty(_activeTechName))
            return;

        var chat = EnsureChatForm();
        if (chat.WindowState == FormWindowState.Minimized)
            chat.WindowState = FormWindowState.Normal;

        chat.Show();
        chat.BringToFront();
        chat.Activate();
        ResetUnreadChat();
    }

    private void ResetUnreadChat()
    {
        if (_unreadChatCount == 0)
            return;

        _unreadChatCount = 0;
        UpdateChatBadge();
    }

    private void UpdateChatBadge()
    {
        if (_btnChat.IsDisposed) return;
        if (_unreadChatCount > 0)
        {
            _btnChat.Text = $"Sohbet ({_unreadChatCount})";
            _btnChat.BackColor = Color.FromArgb(46, 115, 220);
        }
        else
        {
            _btnChat.Text = "Sohbet";
            _btnChat.BackColor = Color.FromArgb(52, 62, 80);
        }
    }

    private void CloseAndDisposeChatForm()
    {
        if (_chatForm is not null)
        {
            _chatForm.AllowRealClose = true;
            if (!_chatForm.IsDisposed)
            {
                _chatForm.Close();
                _chatForm.Dispose();
            }
            _chatForm = null;
        }
        _unreadChatCount = 0;
        UpdateChatBadge();
    }

    private void OpenUpdateDialog()
    {
        using var dlg = new UpdateDialog(_config, GetCurrentVersionString(), ExitApp);
        dlg.ShowDialog(this);
    }

    private static string GetCurrentVersionString()
    {
        var ver = typeof(ClientMainForm).Assembly.GetName().Version;
        return ver is null ? "1.1.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _trayIcon.ShowBalloonTip(1500, "AtoRemoteSupport", "Arka planda çalışmaya devam ediyor.", ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }

    public void BringToFrontFromTray()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            RestoreWindow();
            TopMost = true;
            TopMost = false;
        });
    }

    private void RestoreWindow()
    {
        Opacity = 1;
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void PromptAndInstall()
    {
        var answer = MessageBox.Show(
            this,
            "AtoRemoteSupport bu bilgisayara Windows Servisi olarak kurulacak.\n\nBu sayede teknisyen yönetici (UAC) pencerelerini ve kilit ekranını da kontrol edebilir.\n\nKuruluma devam etmek istiyor musunuz?",
            "AtoRemoteSupport — Kurulum Onayı",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (answer != DialogResult.Yes)
            return;

        string sourceExe = Environment.ProcessPath ?? string.Empty;
        string userConfig = ClientConfig.ActiveConfigPath(useMachineScope: false);
        string args = $"--install --source \"{sourceExe}\" --source-config \"{userConfig}\"";

        if (ClientInstaller.RelaunchElevated(args))
        {
            ExitApp();
        }
        else
        {
            MessageBox.Show(
                this,
                "Yönetici izni alınamadığı için kurulum başlatılamadı.",
                "AtoRemoteSupport — Kurulum",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void PromptAndUninstall()
    {
        var answer = MessageBox.Show(
            this,
            "AtoRemoteSupport servisi ve kurulumu bu bilgisayardan kaldırılsın mı?",
            "AtoRemoteSupport — Kaldırma Onayı",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (answer != DialogResult.Yes)
            return;

        if (!ClientInstaller.RelaunchElevated("--uninstall"))
        {
            MessageBox.Show(
                this,
                "Yönetici izni alınamadığı için kaldırma işlemi başlatılamadı.",
                "AtoRemoteSupport — Kaldırma",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private async void ExitApp()
    {
        _allowClose = true;
        CloseAndDisposeChatForm();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        await _agent.DisposeAsync();
        _clipboard.Dispose();
        Application.Exit();
    }

    private static Panel CreateCard(int x, int y, int w, int h) => new()
    {
        Location = new Point(x, y),
        Size = new Size(w, h),
        BackColor = Color.FromArgb(34, 39, 49)
    };

    private static Button MakeButton(string text, Point loc, Size size, Color back)
    {
        var btn = new Button
        {
            Text = text,
            Location = loc,
            Size = size,
            FlatStyle = FlatStyle.Flat,
            BackColor = back,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }
}
