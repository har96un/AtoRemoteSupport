using System.Drawing;
using System.Media;
using System.Reflection;
using System.Text.Json;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Relay;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Updates;
using HizliBaglan.Technician.Config;
using HizliBaglan.Technician.Services;

namespace HizliBaglan.Technician.UI;

public sealed class TechnicianMainForm : Form
{
    private readonly TechConfig _config;
    private readonly TechnicianClient _client = new();
    private readonly CloudflareTunnelRunner _tunnel = new();
    private RelayServer? _embeddedRelay;

    private readonly Label _lblRelayStatus = new();
    private Button _btnToggleRelay = null!;
    private Button _btnTunnel = null!;
    private readonly TextBox _txtPublicUrl = new();
    private readonly TextBox _txtTunnelToken = new();
    private readonly CheckBox _chkEmbedded = new();
    private readonly TextBox _txtExternalUrl = new();
    private readonly TextBox _txtUpdateManifestUrl = new();
    private Button _btnCheckUpdate = null!;
    private bool _startupUpdateChecked;
    private bool _updateCheckInProgress;

    private readonly TextBox _txtTargetId = new();
    private readonly TextBox _txtTargetPwd = new();
    private readonly TextBox _txtAlias = new();
    private Button _btnConnect = null!;
    private readonly ListView _lvSaved = new();
    private readonly ListView _lvCalls = new();
    private readonly Label _lblCallCount = new();
    private int _prevCallCount;

