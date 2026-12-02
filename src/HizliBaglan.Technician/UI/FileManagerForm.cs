using System.Drawing;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Technician.Services;

namespace HizliBaglan.Technician.UI;

public sealed class FileManagerForm : Form
{
    private readonly RemoteSession _session;
    private readonly TextBox _txtPath = new();
    private readonly ListView _listView = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _lblStatus = new();
    private string _currentPath = string.Empty;

    public FileManagerForm(RemoteSession session)
    {
        _session = session;
        Text = $"Dosya Yöneticisi — {session.HostMachineName}";
        Size = new Size(760, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi();
        _session.TransferProgress += OnTransferProgress;
        _session.DirectDownloadCompleted += OnDirectDownloadCompleted;
        Load += async (_, _) => await NavigateAsync(string.Empty);
    }

    private void BuildUi()
    {
        var topPanel = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(10, 8, 10, 8), BackColor = Color.FromArgb(34, 39, 49) };

        var btnHome = MakeBtn("Kök", 60);
        btnHome.Dock = DockStyle.Left;
        btnHome.Click += async (_, _) => await NavigateAsync(string.Empty);

        var btnUp = MakeBtn("Yukarı", 70);
        btnUp.Dock = DockStyle.Left;
        btnUp.Click += async (_, _) => await NavigateUpAsync();

        var btnRefresh = MakeBtn("Yenile", 75);
        btnRefresh.Dock = DockStyle.Right;
        btnRefresh.Click += async (_, _) => await NavigateAsync(_currentPath);

        var btnUpload = MakeBtn("Dosya Gönder", 115, Color.FromArgb(46, 115, 220));
        btnUpload.Dock = DockStyle.Right;
        btnUpload.Click += (_, _) => UploadFiles();

        var btnDownload = MakeBtn("Seçileni İndir", 115, Color.FromArgb(30, 145, 90));
        btnDownload.Dock = DockStyle.Right;
        btnDownload.Click += (_, _) => DownloadSelected();

        _txtPath.Dock = DockStyle.Fill;
        _txtPath.BackColor = Color.FromArgb(24, 27, 34);
        _txtPath.ForeColor = Color.White;
        _txtPath.BorderStyle = BorderStyle.FixedSingle;
        _txtPath.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await NavigateAsync(_txtPath.Text.Trim());
            }
        };

        topPanel.Controls.Add(_txtPath);
        topPanel.Controls.Add(btnUp);
        topPanel.Controls.Add(btnHome);
        topPanel.Controls.Add(btnRefresh);
        topPanel.Controls.Add(btnUpload);
        topPanel.Controls.Add(btnDownload);
        Controls.Add(topPanel);

        _listView.Dock = DockStyle.Fill;
        _listView.View = View.Details;
        _listView.FullRowSelect = true;
        _listView.BackColor = Color.FromArgb(20, 23, 29);
        _listView.ForeColor = Color.White;
        _listView.BorderStyle = BorderStyle.None;
        _listView.Columns.Add("Ad", 360);
        _listView.Columns.Add("Tür", 90);
        _listView.Columns.Add("Boyut", 110);
        _listView.Columns.Add("Değiştirilme", 150);
        _listView.DoubleClick += async (_, _) =>
        {
            if (_listView.SelectedItems.Count == 0) return;
            if (_listView.SelectedItems[0].Tag is RemoteDirEntry entry && entry.IsDirectory)
                await NavigateAsync(entry.FullPath);
        };
        Controls.Add(_listView);
        _listView.BringToFront();

        var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(10, 6, 10, 6), BackColor = Color.FromArgb(34, 39, 49) };
        _progress.Dock = DockStyle.Right;
        _progress.Width = 220;
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.Text = "Hazır";
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        bottomPanel.Controls.Add(_lblStatus);
        bottomPanel.Controls.Add(_progress);
        Controls.Add(bottomPanel);
    }

    private async Task NavigateAsync(string path)
    {
        _lblStatus.Text = "Yükleniyor...";
        var (ok, curPath, err, entries) = await _session.RequestDirListAsync(path);
        if (IsDisposed) return;

        if (!ok)
        {
            _lblStatus.Text = $"Hata: {err}";
            return;
        }

        _currentPath = curPath;
        _txtPath.Text = curPath;
        _listView.BeginUpdate();
        _listView.Items.Clear();
        foreach (var e in entries)
        {
            var item = new ListViewItem(e.Name) { Tag = e };
            item.SubItems.Add(e.IsDirectory ? "Klasör" : "Dosya");
            item.SubItems.Add(e.IsDirectory ? "" : FormatSize(e.Size));
            item.SubItems.Add(e.ModifiedUnixMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(e.ModifiedUnixMs).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                : "");
            _listView.Items.Add(item);
        }
        _listView.EndUpdate();
        _lblStatus.Text = $"{entries.Count} öğe";
    }

    private async Task NavigateUpAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentPath)) return;
        string? parent = Path.GetDirectoryName(_currentPath.TrimEnd('\\', '/'));
        await NavigateAsync(parent ?? string.Empty);
    }

    private void UploadFiles()
    {
        if (string.IsNullOrWhiteSpace(_currentPath))
        {
            MessageBox.Show(this, "Lütfen önce hedef klasöre girin.", "Dosya Yöneticisi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var ofd = new OpenFileDialog { Multiselect = true, Title = "Uzak bilgisayara gönderilecek dosyaları seçin" };
        if (ofd.ShowDialog(this) == DialogResult.OK && ofd.FileNames.Length > 0)
        {
            _session.UploadPaths(ofd.FileNames, triggerPaste: false, targetRemoteFolder: _currentPath);
        }
    }

    private void DownloadSelected()
    {
        if (_listView.SelectedItems.Count == 0) return;
        if (_listView.SelectedItems[0].Tag is not RemoteDirEntry entry) return;

        using var fbd = new FolderBrowserDialog { Description = "İndirilecek yerel klasörü seçin" };
        if (fbd.ShowDialog(this) == DialogResult.OK)
        {
            _session.RequestDirectDownload(entry.FullPath, fbd.SelectedPath);
            _lblStatus.Text = $"İndiriliyor: {entry.Name}";
        }
    }

    private void OnTransferProgress(uint batchId, long done, long total, string fileName)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            int pct = total > 0 ? (int)Math.Clamp((done * 100) / total, 0, 100) : 100;
            _progress.Value = pct;
            _lblStatus.Text = pct >= 100 ? "Transfer tamamlandı." : $"Aktarılıyor ({pct}%): {fileName}";
        });
    }

    private void OnDirectDownloadCompleted(string localPath)
    {
        if (IsDisposed) return;
        BeginInvoke(async () =>
        {
            _lblStatus.Text = $"İndirildi: {localPath}";
            await Task.CompletedTask;
        });
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _session.TransferProgress -= OnTransferProgress;
        _session.DirectDownloadCompleted -= OnDirectDownloadCompleted;
        base.OnFormClosed(e);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    private static Button MakeBtn(string text, int width, Color? back = null)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            FlatStyle = FlatStyle.Flat,
            BackColor = back ?? Color.FromArgb(52, 62, 80),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }
}
