using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HizliBaglan.Core.Updates;

public sealed class UpdateService : IDisposable
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public UpdateService(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
    }

    public static Version ParseSemVer(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
            return new Version(0, 0, 0);

        string s = versionText.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
            s = s[..dashIdx];

        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], out int major) || major < 0)
            return new Version(0, 0, 0);

        int minor = parts.Length >= 2 && int.TryParse(parts[1], out int m) && m >= 0 ? m : 0;
        int build = parts.Length >= 3 && int.TryParse(parts[2], out int b) && b >= 0 ? b : 0;

        if (parts.Length >= 4 && int.TryParse(parts[3], out int rev) && rev > 0)
            return new Version(major, minor, build, rev);

        return new Version(major, minor, build);
    }

    public static bool IsNewerVersion(string current, string latest)
    {
        Version curVer = NormalizeFourPart(ParseSemVer(current));
        Version latVer = NormalizeFourPart(ParseSemVer(latest));
        int cmp = latVer.CompareTo(curVer);
        if (cmp > 0) return true;
        if (cmp < 0) return false;

        bool curHasPreRelease = HasPreReleaseTag(current);
        bool latHasPreRelease = HasPreReleaseTag(latest);
        return curHasPreRelease && !latHasPreRelease;
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || !File.Exists(filePath))
            return false;

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedHex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (expectedBytes.Length != SHA256.HashSizeInBytes)
            return false;

        using var fs = File.OpenRead(filePath);
        byte[] actualBytes = SHA256.HashData(fs);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    public static string ResolveArtifactUrl(string artifactUrl, string baseManifestUrl)
    {
        if (string.IsNullOrWhiteSpace(artifactUrl))
            throw new ArgumentException("Artifact URL cannot be empty.", nameof(artifactUrl));

        if (Uri.TryCreate(artifactUrl, UriKind.Absolute, out Uri? absUri) &&
            (absUri.Scheme == Uri.UriSchemeHttp || absUri.Scheme == Uri.UriSchemeHttps))
        {
            return absUri.ToString();
        }

        if (!Uri.TryCreate(baseManifestUrl, UriKind.Absolute, out Uri? baseUri))
            throw new ArgumentException("Base manifest URL must be an absolute URI.", nameof(baseManifestUrl));

        return new Uri(baseUri, artifactUrl).ToString();
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string manifestUrl,
        string currentVersion,
        bool isTechnician,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(manifestUrl, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, ManifestJsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
            {
                return new UpdateCheckResult(
                    false,
                    currentVersion,
                    string.Empty,
                    string.Empty,
                    false,
                    null,
                    "Geçersiz güncelleme bildirimi.");
            }

            UpdateArtifact? artifact = isTechnician ? manifest.Technician : manifest.Client;
            bool isAvailable = IsNewerVersion(currentVersion, manifest.Version)
                               && artifact is not null
                               && !string.IsNullOrWhiteSpace(artifact.Url);

            return new UpdateCheckResult(
                isAvailable,
                currentVersion,
                manifest.Version,
                manifest.Notes ?? string.Empty,
                manifest.Mandatory,
                artifact,
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(
                false,
                currentVersion,
                currentVersion,
                string.Empty,
                false,
                null,
                ex.Message);
        }
    }

    public async Task<string> DownloadAndVerifyAsync(
        UpdateArtifact artifact,
        string baseManifestUrl,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        string resolvedUrl = ResolveArtifactUrl(artifact.Url, baseManifestUrl);
        string fileName = ResolveSafeFileName(artifact.FileName, resolvedUrl);

        string updatesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AtoRemoteSupport",
            "updates");
        Directory.CreateDirectory(updatesDir);

        string stagedPath = Path.Combine(updatesDir, fileName);
        if (File.Exists(stagedPath))
            File.Delete(stagedPath);

        try
        {
            using var response = await _httpClient.GetAsync(
                resolvedUrl,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? contentLength = response.Content.Headers.ContentLength;
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int lastReported = -1;

                while (true)
                {
                    int read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;

                    if (progress is not null && contentLength > 0)
                    {
                        int pct = (int)Math.Clamp(totalRead * 100L / contentLength.Value, 0, 100);
                        if (pct != lastReported)
                        {
                            lastReported = pct;
                            progress.Report(pct);
                        }
                    }
                }
            }

            if (!VerifyFileSha256(stagedPath, artifact.Sha256))
            {
                try { File.Delete(stagedPath); } catch { }
                throw new InvalidDataException("İndirilen güncelleme dosyasının SHA-256 doğrulaması başarısız oldu.");
            }

            progress?.Report(100);
            return stagedPath;
        }
        catch
        {
            if (File.Exists(stagedPath))
            {
                try { File.Delete(stagedPath); } catch { }
            }
            throw;
        }
    }

    public static string CreateApplyUpdateScript(string stagedExePath, string targetExePath, int processId)
    {
        if (string.IsNullOrWhiteSpace(stagedExePath))
            throw new ArgumentException("Staged executable path cannot be empty.", nameof(stagedExePath));
        if (string.IsNullOrWhiteSpace(targetExePath))
            throw new ArgumentException("Target executable path cannot be empty.", nameof(targetExePath));

        string stagedFull = Path.GetFullPath(stagedExePath);
        string targetFull = Path.GetFullPath(targetExePath);
        string stagedDir = Path.GetDirectoryName(stagedFull) ?? Path.GetTempPath();
        Directory.CreateDirectory(stagedDir);

        string scriptPath = Path.Combine(stagedDir, "apply-update.cmd");
        string script = $"""
@echo off
setlocal
set "STAGED={stagedFull}"
set "TARGET={targetFull}"
set "BACKUP={targetFull}.bak"
set /a COUNT=0

:wait_loop
tasklist /NH /FI "PID eq {processId}" 2>nul | findstr /R "\<{processId}\>" >nul
if errorlevel 1 goto apply_update
set /a COUNT+=1
if %COUNT% GEQ 30 goto apply_update
ping -n 2 127.0.0.1 >nul
goto wait_loop

:apply_update
if exist "%BACKUP%" del /f /q "%BACKUP%" >nul 2>&1
if exist "%TARGET%" (
    move /y "%TARGET%" "%BACKUP%" >nul 2>&1
    if errorlevel 1 (
        ping -n 2 127.0.0.1 >nul
        move /y "%TARGET%" "%BACKUP%" >nul 2>&1
    )
)
copy /y "%STAGED%" "%TARGET%" >nul 2>&1
if errorlevel 1 (
    if exist "%BACKUP%" move /y "%BACKUP%" "%TARGET%" >nul 2>&1
    exit /b 1
)
if exist "%BACKUP%" del /f /q "%BACKUP%" >nul 2>&1
start "" "%TARGET%"
exit /b 0
""";

        File.WriteAllText(scriptPath, script, Encoding.ASCII);
        return scriptPath;
    }

    public static void LaunchUpdaterAndPrepareExit(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            throw new ArgumentException("Script path cannot be empty.", nameof(scriptPath));

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        Process.Start(psi);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    private static Version NormalizeFourPart(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static bool HasPreReleaseTag(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
            return false;

        string s = versionText.Trim();
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        return s.Contains('-');
    }

    private static string ResolveSafeFileName(string? preferredFileName, string resolvedUrl)
    {
        string candidate = string.IsNullOrWhiteSpace(preferredFileName)
            ? Path.GetFileName(new Uri(resolvedUrl).LocalPath)
            : Path.GetFileName(preferredFileName.Trim());

        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate is "." or ".." ||
            candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "AtoRemoteSupport.update.exe";
        }

        return candidate;
    }
}
