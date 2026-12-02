using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HizliBaglan.Technician.Services;

public sealed partial class CloudflareTunnelRunner : IDisposable
{
    private Process? _process;

    [GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase)]
    private static partial Regex TunnelUrlRegex();

    public bool IsRunning => _process is { HasExited: false };
    public string? PublicWebSocketUrl { get; private set; }

    public event Action<string>? StatusChanged;
    public event Action<string>? TunnelUrlReady;

    public static string? FindCloudflaredPath()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "cloudflared.exe");
        if (File.Exists(local)) return local;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "cloudflared.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }
        return null;
    }

    public bool Start(int localPort, out string error)
    {
        return StartCore($"tunnel --url http://127.0.0.1:{localPort} --no-autoupdate", fixedUrl: null, isNamed: false, out error);
    }

    public bool StartNamedTunnel(string token, string publicWssUrl, out string error)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            error = "Cloudflare Tünel Token boş olamaz.";
            return false;
        }
        string cleanUrl = NormalizeWssUrl(publicWssUrl);
        return StartCore($"tunnel run --token {token.Trim()} --no-autoupdate", cleanUrl, isNamed: true, out error);
    }

    private bool StartCore(string arguments, string? fixedUrl, bool isNamed, out string error)
    {
        Stop();
        string? exe = FindCloudflaredPath();
        if (exe is null)
        {
            error = "cloudflared.exe bulunamadı. Kurmak için PowerShell'de: winget install Cloudflare.cloudflared";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (isNamed)
            {
                PublicWebSocketUrl = fixedUrl;
                _process.OutputDataReceived += (_, e) => HandleNamedLine(e.Data, fixedUrl);
                _process.ErrorDataReceived += (_, e) => HandleNamedLine(e.Data, fixedUrl);
            }
            else
            {
                _process.OutputDataReceived += (_, e) => HandleLine(e.Data);
                _process.ErrorDataReceived += (_, e) => HandleLine(e.Data);
            }

            _process.Exited += (_, _) =>
            {
                PublicWebSocketUrl = null;
                StatusChanged?.Invoke("Tünel kapandı.");
            };

            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            StatusChanged?.Invoke(isNamed ? "Sabit Cloudflare tüneli bağlanıyor..." : "Cloudflare tüneli başlatılıyor...");
            if (isNamed && !string.IsNullOrWhiteSpace(fixedUrl))
                TunnelUrlReady?.Invoke(fixedUrl);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void HandleNamedLine(string? line, string? fixedUrl)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase))
        {
            StatusChanged?.Invoke(string.IsNullOrWhiteSpace(fixedUrl)
                ? "Sabit Cloudflare Tüneli Aktif"
                : $"Sabit Cloudflare Tüneli Aktif: {fixedUrl}");
        }
    }

    private static string NormalizeWssUrl(string raw)
    {
        string s = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(s)) return string.Empty;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            s = "wss://" + s["https://".Length..];
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            s = "ws://" + s["http://".Length..];
        else if (!s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            s = "wss://" + s;

        if (!s.EndsWith("/ws", StringComparison.OrdinalIgnoreCase))
            s = s.TrimEnd('/') + "/ws";
        return s;
    }

    private void HandleLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var m = TunnelUrlRegex().Match(line);
        if (m.Success)
        {
            string httpsUrl = m.Value;
            string wssUrl = "wss://" + httpsUrl["https://".Length..] + "/ws";
            PublicWebSocketUrl = wssUrl;
            StatusChanged?.Invoke($"Tünel Aktif: {wssUrl}");
            TunnelUrlReady?.Invoke(wssUrl);
        }
    }

    public void Stop()
    {
        PublicWebSocketUrl = null;
        if (_process is null) return;
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        finally
        {
            _process.Dispose();
            _process = null;
            StatusChanged?.Invoke("Tünel durduruldu.");
        }
    }

    public void Dispose() => Stop();
}