    public TechnicianMainForm()
    {
        _config = TechConfig.Load();

        Text = "AtoRemoteSupport — Teknisyen Paneli";
        ClientSize = new Size(1080, 670);
        MinimumSize = new Size(920, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(22, 25, 32);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi();
        WireEvents();
        RefreshSavedHosts();
        StartInfrastructure();
    }

    private void BuildUi()
    {
        // Top Relay & Tunnel Bar
        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Width = ClientSize.Width,
            Height = 136,
            BackColor = Color.FromArgb(30, 35, 44),
            Padding = new Padding(14, 6, 14, 10)
        };

        var row1Grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 30,
            RowCount = 1,
            ColumnCount = 7,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        row1Grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _chkEmbedded.Text = $"Dahili Relay Sunucusu (Port {_config.EmbeddedPort})";
        _chkEmbedded.Checked = _config.UseEmbeddedRelay;
        _chkEmbedded.ForeColor = Color.White;
        _chkEmbedded.AutoSize = true;
        _chkEmbedded.Margin = new Padding(0, 5, 8, 0);
        _chkEmbedded.CheckedChanged += (_, _) =>
        {
            _config.UseEmbeddedRelay = _chkEmbedded.Checked;
            _config.Save();
            SwitchRelayMode();
        };
        row1Grid.Controls.Add(_chkEmbedded, 0, 0);

        _btnToggleRelay = MakeButton("Relay Durdur", Point.Empty, new Size(102, 28), Color.FromArgb(52, 62, 80));
        _btnToggleRelay.Margin = new Padding(0, 0, 6, 0);
        _btnToggleRelay.Click += (_, _) => ToggleEmbeddedRelay();
        row1Grid.Controls.Add(_btnToggleRelay, 1, 0);

        _btnTunnel = MakeButton("Cloudflare Tüneli Aç", Point.Empty, new Size(152, 28), Color.FromArgb(205, 110, 30));
        _btnTunnel.Margin = new Padding(0, 0, 8, 0);
        _btnTunnel.Click += (_, _) => ToggleTunnel();
        row1Grid.Controls.Add(_btnTunnel, 2, 0);

        _txtPublicUrl.BackColor = Color.FromArgb(20, 23, 29);
        _txtPublicUrl.ForeColor = Color.FromArgb(110, 215, 255);
        _txtPublicUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtPublicUrl.PlaceholderText = "wss://remote.atocam.com/ws";
        _txtPublicUrl.Text = _config.FixedPublicWssUrl;
        _txtPublicUrl.Dock = DockStyle.Fill;
        _txtPublicUrl.Margin = new Padding(0, 2, 6, 2);
        row1Grid.Controls.Add(_txtPublicUrl, 3, 0);

        var btnCopyWss = MakeButton("Kopyala", Point.Empty, new Size(66, 28), Color.FromArgb(52, 62, 80));
        btnCopyWss.Margin = new Padding(0, 0, 6, 0);
        btnCopyWss.Click += (_, _) =>
        {
            string url = !string.IsNullOrWhiteSpace(_txtPublicUrl.Text) ? _txtPublicUrl.Text.Trim() : GetEffectiveServerUrlForCustomer();
            try { System.Windows.Forms.Clipboard.SetText(url); } catch { }
        };
        row1Grid.Controls.Add(btnCopyWss, 4, 0);

        var btnExportServerJson = MakeButton("server.json Kaydet", Point.Empty, new Size(126, 28), Color.FromArgb(46, 115, 220));
        btnExportServerJson.Margin = new Padding(0, 0, 6, 0);
        btnExportServerJson.Click += (_, _) => ExportCustomerServerJson();
        row1Grid.Controls.Add(btnExportServerJson, 5, 0);

        var btnCustomerPackage = MakeButton("Müşteri Paketi", Point.Empty, new Size(114, 28), Color.FromArgb(24, 145, 130));
        btnCustomerPackage.Margin = Padding.Empty;
        btnCustomerPackage.Click += (_, _) =>
        {
            using var dlg = new CustomerPackageDialog(_config, GetEffectiveClientServerUrl(), _txtUpdateManifestUrl.Text.Trim());
            dlg.ShowDialog(this);
        };
        row1Grid.Controls.Add(btnCustomerPackage, 6, 0);

        topBar.Controls.Add(row1Grid);

        // Second row: Cloudflare Named Tunnel Token + Save
        topBar.Controls.Add(new Label { Text = "Cloudflare Tünel Token:", ForeColor = Color.FromArgb(165, 175, 195), Location = new Point(14, 45), AutoSize = true });
        _txtTunnelToken.UseSystemPasswordChar = true;
        _txtTunnelToken.Text = _config.GetTunnelToken();
        _txtTunnelToken.PlaceholderText = "Sabit tünel için Zero Trust token yapıştırın (isteğe bağlı)";
        _txtTunnelToken.BackColor = Color.FromArgb(20, 23, 29);
        _txtTunnelToken.ForeColor = Color.White;
        _txtTunnelToken.BorderStyle = BorderStyle.FixedSingle;
        _txtTunnelToken.Location = new Point(165, 42);
        _txtTunnelToken.Size = new Size(340, 26);
        topBar.Controls.Add(_txtTunnelToken);

        var btnSaveTunnel = MakeButton("Tünel Ayarını Kaydet", new Point(512, 41), new Size(148, 28), Color.FromArgb(30, 145, 90));
        btnSaveTunnel.Click += (_, _) =>
        {
            _config.SetTunnelToken(_txtTunnelToken.Text);
            _config.FixedPublicWssUrl = _txtPublicUrl.Text.Trim();
            _config.Save();
            MessageBox.Show(this, "Sabit Cloudflare tünel ayarları şifreli olarak kaydedildi.", "AtoRemoteSupport", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        topBar.Controls.Add(btnSaveTunnel);

        // Third row: External Relay URL + Status
        topBar.Controls.Add(new Label { Text = "Harici Relay URL:", ForeColor = Color.FromArgb(165, 175, 195), Location = new Point(14, 79), AutoSize = true });
        _txtExternalUrl.Text = _config.ExternalServerUrl;
        _txtExternalUrl.BackColor = Color.FromArgb(20, 23, 29);
        _txtExternalUrl.ForeColor = Color.White;
        _txtExternalUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtExternalUrl.Location = new Point(132, 76);
        _txtExternalUrl.Size = new Size(290, 26);
        topBar.Controls.Add(_txtExternalUrl);

        var btnApplyExt = MakeButton("Uygula", new Point(430, 75), new Size(75, 28), Color.FromArgb(52, 62, 80));
        btnApplyExt.Click += (_, _) =>
        {
            _config.ExternalServerUrl = _txtExternalUrl.Text.Trim();
            _config.Save();
            if (!_config.UseEmbeddedRelay)
                _client.Reconnect(_config.ExternalServerUrl, _config.TechnicianKey, _config.TechnicianName);
        };
        topBar.Controls.Add(btnApplyExt);

        _lblRelayStatus.Text = "Başlatılıyor...";
        _lblRelayStatus.ForeColor = Color.Orange;
        _lblRelayStatus.Location = new Point(14, 109);
        _lblRelayStatus.Size = new Size(1030, 20);
        topBar.Controls.Add(_lblRelayStatus);

        Controls.Add(topBar);

        // Bottom Update & Version Footer Bar
        var footerBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 38,
            BackColor = Color.FromArgb(26, 30, 38),
            Padding = new Padding(12, 5, 12, 5)
        };

        var footerGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 5,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        footerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lblVersion = new Label
        {
            Text = $"v{GetCurrentVersionString()}",
            ForeColor = Color.FromArgb(145, 155, 175),
            AutoSize = true,
            Margin = new Padding(0, 5, 10, 0)
        };
        footerGrid.Controls.Add(lblVersion, 0, 0);

        var lblUpdateUrl = new Label
        {
            Text = "Güncelleme URL:",
            ForeColor = Color.FromArgb(165, 175, 195),
            AutoSize = true,
            Margin = new Padding(0, 5, 6, 0)
        };
        footerGrid.Controls.Add(lblUpdateUrl, 1, 0);

        _txtUpdateManifestUrl.Dock = DockStyle.Fill;
        _txtUpdateManifestUrl.BackColor = Color.FromArgb(20, 23, 29);
        _txtUpdateManifestUrl.ForeColor = Color.White;
        _txtUpdateManifestUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtUpdateManifestUrl.PlaceholderText = "https://.../update/manifest.json";
        _txtUpdateManifestUrl.Text = _config.UpdateManifestUrl;
        _txtUpdateManifestUrl.Margin = new Padding(0, 2, 8, 2);
        footerGrid.Controls.Add(_txtUpdateManifestUrl, 2, 0);

        var btnSaveUpdateUrl = MakeButton("URL Kaydet", Point.Empty, new Size(86, 26), Color.FromArgb(52, 62, 80));
        btnSaveUpdateUrl.Margin = new Padding(0, 1, 6, 0);
        btnSaveUpdateUrl.Click += (_, _) =>
        {
            _config.UpdateManifestUrl = _txtUpdateManifestUrl.Text.Trim();
            _config.Save();
            MessageBox.Show(this, "Güncelleme manifest URL'si kaydedildi.", "AtoRemoteSupport", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        footerGrid.Controls.Add(btnSaveUpdateUrl, 3, 0);

        _btnCheckUpdate = MakeButton("Güncelleme Denetle", Point.Empty, new Size(148, 26), Color.FromArgb(46, 115, 220));
        _btnCheckUpdate.Margin = new Padding(0, 1, 0, 0);
        _btnCheckUpdate.Click += async (_, _) => await CheckForUpdatesAsync(interactive: true);
        footerGrid.Controls.Add(_btnCheckUpdate, 4, 0);

        footerBar.Controls.Add(footerGrid);
        Controls.Add(footerBar);

        // Main Split Layout
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel1,
            BackColor = Color.FromArgb(22, 25, 32),
            Padding = new Padding(12)
        };
        Controls.Add(split);
        split.BringToFront();
        split.SplitterDistance = 420;
        Load += (_, _) => split.SplitterDistance = 420;

        // LEFT: Manual Connect + Saved Hosts
        var leftPanel = split.Panel1;
        leftPanel.Padding = new Padding(8);

        var cardManual = new Panel { Dock = DockStyle.Top, Height = 195, BackColor = Color.FromArgb(32, 37, 47), Padding = new Padding(12) };
        cardManual.Controls.Add(new Label { Text = "ID & ŞİFRE İLE BAĞLAN", Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(95, 195, 255), Location = new Point(12, 10), AutoSize = true });

        cardManual.Controls.Add(new Label { Text = "Cihaz ID:", Location = new Point(12, 40), AutoSize = true, ForeColor = Color.FromArgb(185, 195, 210) });
        _txtTargetId.PlaceholderText = "123 456 789";
        _txtTargetId.BackColor = Color.FromArgb(20, 23, 29);
        _txtTargetId.ForeColor = Color.White;
        _txtTargetId.BorderStyle = BorderStyle.FixedSingle;
        _txtTargetId.Location = new Point(92, 37);
        _txtTargetId.Size = new Size(165, 26);
        cardManual.Controls.Add(_txtTargetId);

        cardManual.Controls.Add(new Label { Text = "Şifre:", Location = new Point(12, 74), AutoSize = true, ForeColor = Color.FromArgb(185, 195, 210) });
        _txtTargetPwd.BackColor = Color.FromArgb(20, 23, 29);
        _txtTargetPwd.ForeColor = Color.White;
        _txtTargetPwd.BorderStyle = BorderStyle.FixedSingle;
        _txtTargetPwd.Location = new Point(92, 71);
        _txtTargetPwd.Size = new Size(165, 26);
        cardManual.Controls.Add(_txtTargetPwd);

        cardManual.Controls.Add(new Label { Text = "Takma Ad:", Location = new Point(12, 108), AutoSize = true, ForeColor = Color.FromArgb(185, 195, 210) });
        _txtAlias.PlaceholderText = "Kendi Ev PC (İsteğe bağlı)";
        _txtAlias.BackColor = Color.FromArgb(20, 23, 29);
        _txtAlias.ForeColor = Color.White;
        _txtAlias.BorderStyle = BorderStyle.FixedSingle;
        _txtAlias.Location = new Point(92, 105);
        _txtAlias.Size = new Size(165, 26);
        cardManual.Controls.Add(_txtAlias);

        _btnConnect = MakeButton("Bağlan", new Point(272, 37), new Size(110, 60), Color.FromArgb(46, 115, 220));
        _btnConnect.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        _btnConnect.Click += async (_, _) => await ConnectManualAsync();
        cardManual.Controls.Add(_btnConnect);

        var btnSaveHost = MakeButton("Kaydet", new Point(272, 104), new Size(110, 28), Color.FromArgb(52, 62, 80));
        btnSaveHost.Click += (_, _) => SaveCurrentHost();
        cardManual.Controls.Add(btnSaveHost);

        cardManual.Controls.Add(new Label
        {
            Text = "Kayıtlı cihazlara çift tıklayarak tek tıkla bağlanabilirsiniz.",
            ForeColor = Color.FromArgb(135, 145, 165),
            Font = new Font("Segoe UI", 8f),
            Location = new Point(12, 152),
            AutoSize = true
        });
        leftPanel.Controls.Add(cardManual);

        var savedHeader = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 8, 0, 2) };
        savedHeader.Controls.Add(new Label { Text = "KAYITLI BİLGİSAYARLAR", Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(170, 180, 200), Dock = DockStyle.Left, AutoSize = true });
        var btnDelSaved = MakeButton("Sil", new Point(0, 0), new Size(56, 24), Color.FromArgb(135, 45, 55));
        btnDelSaved.Dock = DockStyle.Right;
        btnDelSaved.Click += (_, _) => DeleteSelectedSavedHost();
        savedHeader.Controls.Add(btnDelSaved);
        leftPanel.Controls.Add(savedHeader);
        savedHeader.BringToFront();

        _lvSaved.Dock = DockStyle.Fill;
        _lvSaved.View = View.Details;
        _lvSaved.FullRowSelect = true;
        _lvSaved.BackColor = Color.FromArgb(30, 35, 44);
        _lvSaved.ForeColor = Color.White;
        _lvSaved.BorderStyle = BorderStyle.None;
        _lvSaved.Columns.Add("Ad", 190);
        _lvSaved.Columns.Add("Cihaz ID", 140);
        _lvSaved.DoubleClick += async (_, _) => await ConnectSelectedSavedAsync();
        leftPanel.Controls.Add(_lvSaved);
        _lvSaved.BringToFront();

        // RIGHT: Live Service Calls Queue
        var rightPanel = split.Panel2;
        rightPanel.Padding = new Padding(8);

        var callsHeader = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(32, 37, 47), Padding = new Padding(12, 8, 12, 8) };
        _lblCallCount.Text = "CANLI SERVİS ÇAĞRILARI (0)";
        _lblCallCount.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _lblCallCount.ForeColor = Color.FromArgb(100, 225, 155);
        _lblCallCount.Dock = DockStyle.Left;
        _lblCallCount.AutoSize = true;
        callsHeader.Controls.Add(_lblCallCount);

