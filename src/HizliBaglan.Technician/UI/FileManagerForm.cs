using System.Drawing;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Technician.Services;

namespace HizliBaglan.Technician.UI;

public sealed class FileManagerForm : Form
{
    private readonly RemoteSession _session;
    private readonly TextBox _txtPath = new();
    private readonly ListView _listView = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _lblStatus = new();
    private Button _btnCancel = null!;
    private string _currentPath = string.Empty;
    private uint _activeBatchId;

    public FileManagerForm(RemoteSession session)
    {
        _session = session;
        Text = $"Dosya Yöneticisi — {session.HostMachineName}";
        Size = new Size(880, 560);
        MinimumSize = new Size(780, 440);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(240, 243, 248);
        Font = new Font("Segoe UI", 9.5f);

        BuildUi();
        _session.TransferProgress += OnTransferProgress;
        _session.DirectDownloadCompleted += OnDirectDownloadCompleted;
        _session.TransferBatchCompleted += OnTransferBatchCompleted;
        Load += async (_, _) => await NavigateAsync(string.Empty);
    }

    private void BuildUi()
    {
        var topPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 90,
            Padding = new Padding(10, 4, 10, 4),
            BackColor = Color.FromArgb(34, 39, 49)
        };

        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        // Row 1: [Kök] [Yukarı] [_txtPath (Fill)] [Yenile]
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        row1.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var btnHome = MakeBtn("Kök", 60);
        btnHome.Height = 28;
        btnHome.Margin = new Padding(0, 6, 6, 0);
        btnHome.Click += async (_, _) => await NavigateAsync(string.Empty);
        row1.Controls.Add(btnHome, 0, 0);

        var btnUp = MakeBtn("Yukarı", 70);
        btnUp.Height = 28;
        btnUp.Margin = new Padding(0, 6, 6, 0);
        btnUp.Click += async (_, _) => await NavigateUpAsync();
        row1.Controls.Add(btnUp, 1, 0);

