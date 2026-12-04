using System.Diagnostics;
using System.Drawing;
using HizliBaglan.Core.Packaging;
using HizliBaglan.Technician.Config;

namespace HizliBaglan.Technician.UI;

public sealed class CustomerPackageDialog : Form
{
    private readonly TechConfig _config;

    private readonly TextBox _txtServerUrl = new();
    private readonly TextBox _txtUpdateManifestUrl = new();
    private readonly TextBox _txtTemplatePath = new();
    private Button _btnBrowse = null!;
    private readonly RadioButton _rbSingleExe = new();
    private readonly RadioButton _rbZipPackage = new();
    private readonly Label _lblStatus = new();
    private Button _btnCreate = null!;
    private Button _btnClose = null!;

    public CustomerPackageDialog(TechConfig config, string initialServerUrl, string initialUpdateManifestUrl)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));

        Text = "Müşteri QuickSupport Paketi Oluştur";
        Size = new Size(560, 415);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(22, 25, 32);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi(initialServerUrl, initialUpdateManifestUrl);
    }

    private void BuildUi(string initialServerUrl, string initialUpdateManifestUrl)
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 9,
            Padding = new Padding(18, 14, 18, 14),
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 0: ServerUrl label
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 1: ServerUrl box
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 2: UpdateUrl label
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 3: UpdateUrl box
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 4: Template label
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 5: Template path + Browse
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 6: Format label + group
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // 7: Status label
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 8: Action buttons

        root.Controls.Add(MakeFieldLabel("Sunucu Adresi (ws:// veya wss://):"), 0, 0);

        _txtServerUrl.Dock = DockStyle.Fill;
        _txtServerUrl.BackColor = Color.FromArgb(20, 23, 29);
        _txtServerUrl.ForeColor = Color.FromArgb(110, 215, 255);
        _txtServerUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtServerUrl.PlaceholderText = "wss://remote.atocam.app/ws";
        _txtServerUrl.Text = initialServerUrl?.Trim() ?? string.Empty;
        _txtServerUrl.Margin = new Padding(0, 0, 0, 10);
        root.Controls.Add(_txtServerUrl, 0, 1);

        root.Controls.Add(MakeFieldLabel("Güncelleme Manifest URL (İsteğe Bağlı):"), 0, 2);

        _txtUpdateManifestUrl.Dock = DockStyle.Fill;
        _txtUpdateManifestUrl.BackColor = Color.FromArgb(20, 23, 29);
        _txtUpdateManifestUrl.ForeColor = Color.White;
        _txtUpdateManifestUrl.BorderStyle = BorderStyle.FixedSingle;
        _txtUpdateManifestUrl.PlaceholderText = "https://.../update/manifest.json";
        _txtUpdateManifestUrl.Text = !string.IsNullOrWhiteSpace(initialUpdateManifestUrl)
            ? initialUpdateManifestUrl.Trim()
            : _config.UpdateManifestUrl.Trim();
        _txtUpdateManifestUrl.Margin = new Padding(0, 0, 0, 10);
        root.Controls.Add(_txtUpdateManifestUrl, 0, 3);

        root.Controls.Add(MakeFieldLabel("Şablon AtoRemoteSupport.exe Yolu:"), 0, 4);

        var templateRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = Color.Transparent
        };
        templateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        templateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        templateRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _txtTemplatePath.Dock = DockStyle.Fill;
        _txtTemplatePath.BackColor = Color.FromArgb(20, 23, 29);
        _txtTemplatePath.ForeColor = Color.White;
        _txtTemplatePath.BorderStyle = BorderStyle.FixedSingle;
        _txtTemplatePath.PlaceholderText = "AtoRemoteSupport.exe şablon dosyasını seçin...";
        _txtTemplatePath.Text = DetectInitialTemplatePath();
        _txtTemplatePath.Margin = new Padding(0, 1, 8, 1);
        templateRow.Controls.Add(_txtTemplatePath, 0, 0);

        _btnBrowse = MakeButton("Gözat...", new Size(88, 26), Color.FromArgb(52, 62, 80));
        _btnBrowse.Margin = Padding.Empty;
        _btnBrowse.Click += (_, _) => BrowseTemplateExe();
        templateRow.Controls.Add(_btnBrowse, 1, 0);
        root.Controls.Add(templateRow, 0, 5);

        var formatBox = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 2, 0, 8),
            BackColor = Color.FromArgb(30, 35, 44)
        };
        formatBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        formatBox.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        formatBox.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        formatBox.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblFormat = new Label
        {
            Text = "Paket Formatı",
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(95, 195, 255),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6)
        };
        formatBox.Controls.Add(lblFormat, 0, 0);

        _rbSingleExe.Text = "Tek Dosya QuickSupport (.exe) — Önerilen (Kurulumsuz + yerleşik Servis)";
        _rbSingleExe.Checked = true;
        _rbSingleExe.AutoSize = true;
        _rbSingleExe.MaximumSize = new Size(480, 0);
        _rbSingleExe.Font = new Font("Segoe UI", 9f);
        _rbSingleExe.ForeColor = Color.White;
        _rbSingleExe.Margin = new Padding(2, 0, 0, 4);
        formatBox.Controls.Add(_rbSingleExe, 0, 1);

        _rbZipPackage.Text = "ZIP Paketi (.zip) — (AtoRemoteSupport.exe + server.json + KULLANIM.txt)";
        _rbZipPackage.AutoSize = true;
        _rbZipPackage.MaximumSize = new Size(480, 0);
        _rbZipPackage.Font = new Font("Segoe UI", 9f);
        _rbZipPackage.ForeColor = Color.FromArgb(215, 222, 235);
        _rbZipPackage.Margin = new Padding(2, 0, 0, 0);
        formatBox.Controls.Add(_rbZipPackage, 0, 2);

        root.Controls.Add(formatBox, 0, 6);

        _lblStatus.Text = "Hazır. Müşteriye gönderilecek özelleştirilmiş paketi oluşturabilirsiniz.";
        _lblStatus.ForeColor = Color.FromArgb(165, 175, 195);
        _lblStatus.Font = new Font("Segoe UI", 9f);
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Margin = new Padding(0, 0, 0, 8);
        root.Controls.Add(_lblStatus, 0, 7);

        var buttonRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };

        _btnClose = MakeButton("Kapat", new Size(88, 30), Color.FromArgb(52, 62, 80));
        _btnClose.Margin = Padding.Empty;
        _btnClose.Click += (_, _) => Close();
        buttonRow.Controls.Add(_btnClose);

        _btnCreate = MakeButton("Paketi Oluştur...", new Size(148, 30), Color.FromArgb(24, 145, 130));
        _btnCreate.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnCreate.Margin = new Padding(0, 0, 8, 0);
        _btnCreate.Click += async (_, _) => await CreatePackageAsync();
        buttonRow.Controls.Add(_btnCreate);

        root.Controls.Add(buttonRow, 0, 8);

        Controls.Add(root);
        AcceptButton = _btnCreate;
        CancelButton = _btnClose;
    }

    private string DetectInitialTemplatePath()
    {
        if (!string.IsNullOrWhiteSpace(_config.ClientTemplateExePath) && File.Exists(_config.ClientTemplateExePath))
            return _config.ClientTemplateExePath;

        string baseDir = AppContext.BaseDirectory;
        string[] directCandidates =
        [
            Path.Combine(baseDir, "template", "AtoRemoteSupport.exe"),
            Path.Combine(baseDir, "AtoRemoteSupport.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "client", "AtoRemoteSupport.exe"))
        ];

        foreach (string candidate in directCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        // Dev fallback when running from src/HizliBaglan.Technician/bin/...
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string[] devCandidates =
            [
                Path.Combine(dir.FullName, "publish", "client", "AtoRemoteSupport.exe"),
                Path.Combine(dir.FullName, "src", "HizliBaglan.Client", "bin", "Release", "net8.0-windows", "win-x64", "publish", "AtoRemoteSupport.exe"),
                Path.Combine(dir.FullName, "src", "HizliBaglan.Client", "bin", "Release", "net8.0-windows", "win-x64", "AtoRemoteSupport.exe"),
                Path.Combine(dir.FullName, "src", "HizliBaglan.Client", "bin", "Debug", "net8.0-windows", "AtoRemoteSupport.exe")
            ];

            foreach (string candidate in devCandidates)
            {
                if (File.Exists(candidate))
                    return candidate;
            }

            dir = dir.Parent;
        }

        return string.Empty;
    }

    private void BrowseTemplateExe()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Şablon AtoRemoteSupport.exe Seç",
            Filter = "AtoRemoteSupport.exe|AtoRemoteSupport.exe|Çalıştırılabilir Dosya (*.exe)|*.exe",
            CheckFileExists = true
        };

        string current = _txtTemplatePath.Text.Trim();
        if (!string.IsNullOrWhiteSpace(current))
        {
            string? dir = Path.GetDirectoryName(current);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                ofd.InitialDirectory = dir;
            if (File.Exists(current))
                ofd.FileName = Path.GetFileName(current);
        }

        if (ofd.ShowDialog(this) == DialogResult.OK)
            _txtTemplatePath.Text = ofd.FileName;
    }

    private async Task CreatePackageAsync()
    {
        string serverUrl = _txtServerUrl.Text.Trim();
        string updateUrl = _txtUpdateManifestUrl.Text.Trim();
        string templatePath = _txtTemplatePath.Text.Trim();

        if (!serverUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) &&
            !serverUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                this,
                "Sunucu adresi ws:// veya wss:// ile başlamalıdır.",
                "Geçersiz Sunucu Adresi",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            _txtServerUrl.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
        {
            MessageBox.Show(
                this,
                "Şablon AtoRemoteSupport.exe dosyası bulunamadı. Lütfen 'Gözat...' butonu ile geçerli bir dosya seçin.",
                "Şablon Bulunamadı",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            _btnBrowse.Focus();
            return;
        }

        bool singleExe = _rbSingleExe.Checked;
        using var sfd = new SaveFileDialog
        {
            FileName = singleExe ? "AtoRemoteSupport-Musteri.exe" : "AtoRemoteSupport-Musteri.zip",
            Filter = singleExe ? "Uygulama (*.exe)|*.exe" : "ZIP Arşivi (*.zip)|*.zip",
            DefaultExt = singleExe ? "exe" : "zip",
            Title = singleExe ? "Müşteri QuickSupport (.exe) Kaydet" : "Müşteri QuickSupport ZIP Paketi Kaydet"
        };

        if (sfd.ShowDialog(this) != DialogResult.OK)
            return;

        string outPath = sfd.FileName;
        var clientConfig = new EmbeddedClientConfig
        {
            ServerUrl = serverUrl,
            UpdateManifestUrl = string.IsNullOrWhiteSpace(updateUrl) ? null : updateUrl
        };

        SetBusy(true, "Paket oluşturuluyor...");
        try
        {
            await Task.Run(() =>
            {
                if (singleExe)
                    EmbeddedConfigTrailer.StampExecutable(templatePath, outPath, clientConfig);
                else
                    EmbeddedConfigTrailer.CreateCustomerZipPackage(templatePath, outPath, clientConfig);
            });

            if (IsDisposed)
                return;

            _config.ClientTemplateExePath = templatePath;
            _config.Save();

            double sizeMb = new FileInfo(outPath).Length / (1024.0 * 1024.0);
            _lblStatus.ForeColor = Color.FromArgb(95, 220, 145);
            _lblStatus.Text = $"Paket hazır ({sizeMb:F2} MB): {Path.GetFileName(outPath)}";

            if (MessageBox.Show(
                    this,
                    $"Müşteri paketi oluşturuldu ({sizeMb:F2} MB):\n{outPath}\n\nKlasörde Göster?",
                    "Paket Oluşturuldu",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information) == DialogResult.Yes)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{outPath}\"")
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed)
                return;

            _lblStatus.ForeColor = Color.FromArgb(245, 110, 110);
            _lblStatus.Text = $"Hata: {ex.Message}";
            MessageBox.Show(this, $"Paket oluşturulamadı:\n{ex.Message}", "Paketleme Hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!IsDisposed)
                SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? statusText = null)
    {
        _btnCreate.Enabled = !busy;
        _btnClose.Enabled = !busy;
        _btnBrowse.Enabled = !busy;
        _rbSingleExe.Enabled = !busy;
        _rbZipPackage.Enabled = !busy;
        UseWaitCursor = busy;

        if (statusText is not null)
        {
            _lblStatus.ForeColor = Color.FromArgb(110, 215, 255);
            _lblStatus.Text = statusText;
        }
    }

    private static Label MakeFieldLabel(string text) => new()
    {
        Text = text,
        ForeColor = Color.FromArgb(175, 185, 205),
        AutoSize = true,
        Margin = new Padding(0, 0, 0, 4)
    };

    private static Button MakeButton(string text, Size size, Color back)
    {
        var btn = new Button
        {
            Text = text,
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