        var btnDirectConnect = MakeButton("Direkt Bağlan (İzinsiz)", new Point(0, 0), new Size(195, 28), Color.FromArgb(30, 150, 92));
        btnDirectConnect.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        btnDirectConnect.Dock = DockStyle.Right;
        btnDirectConnect.Click += async (_, _) => await ConnectSelectedServiceCallAsync();
        callsHeader.Controls.Add(btnDirectConnect);
        rightPanel.Controls.Add(callsHeader);

        _lvCalls.Dock = DockStyle.Fill;
        _lvCalls.View = View.Details;
        _lvCalls.FullRowSelect = true;
        _lvCalls.BackColor = Color.FromArgb(30, 35, 44);
        _lvCalls.ForeColor = Color.White;
        _lvCalls.BorderStyle = BorderStyle.None;
        _lvCalls.Columns.Add("Cihaz ID", 115);
        _lvCalls.Columns.Add("Müşteri / Firma", 145);
        _lvCalls.Columns.Add("Not / Sorun", 180);
        _lvCalls.Columns.Add("Bilgisayar", 110);
        _lvCalls.Columns.Add("Saat", 65);
        _lvCalls.DoubleClick += async (_, _) => await ConnectSelectedServiceCallAsync();
        rightPanel.Controls.Add(_lvCalls);
        _lvCalls.BringToFront();
    }

    private void WireEvents()
    {
        _client.ConnectionStatusChanged += (msg, ok) => BeginInvoke(() =>
        {
            UpdateStatusBar(msg, ok);
        });

        _client.ServiceCallsUpdated += calls => BeginInvoke(() =>
        {
            _lvCalls.BeginUpdate();
            _lvCalls.Items.Clear();
            foreach (var c in calls)
            {
                var item = new ListViewItem(AuthCrypto.FormatDeviceId(c.DeviceId)) { Tag = c };
                item.SubItems.Add(c.CustomerName);
                item.SubItems.Add(c.Note);
                item.SubItems.Add(c.MachineName);
                item.SubItems.Add(DateTimeOffset.FromUnixTimeMilliseconds(c.CreatedUnixMs).LocalDateTime.ToString("HH:mm"));
                _lvCalls.Items.Add(item);
            }
            _lvCalls.EndUpdate();

            _lblCallCount.Text = $"CANLI SERVİS ÇAĞRILARI ({calls.Count})";
            if (calls.Count > _prevCallCount)
            {
                SystemSounds.Asterisk.Play();
            }
            _prevCallCount = calls.Count;
        });

        _tunnel.StatusChanged += msg => BeginInvoke(() => UpdateStatusBar(msg, _client.IsConnected));
        _tunnel.TunnelUrlReady += wssUrl => BeginInvoke(() => _txtPublicUrl.Text = wssUrl);
    }

    private void StartInfrastructure()
    {
        _ = Task.Run(() => TransferPathHelper.CleanupStaleSubdirectories(
            Path.Combine(Path.GetTempPath(), "AtoRemoteSupport_TechIn"),
            TimeSpan.FromHours(24)));

        if (_config.UseEmbeddedRelay)
        {
            StartEmbeddedRelay();
            _client.Start($"ws://127.0.0.1:{_config.EmbeddedPort}/ws", _config.TechnicianKey, _config.TechnicianName);
        }
        else
        {
            _btnToggleRelay.Text = "Relay Başlat";
            _client.Start(_config.ExternalServerUrl, _config.TechnicianKey, _config.TechnicianName);
        }
    }

    private void StartEmbeddedRelay()
    {
        if (_embeddedRelay is { IsRunning: true }) return;
        try
        {
            _embeddedRelay = new RelayServer("0.0.0.0", _config.EmbeddedPort, _config.TechnicianKey)
            {
                UpdatesDirectory = string.IsNullOrWhiteSpace(_config.UpdatesDirectory)
                    ? Path.Combine(AppContext.BaseDirectory, "updates")
                    : _config.UpdatesDirectory
            };
            _embeddedRelay.StatsChanged += () => BeginInvoke(() => UpdateStatusBar("Relay Aktif", _client.IsConnected));
            _embeddedRelay.Start();
            _btnToggleRelay.Text = "Relay Durdur";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Dahili Relay başlatılamadı (Port {_config.EmbeddedPort}): {ex.Message}", "Hata", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void ToggleEmbeddedRelay()
    {
        if (_embeddedRelay is { IsRunning: true })
        {
            await _embeddedRelay.DisposeAsync();
            _embeddedRelay = null;
            _btnToggleRelay.Text = "Relay Başlat";
            UpdateStatusBar("Dahili Relay durduruldu", false);
        }
        else
        {
            StartEmbeddedRelay();
            if (_config.UseEmbeddedRelay)
                _client.Reconnect($"ws://127.0.0.1:{_config.EmbeddedPort}/ws", _config.TechnicianKey, _config.TechnicianName);
        }
    }

    private async void SwitchRelayMode()
    {
        if (_config.UseEmbeddedRelay)
        {
            StartEmbeddedRelay();
            _client.Reconnect($"ws://127.0.0.1:{_config.EmbeddedPort}/ws", _config.TechnicianKey, _config.TechnicianName);
        }
        else
        {
            if (_embeddedRelay is not null)
            {
                await _embeddedRelay.DisposeAsync();
                _embeddedRelay = null;
                _btnToggleRelay.Text = "Relay Başlat";
            }
            _client.Reconnect(_config.ExternalServerUrl, _config.TechnicianKey, _config.TechnicianName);
        }
    }

    private void ToggleTunnel()
    {
        if (_tunnel.IsRunning)
        {
            _tunnel.Stop();
            _btnTunnel.Text = "Cloudflare Tüneli Aç";
            if (string.IsNullOrWhiteSpace(_config.GetTunnelToken()))
                _txtPublicUrl.Text = string.Empty;
            return;
        }

        if (_embeddedRelay is not { IsRunning: true })
            StartEmbeddedRelay();

        string token = _txtTunnelToken.Text.Trim();
        bool started;
        string err;
        if (!string.IsNullOrWhiteSpace(token))
        {
            _config.SetTunnelToken(token);
            _config.FixedPublicWssUrl = _txtPublicUrl.Text.Trim();
            _config.Save();
            started = _tunnel.StartNamedTunnel(token, _config.FixedPublicWssUrl, out err);
        }
        else
        {
            started = _tunnel.Start(_config.EmbeddedPort, out err);
        }

        if (started)
        {
            _btnTunnel.Text = "Tüneli Kapat";
        }
        else
        {
            MessageBox.Show(this, err, "Cloudflare Tüneli", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private string GetEffectiveClientServerUrl()
    {
        string publicUrl = _txtPublicUrl.Text.Trim();
        if (publicUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
            publicUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            return publicUrl;
        }

        return _config.ExternalServerUrl;
    }

    private string GetEffectiveServerUrlForCustomer()
    {
        if (!string.IsNullOrWhiteSpace(_tunnel.PublicWebSocketUrl))
            return _tunnel.PublicWebSocketUrl;
        if (!string.IsNullOrWhiteSpace(_txtPublicUrl.Text))
            return _txtPublicUrl.Text.Trim();
        if (_config.UseEmbeddedRelay)
            return $"ws://<TEKNISYEN-IP>:{_config.EmbeddedPort}/ws";
        return _config.ExternalServerUrl;
    }

    private void ExportCustomerServerJson()
    {
        string url = GetEffectiveServerUrlForCustomer();
        string updateUrl = !string.IsNullOrWhiteSpace(_txtUpdateManifestUrl.Text)
            ? _txtUpdateManifestUrl.Text.Trim()
            : _config.UpdateManifestUrl.Trim();
        if (!string.Equals(updateUrl, _config.UpdateManifestUrl, StringComparison.Ordinal))
        {
            _config.UpdateManifestUrl = updateUrl;
            _config.Save();
        }

        using var sfd = new SaveFileDialog
        {
            FileName = "server.json",
            Filter = "JSON Dosyası (*.json)|*.json",
            Title = "Müşteri AtoRemoteSupport.exe yanına server.json kaydet"
        };
        if (sfd.ShowDialog(this) == DialogResult.OK)
        {
            var payload = new Dictionary<string, string>
            {
                ["ServerUrl"] = url
            };
            if (!string.IsNullOrWhiteSpace(updateUrl))
                payload["UpdateManifestUrl"] = updateUrl;

            string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(sfd.FileName, json);
            MessageBox.Show(this, $"Kaydedildi: {sfd.FileName}\n\nBu dosyayı AtoRemoteSupport.exe ile aynı klasöre koyduğunuzda müşteri otomatik bu adrese bağlanır.", "Bilgi", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private async Task ConnectManualAsync()
    {
        await ConnectAndOpenViewerAsync(_txtTargetId.Text, _txtTargetPwd.Text, ConnectMode.Password);
    }

    private async Task ConnectSelectedSavedAsync()
    {
        if (_lvSaved.SelectedItems.Count == 0) return;
        if (_lvSaved.SelectedItems[0].Tag is SavedHostEntry host)
        {
            _txtTargetId.Text = AuthCrypto.FormatDeviceId(host.DeviceId);
            _txtTargetPwd.Text = host.GetPassword();
            _txtAlias.Text = host.Alias;
            await ConnectAndOpenViewerAsync(host.DeviceId, host.GetPassword(), ConnectMode.Password);
        }
    }

    private async Task ConnectSelectedServiceCallAsync()
    {
        if (_lvCalls.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "Lütfen listeden bir servis çağrısı seçin.", "Bilgi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_lvCalls.SelectedItems[0].Tag is ServiceCallEntry call)
        {
            await ConnectAndOpenViewerAsync(call.DeviceId, string.Empty, ConnectMode.DirectServiceCall);
        }
    }

    private async Task ConnectAndOpenViewerAsync(string deviceId, string password, ConnectMode mode)
    {
        _btnConnect.Enabled = false;
        try
        {
            var (ok, msg, session) = await _client.ConnectAsync(deviceId, password, mode);
            if (!ok || session is null)
            {
                MessageBox.Show(this, msg, "Bağlantı Başarısız", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var viewer = new RemoteViewerForm(session);
            viewer.Show();
        }
        finally
        {
            _btnConnect.Enabled = true;
        }
    }

    private void SaveCurrentHost()
    {
        string cleanId = AuthCrypto.NormalizeDeviceId(_txtTargetId.Text);
        if (cleanId.Length != 9)
        {
            MessageBox.Show(this, "Geçerli 9 haneli Cihaz ID girin.", "Uyarı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var existing = _config.SavedHosts.FirstOrDefault(h => h.DeviceId == cleanId);
        if (existing is null)
        {
            existing = new SavedHostEntry { DeviceId = cleanId };
            _config.SavedHosts.Add(existing);
        }
        existing.Alias = string.IsNullOrWhiteSpace(_txtAlias.Text) ? AuthCrypto.FormatDeviceId(cleanId) : _txtAlias.Text.Trim();
        existing.SetPassword(_txtTargetPwd.Text);
        _config.Save();
        RefreshSavedHosts();
    }

    private void DeleteSelectedSavedHost()
    {
        if (_lvSaved.SelectedItems.Count == 0) return;
        if (_lvSaved.SelectedItems[0].Tag is SavedHostEntry host)
        {
            _config.SavedHosts.Remove(host);
            _config.Save();
            RefreshSavedHosts();
        }
    }

    private void RefreshSavedHosts()
    {
        _lvSaved.BeginUpdate();
        _lvSaved.Items.Clear();
        foreach (var h in _config.SavedHosts)
        {
            var item = new ListViewItem(h.Alias) { Tag = h };
            item.SubItems.Add(AuthCrypto.FormatDeviceId(h.DeviceId));
            _lvSaved.Items.Add(item);
        }
        _lvSaved.EndUpdate();
    }

    private void UpdateStatusBar(string statusMsg, bool ok)
    {
        string relayStats = _embeddedRelay is { IsRunning: true }
            ? $" | Bağlı Cihaz: {_embeddedRelay.ActiveHostCount} | Çağrı: {_embeddedRelay.ActiveCallCount} | Oturum: {_embeddedRelay.ActiveSessionCount}"
            : "";
        _lblRelayStatus.Text = $"{statusMsg}{relayStats}";
        _lblRelayStatus.ForeColor = ok ? Color.FromArgb(95, 220, 145) : Color.Orange;
    }

    public void BringToFrontSafely()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            TopMost = true;
            TopMost = false;
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!_startupUpdateChecked && !string.IsNullOrWhiteSpace(_config.UpdateManifestUrl))
        {
            _startupUpdateChecked = true;
            _ = CheckForUpdatesAsync(interactive: false);
        }
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_updateCheckInProgress || IsDisposed)
            return;

        string manifestUrl = _txtUpdateManifestUrl.Text.Trim();
        if (interactive)
        {
            _config.UpdateManifestUrl = manifestUrl;
            _config.Save();
        }
        else
        {
            manifestUrl = _config.UpdateManifestUrl.Trim();
        }

        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            if (interactive)
                MessageBox.Show(this, "Lütfen geçerli bir Güncelleme Manifest URL'si girin.", "Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _updateCheckInProgress = true;
        if (interactive)
        {
            _btnCheckUpdate.Enabled = false;
            _btnCheckUpdate.Text = "Denetleniyor...";
        }

        try
        {
            string currentVer = GetCurrentVersionString();
            using var updateService = new UpdateService();
            var result = await updateService.CheckForUpdateAsync(manifestUrl, currentVer, isTechnician: true);
            if (IsDisposed)
                return;

            if (result.Error is not null)
            {
                if (interactive)
                    MessageBox.Show(this, $"Güncelleme kontrolü başarısız: {result.Error}", "Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!result.IsUpdateAvailable || result.Artifact is null)
            {
                if (interactive)
                    MessageBox.Show(this, $"Uygulamanız güncel (v{currentVer}).", "Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string notesBlock = string.IsNullOrWhiteSpace(result.Notes) ? string.Empty : $"\n\nSürüm Notları:\n{result.Notes}";
            string prompt = $"Yeni sürüm mevcut: v{result.LatestVersion} (Mevcut: v{currentVer}){notesBlock}\n\nŞimdi indirip güncellemek istiyor musunuz?";
            string caption = result.Mandatory ? "Zorunlu Güncelleme" : "Güncelleme Mevcut";
            if (MessageBox.Show(this, prompt, caption, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                await DownloadAndApplyUpdateAsync(updateService, result.Artifact, manifestUrl);
            }
        }
        catch (Exception ex)
        {
            if (interactive && !IsDisposed)
                MessageBox.Show(this, $"Güncelleme hatası: {ex.Message}", "Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _updateCheckInProgress = false;
            if (interactive && !IsDisposed)
            {
                _btnCheckUpdate.Enabled = true;
                _btnCheckUpdate.Text = "Güncelleme Denetle";
            }
        }
    }

    private async Task DownloadAndApplyUpdateAsync(UpdateService updateService, UpdateArtifact artifact, string manifestUrl)
    {
        using var cts = new CancellationTokenSource();
        using var dlg = new Form
        {
            Text = "Güncelleme İndiriliyor",
            Size = new Size(420, 155),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(24, 27, 34),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f)
        };

        var lbl = new Label
        {
            Text = "Güncelleme indiriliyor ve SHA-256 doğrulanıyor...",
            Location = new Point(16, 16),
            Size = new Size(372, 22)
        };
        var bar = new ProgressBar
        {
            Location = new Point(16, 46),
            Size = new Size(372, 22),
            Minimum = 0,
            Maximum = 100
        };
        var btnCancel = MakeButton("İptal", new Point(308, 80), new Size(80, 28), Color.FromArgb(135, 45, 55));
        btnCancel.Click += (_, _) => cts.Cancel();

        dlg.Controls.Add(lbl);
        dlg.Controls.Add(bar);
        dlg.Controls.Add(btnCancel);
        dlg.FormClosing += (_, _) => cts.Cancel();

        var progress = new Progress<int>(pct =>
        {
            if (!dlg.IsDisposed)
            {
                bar.Value = Math.Clamp(pct, 0, 100);
                lbl.Text = $"Güncelleme indiriliyor... %{pct}";
            }
        });

        dlg.Show(this);
        try
        {
            string stagedPath = await updateService.DownloadAndVerifyAsync(artifact, manifestUrl, progress, cts.Token);
            string targetExe = Environment.ProcessPath ?? Application.ExecutablePath;
            string scriptPath = UpdateService.CreateApplyUpdateScript(stagedPath, targetExe, Environment.ProcessId);
            UpdateService.LaunchUpdaterAndPrepareExit(scriptPath);
            dlg.Close();
            Close();
        }
        catch (OperationCanceledException)
        {
            if (!dlg.IsDisposed) dlg.Close();
        }
        catch (Exception ex)
        {
            if (!dlg.IsDisposed) dlg.Close();
            if (!IsDisposed)
                MessageBox.Show(this, $"Güncelleme indirilemedi veya doğrulanamadı: {ex.Message}", "Güncelleme Hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string GetCurrentVersionString()
    {
        var infoVer = typeof(TechnicianMainForm).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIdx = infoVer.IndexOf('+');
            return plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
        }

        Version? ver = typeof(TechnicianMainForm).Assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.1.0";
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        _tunnel.Dispose();
        await _client.DisposeAsync();
        if (_embeddedRelay is not null)
            await _embeddedRelay.DisposeAsync();
        base.OnFormClosing(e);
    }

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
