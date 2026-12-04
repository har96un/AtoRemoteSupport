using System.Drawing;
using HizliBaglan.Client.Config;
using HizliBaglan.Core.Updates;

namespace HizliBaglan.Client.UI;

public sealed class UpdateDialog : Form
{
    private readonly ClientConfig _config;
    private readonly string _currentVersion;
    private readonly Action _exitAppCallback;
    private readonly bool _autoStartUpdate;

    private readonly TextBox _txtManifestUrl = new();
    private readonly Button _btnSaveUrl = new();
    private readonly Button _btnCheck = new();
    private readonly Label _lblStatus = new();
    private readonly TextBox _txtNotes = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _btnUpdateNow = new();
    private readonly Button _btnClose = new();

    private UpdateCheckResult? _lastResult;
    private CancellationTokenSource? _cts;
    private bool _isBusy;

    public UpdateDialog(
        ClientConfig config,
        string currentVersion,
        Action exitAppCallback,
        UpdateCheckResult? initialResult = null,
        bool autoStartUpdate = false)
    {
        _config = config;
        _currentVersion = currentVersion;
        _exitAppCallback = exitAppCallback;
        _lastResult = initialResult;
        _autoStartUpdate = autoStartUpdate;

        Text = "AtoRemoteSupport — Güncelleme";
        ClientSize = new Size(460, 355);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi();

        if (_lastResult is not null)
            ApplyCheckResult(_lastResult);
    }

