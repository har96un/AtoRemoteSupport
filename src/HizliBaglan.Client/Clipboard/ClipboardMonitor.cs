using System.Collections.Specialized;
using System.Runtime.InteropServices;

namespace HizliBaglan.Client.Clipboard;

public sealed class ClipboardMonitor : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    private readonly Control _uiMarshal;
    private string _lastText = string.Empty;
    private string _lastFilesKey = string.Empty;
    private DateTime _suppressUntilUtc = DateTime.MinValue;

    public event Action<string>? TextChanged;
    public event Action<string[]>? FilesCopied;

    public ClipboardMonitor(Control uiMarshal)
    {
        _uiMarshal = uiMarshal;
        CreateHandle(new CreateParams());
        AddClipboardFormatListener(Handle);
    }

    public void SetRemoteText(string text)
    {
        RunOnUi(() =>
        {
            _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(500);
            _lastText = text;
            RetryClipboard(() => System.Windows.Forms.Clipboard.SetText(text));
        });
    }

    public void SetRemoteFiles(string[] filePaths)
    {
        RunOnUi(() =>
        {
            _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(800);
            _lastFilesKey = string.Join("|", filePaths);
            var col = new StringCollection();
            col.AddRange(filePaths);
            RetryClipboard(() => System.Windows.Forms.Clipboard.SetFileDropList(col));
        });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            OnClipboardChanged();
        }
        base.WndProc(ref m);
    }

    private void OnClipboardChanged()
    {
        if (DateTime.UtcNow < _suppressUntilUtc)
            return;

        try
        {
            if (System.Windows.Forms.Clipboard.ContainsFileDropList())
            {
                var list = System.Windows.Forms.Clipboard.GetFileDropList();
                var paths = new string[list.Count];
                list.CopyTo(paths, 0);
                string key = string.Join("|", paths);
                if (paths.Length > 0 && key != _lastFilesKey)
                {
                    _lastFilesKey = key;
                    FilesCopied?.Invoke(paths);
                }
            }
            else if (System.Windows.Forms.Clipboard.ContainsText())
            {
                string text = System.Windows.Forms.Clipboard.GetText();
                if (!string.IsNullOrEmpty(text) && text != _lastText)
                {
                    _lastText = text;
                    TextChanged?.Invoke(text);
                }
            }
        }
        catch { }
    }

    private void RunOnUi(Action action)
    {
        if (_uiMarshal.IsDisposed) return;
        if (_uiMarshal.InvokeRequired)
            _uiMarshal.Invoke(action);
        else
            action();
    }

    private static void RetryClipboard(Action action)
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                action();
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
