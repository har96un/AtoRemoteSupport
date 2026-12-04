using System.Diagnostics;
using System.Security.Principal;
using HizliBaglan.Client.Config;
using Microsoft.Win32;

namespace HizliBaglan.Client.Service;

/// <summary>
/// Self-installer and uninstaller for AtoRemoteSupportService + Program Files deployment.
/// </summary>
public static class ClientInstaller
{
    public const string ServiceName = "AtoRemoteSupportService";
    private const string UninstallRegistrySubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AtoRemoteSupport";

    private static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        "AtoRemoteSupport.lnk");

    private static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        "AtoRemoteSupport.lnk");

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsInstalled()
    {
        try
        {
            if (!File.Exists(ClientConfig.InstalledExePath))
                return false;

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var svcKey = hklm.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
            return svcKey is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRunningFromInstalledLocation()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath))
                return false;

            string processDir = NormalizeDirectory(Path.GetDirectoryName(processPath));
            string installedDir = NormalizeDirectory(ClientConfig.InstalledDirectory);
            return !string.IsNullOrEmpty(processDir) &&
                   string.Equals(processDir, installedDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool RelaunchElevated(string arguments)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                exePath = ClientConfig.InstalledExePath;

            if (!File.Exists(exePath))
                return false;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
            };

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Ok, string Message) Install(string sourceExePath, string? sourceUserConfigPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourceExePath) || !File.Exists(sourceExePath))
                return (false, "Kaynak çalıştırılabilir dosya bulunamadı.");

            string srcFull = Path.GetFullPath(sourceExePath);
            string dstFull = Path.GetFullPath(ClientConfig.InstalledExePath);

            // 1. Stop existing service and running processes from InstalledDirectory
            StopServiceAndWait();
            TerminateInstalledProcesses(excludeCurrentProcess: true);

            // 2. Copy executable and optional adjacent server.json
            Directory.CreateDirectory(ClientConfig.InstalledDirectory);

            if (!string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                File.Copy(srcFull, dstFull, overwrite: true);

            string? srcDir = Path.GetDirectoryName(srcFull);
            if (!string.IsNullOrWhiteSpace(srcDir))
            {
                string srcServerJson = Path.Combine(srcDir, "server.json");
                string dstServerJson = Path.Combine(ClientConfig.InstalledDirectory, "server.json");
                if (File.Exists(srcServerJson) &&
                    !string.Equals(Path.GetFullPath(srcServerJson), Path.GetFullPath(dstServerJson), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(srcServerJson, dstServerJson, overwrite: true);
                }
            }

            // 3. Migrate user config + apply embedded trailer into machine-wide config
            ClientConfig.MigrateConfigToMachine(sourceUserConfigPath, dstFull);

            // 4. Create or update Windows Service
            bool serviceExists = RunSc($"query \"{ServiceName}\"").ExitCode == 0;
            string binPathArg = $"\\\"{dstFull}\\\" --service";
            string scVerb = serviceExists ? "config" : "create";

            var createRes = RunSc(
                $"{scVerb} \"{ServiceName}\" binPath= \"{binPathArg}\" start= auto obj= LocalSystem DisplayName= \"AtoRemoteSupport Service\"");
            if (createRes.ExitCode != 0)
                return (false, $"Windows servisi oluşturulamadı: {createRes.Output.Trim()}");

            RunSc($"description \"{ServiceName}\" \"AtoRemoteSupport Uzak Destek ve UAC Erişim Servisi\"");
            RunSc($"failure \"{ServiceName}\" reset= 86400 actions= restart/5000/restart/5000/restart/5000");

            var startRes = RunSc($"start \"{ServiceName}\"");
            if (startRes.ExitCode != 0 && !startRes.Output.Contains("already running", StringComparison.OrdinalIgnoreCase))
                return (false, $"Servis kuruldu ancak başlatılamadı: {startRes.Output.Trim()}");

            // 5. Register Uninstall entry
            RegisterUninstallEntry(dstFull);

            // 6. Create Start Menu and Public Desktop shortcuts
            CreateShortcut(StartMenuShortcutPath, dstFull);
            CreateShortcut(DesktopShortcutPath, dstFull);

            return (true, "AtoRemoteSupport başarıyla kuruldu ve arka plan servisi başlatıldı.");
        }
        catch (Exception ex)
        {
            return (false, $"Kurulum sırasında hata oluştu: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) Uninstall()
    {
        try
        {
            // 1. Stop & delete Windows Service
            StopServiceAndWait();
            RunSc($"delete \"{ServiceName}\"");

            // 2. Terminate other processes running from InstalledDirectory
            TerminateInstalledProcesses(excludeCurrentProcess: true);

            // 3. Remove shortcuts and Uninstall registry entry
            TryDeleteFile(StartMenuShortcutPath);
            TryDeleteFile(DesktopShortcutPath);
            RemoveUninstallEntry();

            // 4. Spawn delayed cmd.exe cleanup to delete InstalledDirectory after current process exits
            if (Directory.Exists(ClientConfig.InstalledDirectory))
            {
                string dir = ClientConfig.InstalledDirectory;
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{dir}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }

            return (true, "AtoRemoteSupport servisi ve kurulumu başarıyla kaldırıldı.");
        }
        catch (Exception ex)
        {
            return (false, $"Kaldırma sırasında hata oluştu: {ex.Message}");
        }
    }

    private static void StopServiceAndWait()
    {
        RunSc($"stop \"{ServiceName}\"");
        for (int i = 0; i < 20; i++)
        {
            var q = RunSc($"query \"{ServiceName}\"");
            if (q.ExitCode != 0 || q.Output.Contains("STOPPED", StringComparison.OrdinalIgnoreCase))
                break;
            Thread.Sleep(500);
        }
    }

    private static void TerminateInstalledProcesses(bool excludeCurrentProcess)
    {
        string installedDir = NormalizeDirectory(ClientConfig.InstalledDirectory);
        int selfPid = Environment.ProcessId;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (excludeCurrentProcess && proc.Id == selfPid)
                    continue;

                string? fileName = proc.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(fileName))
                    continue;

                string procDir = NormalizeDirectory(Path.GetDirectoryName(fileName));
                if (string.Equals(procDir, installedDir, StringComparison.OrdinalIgnoreCase))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static void RegisterUninstallEntry(string installedExePath)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.CreateSubKey(UninstallRegistrySubKey);
        if (key is null)
            return;

        key.SetValue("DisplayName", "AtoRemoteSupport");
        key.SetValue("DisplayVersion", "1.1.0");
        key.SetValue("Publisher", "AtoCAM");
        key.SetValue("InstallLocation", ClientConfig.InstalledDirectory);
        key.SetValue("DisplayIcon", installedExePath);
        key.SetValue("UninstallString", $"\"{installedExePath}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void RemoveUninstallEntry()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            hklm.DeleteSubKeyTree(UninstallRegistrySubKey, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetExePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            string Esc(string v) => v.Replace("'", "''");
            string script =
                $"$ws = New-Object -ComObject WScript.Shell; " +
                $"$sc = $ws.CreateShortcut('{Esc(shortcutPath)}'); " +
                $"$sc.TargetPath = '{Esc(targetExePath)}'; " +
                $"$sc.WorkingDirectory = '{Esc(ClientConfig.InstalledDirectory)}'; " +
                $"$sc.Description = 'AtoRemoteSupport Uzak Destek'; " +
                $"$sc.Save()";

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };

            using var proc = Process.Start(psi);
            proc?.WaitForExit(10000);
        }
        catch { }
    }

    private static (int ExitCode, string Output) RunSc(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                UseShellExecute = false
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return (-1, "sc.exe başlatılamadı.");

            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(15000);
            return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static string NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