    private void BuildUi()
    {
        int pad = 16;
        int w = ClientSize.Width - pad * 2;
        int y = 14;

        var lblVer = new Label
        {
            Text = $"Mevcut Sürüm: v{_currentVersion}",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(90, 195, 255),
            Location = new Point(pad, y),
            AutoSize = true
        };
        Controls.Add(lblVer);
        y += 28;

        var lblUrl = new Label
        {
            Text = "Güncelleme Bildirim URL (manifest.json):",
            ForeColor = Color.FromArgb(185, 195, 210),
            Location = new Point(pad, y),
            AutoSize = true
        };
        Controls.Add(lblUrl);
        y += 22;

        _txtManifestUrl.Text = _config.UpdateManifestUrl;
        _txtManifestUrl.PlaceholderText = "https://.../update/manifest.json";
        _txtManifestUrl.BackColor = Color.FromArgb(32, 36, 46);
        _txtManifestUrl.ForeColor = Color.White;
        _txtManifestUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtManifestUrl.Location = new Point(pad, y);
        _txtManifestUrl.Size = new Size(w - 166, 26);
        Controls.Add(_txtManifestUrl);

        _btnSaveUrl.Text = "Kaydet";
        _btnSaveUrl.Location = new Point(pad + w - 158, y);
        _btnSaveUrl.Size = new Size(74, 26);
        StyleButton(_btnSaveUrl, Color.FromArgb(52, 62, 80));
        _btnSaveUrl.Click += (_, _) => SaveUrl();
        Controls.Add(_btnSaveUrl);

        _btnCheck.Text = "Denetle";
        _btnCheck.Location = new Point(pad + w - 78, y);
        _btnCheck.Size = new Size(78, 26);
        StyleButton(_btnCheck, Color.FromArgb(46, 115, 220));
        _btnCheck.Click += async (_, _) => await CheckForUpdatesAsync();
        Controls.Add(_btnCheck);

        y += 38;

        _lblStatus.Text = string.IsNullOrWhiteSpace(_config.UpdateManifestUrl)
            ? "Güncelleme denetlemek için bildirim URL'si girin."
            : "Güncelleme denetlemek için \"Denetle\" butonuna tıklayın.";
        _lblStatus.ForeColor = Color.FromArgb(200, 210, 225);
        _lblStatus.Location = new Point(pad, y);
        _lblStatus.Size = new Size(w, 22);
        Controls.Add(_lblStatus);
        y += 26;

        _txtNotes.Multiline = true;
        _txtNotes.ReadOnly = true;
        _txtNotes.ScrollBars = ScrollBars.Vertical;
        _txtNotes.BackColor = Color.FromArgb(32, 36, 46);
        _txtNotes.ForeColor = Color.FromArgb(225, 232, 242);
        _txtNotes.BorderStyle = BorderStyle.FixedSingle;
        _txtNotes.Location = new Point(pad, y);
        _txtNotes.Size = new Size(w, 125);
        Controls.Add(_txtNotes);
        y += 135;

        _progressBar.Location = new Point(pad, y);
        _progressBar.Size = new Size(w, 18);
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 100;
        _progressBar.Visible = false;
        Controls.Add(_progressBar);
        y += 28;

        _btnUpdateNow.Text = "Şimdi Güncelle";
        _btnUpdateNow.Location = new Point(pad, y);
        _btnUpdateNow.Size = new Size(150, 34);
        StyleButton(_btnUpdateNow, Color.FromArgb(30, 145, 90));
        _btnUpdateNow.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnUpdateNow.Enabled = false;
        _btnUpdateNow.Click += async (_, _) => await DownloadAndApplyUpdateAsync();
        Controls.Add(_btnUpdateNow);

        _btnClose.Text = "Kapat";
        _btnClose.Location = new Point(pad + w - 96, y);
        _btnClose.Size = new Size(96, 34);
        StyleButton(_btnClose, Color.FromArgb(52, 62, 80));
        _btnClose.Click += (_, _) => Close();
        Controls.Add(_btnClose);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_autoStartUpdate && _lastResult is { IsUpdateAvailable: true, Artifact: not null })
        {
            await DownloadAndApplyUpdateAsync();
        }
    }

    private string SaveUrl()
    {
        string url = _txtManifestUrl.Text.Trim();
        _config.UpdateManifestUrl = url;
        _config.Save();
        _lblStatus.Text = "Güncelleme URL kaydedildi.";
        _lblStatus.ForeColor = Color.FromArgb(115, 225, 155);
        return url;
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_isBusy) return;

        string url = SaveUrl();
        if (string.IsNullOrWhiteSpace(url))
        {
            _lblStatus.Text = "Lütfen geçerli bir güncelleme manifest URL'si girin.";
            _lblStatus.ForeColor = Color.FromArgb(255, 190, 90);
            return;
        }

        SetBusy(true, "Güncellemeler denetleniyor...");
        _cts = new CancellationTokenSource();

        try
        {
            using var svc = new UpdateService();
            var result = await svc.CheckForUpdateAsync(url, _currentVersion, isTechnician: false, _cts.Token);
            if (IsDisposed) return;

            _lastResult = result;
            ApplyCheckResult(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _lblStatus.Text = $"Hata: {ex.Message}";
                _lblStatus.ForeColor = Color.FromArgb(245, 110, 110);
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            if (!IsDisposed)
                SetBusy(false);
        }
    }

    private void ApplyCheckResult(UpdateCheckResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _lblStatus.Text = $"Denetim başarısız: {result.Error}";
            _lblStatus.ForeColor = Color.FromArgb(245, 110, 110);
            _txtNotes.Text = string.Empty;
            _btnUpdateNow.Enabled = false;
            return;
        }

        if (result.IsUpdateAvailable && result.Artifact is not null)
        {
            _lblStatus.Text = $"Yeni sürüm hazır: v{result.LatestVersion}";
            _lblStatus.ForeColor = Color.FromArgb(115, 225, 155);
            _txtNotes.Text = string.IsNullOrWhiteSpace(result.Notes)
                ? $"Sürüm v{result.LatestVersion} indirilmeye hazır."
                : result.Notes;
            _btnUpdateNow.Enabled = true;
        }
        else
        {
            _lblStatus.Text = $"Uygulama güncel (v{result.CurrentVersion}).";
            _lblStatus.ForeColor = Color.FromArgb(110, 185, 255);
            _txtNotes.Text = string.IsNullOrWhiteSpace(result.Notes) ? string.Empty : result.Notes;
            _btnUpdateNow.Enabled = false;
        }
    }

    private async Task DownloadAndApplyUpdateAsync()
    {
        if (_isBusy || _lastResult is not { IsUpdateAvailable: true, Artifact: not null })
            return;

        string manifestUrl = _txtManifestUrl.Text.Trim();
        if (string.IsNullOrWhiteSpace(manifestUrl))
            manifestUrl = _config.UpdateManifestUrl.Trim();

        SetBusy(true, "Güncelleme indiriliyor...");
        _progressBar.Value = 0;
        _progressBar.Visible = true;
        _cts = new CancellationTokenSource();

        var progress = new Progress<int>(pct =>
        {
            if (IsDisposed) return;
            _progressBar.Value = Math.Clamp(pct, 0, 100);
            _lblStatus.Text = pct < 100
                ? $"Güncelleme indiriliyor... %{pct}"
                : "SHA-256 doğrulandı, güncelleme başlatılıyor...";
        });

        try
        {
            using var svc = new UpdateService();
            string stagedPath = await svc.DownloadAndVerifyAsync(_lastResult.Artifact, manifestUrl, progress, _cts.Token);

            string? targetExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(targetExe))
                throw new InvalidOperationException("Uygulama yürütülebilir dosya yolu bulunamadı.");

            string scriptPath = UpdateService.CreateApplyUpdateScript(stagedPath, targetExe, Environment.ProcessId);
            UpdateService.LaunchUpdaterAndPrepareExit(scriptPath);

            DialogResult = DialogResult.OK;
            Close();
            _exitAppCallback();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _lblStatus.Text = $"Güncelleme hatası: {ex.Message}";
                _lblStatus.ForeColor = Color.FromArgb(245, 110, 110);
                MessageBox.Show(this, $"Güncelleme uygulanamadı:\n{ex.Message}", "Güncelleme Hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            if (!IsDisposed)
                SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? statusText = null)
    {
        _isBusy = busy;
        _txtManifestUrl.Enabled = !busy;
        _btnSaveUrl.Enabled = !busy;
        _btnCheck.Enabled = !busy;
        _btnUpdateNow.Enabled = !busy && _lastResult is { IsUpdateAvailable: true, Artifact: not null };
        if (statusText is not null)
        {
            _lblStatus.Text = statusText;
            _lblStatus.ForeColor = Color.FromArgb(200, 210, 225);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        base.OnFormClosing(e);
    }

    private static void StyleButton(Button btn, Color back)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = back;
        btn.ForeColor = Color.White;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderSize = 0;
    }
}