        _txtPath.Dock = DockStyle.Fill;
        _txtPath.BackColor = Color.FromArgb(24, 27, 34);
        _txtPath.ForeColor = Color.White;
        _txtPath.BorderStyle = BorderStyle.FixedSingle;
        _txtPath.Margin = new Padding(0, 7, 6, 0);
        _txtPath.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await NavigateAsync(_txtPath.Text.Trim());
            }
        };
        row1.Controls.Add(_txtPath, 2, 0);

        var btnRefresh = MakeBtn("Yenile", 75);
        btnRefresh.Height = 28;
        btnRefresh.Margin = new Padding(0, 6, 0, 0);
        btnRefresh.Click += async (_, _) => await NavigateAsync(_currentPath);
        row1.Controls.Add(btnRefresh, 3, 0);

        headerLayout.Controls.Add(row1, 0, 0);

        // Row 2: [Dosya Gönder] [Klasör Gönder] [Seçilenleri İndir] + muted hint
        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var btnUpload = MakeBtn("Dosya Gönder", 115, Color.FromArgb(46, 115, 220));
        btnUpload.Height = 28;
        btnUpload.Margin = new Padding(0, 4, 6, 0);
        btnUpload.Click += (_, _) => UploadFiles();
        row2.Controls.Add(btnUpload, 0, 0);

        var btnUploadFolder = MakeBtn("Klasör Gönder", 120, Color.FromArgb(46, 115, 220));
        btnUploadFolder.Height = 28;
        btnUploadFolder.Margin = new Padding(0, 4, 6, 0);
        btnUploadFolder.Click += (_, _) => UploadFolder();
        row2.Controls.Add(btnUploadFolder, 1, 0);

        var btnDownload = MakeBtn("Seçilenleri İndir", 130, Color.FromArgb(30, 145, 90));
        btnDownload.Height = 28;
        btnDownload.Margin = new Padding(0, 4, 6, 0);
        btnDownload.Click += (_, _) => DownloadSelected();
        row2.Controls.Add(btnDownload, 2, 0);

        var lblDragHint = new Label
        {
            Text = "Dosya/klasör sürükleyip bırakabilirsiniz",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(145, 155, 175),
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true,
            Margin = new Padding(8, 2, 0, 0)
        };
        row2.Controls.Add(lblDragHint, 3, 0);

        headerLayout.Controls.Add(row2, 0, 1);
        topPanel.Controls.Add(headerLayout);
        Controls.Add(topPanel);

        _listView.Dock = DockStyle.Fill;
        _listView.View = View.Details;
        _listView.FullRowSelect = true;
        _listView.MultiSelect = true;
        _listView.AllowDrop = true;
        _listView.BackColor = Color.FromArgb(20, 23, 29);
        _listView.ForeColor = Color.White;
        _listView.BorderStyle = BorderStyle.None;
        _listView.Columns.Add("Ad", 380);
        _listView.Columns.Add("Tür", 90);
        _listView.Columns.Add("Boyut", 110);
        _listView.Columns.Add("Değiştirilme", 160);
        _listView.DoubleClick += async (_, _) =>
        {
            if (_listView.SelectedItems.Count == 0) return;
            if (_listView.SelectedItems[0].Tag is RemoteDirEntry entry && entry.IsDirectory)
                await NavigateAsync(entry.FullPath);
        };
        _listView.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
        };
        _listView.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
                return;
            if (string.IsNullOrWhiteSpace(_currentPath))
            {
                MessageBox.Show(this, "Lütfen önce hedef klasöre girin.", "Dosya Yöneticisi", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            StartUpload(files);
        };
        Controls.Add(_listView);

        var bottomPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 38,
            Padding = new Padding(10, 5, 10, 5),
            BackColor = Color.FromArgb(34, 39, 49)
        };

        var bottomLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        bottomLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.Text = "Hazır";
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.AutoEllipsis = true;
        bottomLayout.Controls.Add(_lblStatus, 0, 0);

        _btnCancel = MakeBtn("İptal", 72, Color.FromArgb(180, 45, 55));
        _btnCancel.Height = 26;
        _btnCancel.Margin = new Padding(6, 1, 6, 1);
        _btnCancel.Visible = false;
        _btnCancel.Click += (_, _) =>
        {
            if (_activeBatchId != 0)
                _session.CancelTransfers(_activeBatchId);
        };
        bottomLayout.Controls.Add(_btnCancel, 1, 0);

        _progress.Dock = DockStyle.Fill;
        _progress.Margin = new Padding(4, 2, 0, 2);
        bottomLayout.Controls.Add(_progress, 2, 0);

        bottomPanel.Controls.Add(bottomLayout);
        Controls.Add(bottomPanel);
        _listView.BringToFront();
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
            StartUpload(ofd.FileNames);
        }
    }

    private void UploadFolder()
    {
        if (string.IsNullOrWhiteSpace(_currentPath))
        {
            MessageBox.Show(this, "Lütfen önce hedef klasöre girin.", "Dosya Yöneticisi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var fbd = new FolderBrowserDialog { Description = "Uzak bilgisayara gönderilecek klasörü seçin" };
        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            StartUpload([fbd.SelectedPath]);
        }
    }

    private void StartUpload(string[] paths)
    {
        _progress.Value = 0;
        uint batchId = _session.UploadPaths(paths, triggerPaste: false, targetRemoteFolder: _currentPath);
        if (batchId != 0)
        {
            _activeBatchId = batchId;
            _btnCancel.Visible = true;
            _lblStatus.Text = "Yükleme başlatılıyor...";
        }
    }

    private void DownloadSelected()
    {
        if (_listView.SelectedItems.Count == 0) return;

        var paths = _listView.SelectedItems
            .Cast<ListViewItem>()
            .Select(item => item.Tag as RemoteDirEntry)
            .Where(entry => entry is not null)
            .Select(entry => entry!.FullPath)
            .ToList();

        if (paths.Count == 0) return;

        using var fbd = new FolderBrowserDialog { Description = "İndirilecek yerel klasörü seçin" };
        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            _progress.Value = 0;
            _activeBatchId = _session.RequestDirectDownloads(paths, fbd.SelectedPath);
            _btnCancel.Visible = _activeBatchId != 0;
            _lblStatus.Text = paths.Count == 1
                ? $"İndiriliyor: {Path.GetFileName(paths[0])}"
                : $"İndiriliyor: {paths.Count} öğe";
        }
    }

    private void OnTransferProgress(uint batchId, long done, long total, string fileName)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            if (_activeBatchId != 0 && batchId != _activeBatchId) return;
            if (_activeBatchId == 0) _activeBatchId = batchId;

            int pct = total > 0 ? (int)Math.Clamp((done * 100) / total, 0, 100) : 100;
            _progress.Value = pct;
            double speed = _session.GetBatchSpeedBytesPerSec(batchId);
            _lblStatus.Text = $"Aktarılıyor ({pct}% | {TransferPathHelper.FormatTransferSpeed(speed)}): {fileName}";
            _btnCancel.Visible = pct < 100;
        });
    }

    private void OnDirectDownloadCompleted(string localPath)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            _lblStatus.Text = $"İndirildi: {localPath}";
        });
    }

    private void OnTransferBatchCompleted(uint batchId, FileTransferPurpose purpose, bool cancelled)
    {
        if (IsDisposed) return;
        BeginInvoke(async () =>
        {
            if (IsDisposed) return;
            if (_activeBatchId != 0 && batchId != _activeBatchId) return;

            _activeBatchId = 0;
            _btnCancel.Visible = false;
            _progress.Value = cancelled ? 0 : 100;
            _lblStatus.Text = cancelled
                ? "Aktarım iptal edildi."
                : (purpose == FileTransferPurpose.DirectUploadToPath ? "Yükleme tamamlandı." : "İndirme tamamlandı.");

            if (!cancelled && purpose == FileTransferPurpose.DirectUploadToPath && !string.IsNullOrWhiteSpace(_currentPath))
            {
                await NavigateAsync(_currentPath);
            }
        });
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _session.TransferProgress -= OnTransferProgress;
        _session.DirectDownloadCompleted -= OnDirectDownloadCompleted;
        _session.TransferBatchCompleted -= OnTransferBatchCompleted;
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
