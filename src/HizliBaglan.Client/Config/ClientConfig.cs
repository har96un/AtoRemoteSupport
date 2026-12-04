using System.Text.Json;
using System.Text.Json.Serialization;
using HizliBaglan.Client.Service;
using HizliBaglan.Core.Packaging;
using HizliBaglan.Core.Security;

namespace HizliBaglan.Client.Config;

public sealed class BundledServerConfig
{
    public string ServerUrl { get; set; } = string.Empty;
    public string? UpdateManifestUrl { get; set; }
}

public sealed class ClientConfig
{
    public const string DefaultServerUrl = "wss://remote.atocam.app/ws";

    private static readonly JsonSerializerOptions WriteJsonOptions = new() { WriteIndented = true };

    [JsonIgnore]
    private bool _loadedMachineScope;

    public string DeviceId { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = DefaultServerUrl;
    public bool UseFixedPassword { get; set; }
    public string FixedPassword { get; set; } = string.Empty;
    public string CustomerName { get; set; } = Environment.UserName;
    public string UpdateManifestUrl { get; set; } = string.Empty;

    public static string InstalledDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "AtoRemoteSupport");

    public static string InstalledExePath => Path.Combine(InstalledDirectory, "AtoRemoteSupport.exe");

    public static string MachineConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "AtoRemoteSupport");

    public static string UserConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AtoRemoteSupport");

    public static string ActiveConfigPath(bool useMachineScope) =>
        Path.Combine(useMachineScope ? MachineConfigDir : UserConfigDir, "client.json");

    public static ClientConfig Load(bool useMachineScope = false)
    {
        bool effectiveMachineScope = useMachineScope || ClientInstaller.IsRunningFromInstalledLocation();
        string configPath = ActiveConfigPath(effectiveMachineScope);

        ClientConfig cfg = ReadConfigOrDefault(configPath);
        NormalizeFields(cfg);

        // Apply embedded trailer config (from QuickSupport / stamped executable)
        ApplyEmbeddedTrailer(cfg, Environment.ProcessPath);

        // Check if technician distributed a pre-configured server.json alongside AtoRemoteSupport.exe (highest precedence)
        ApplyBundledServerJson(cfg, Path.Combine(AppContext.BaseDirectory, "server.json"));

        cfg._loadedMachineScope = effectiveMachineScope;
        cfg.Save(effectiveMachineScope);
        return cfg;
    }

    public void Save() => Save(_loadedMachineScope);

    public void Save(bool useMachineScope)
    {
        string dir = useMachineScope ? MachineConfigDir : UserConfigDir;
        string path = ActiveConfigPath(useMachineScope);

        if (useMachineScope)
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonSerializer.Serialize(this, WriteJsonOptions));
            }
            catch
            {
                // Standard user running from Program Files may not have write access to ProgramData.
            }
        }
        else
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(this, WriteJsonOptions));
        }
    }

    public static bool MigrateConfigToMachine(
        string? sourceConfigPath,
        string? sourceExePath,
        string? machineConfigDirOverride = null)
    {
        try
        {
            string targetDir = string.IsNullOrWhiteSpace(machineConfigDirOverride)
                ? MachineConfigDir
                : machineConfigDirOverride;
            string targetPath = Path.Combine(targetDir, "client.json");

            ClientConfig cfg;
            if (!string.IsNullOrWhiteSpace(sourceConfigPath) && File.Exists(sourceConfigPath))
            {
                cfg = ReadConfigOrDefault(sourceConfigPath);
            }
            else if (File.Exists(targetPath))
            {
                cfg = ReadConfigOrDefault(targetPath);
            }
            else
            {
                cfg = new ClientConfig();
            }

            ApplyEmbeddedTrailer(cfg, sourceExePath);

            if (!string.IsNullOrWhiteSpace(sourceExePath))
            {
                string? sourceDir = Path.GetDirectoryName(sourceExePath);
                if (!string.IsNullOrWhiteSpace(sourceDir))
                    ApplyBundledServerJson(cfg, Path.Combine(sourceDir, "server.json"));
            }

            NormalizeFields(cfg);

            Directory.CreateDirectory(targetDir);
            File.WriteAllText(targetPath, JsonSerializer.Serialize(cfg, WriteJsonOptions));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ClientConfig ReadConfigOrDefault(string path)
    {
        if (!File.Exists(path))
            return new ClientConfig();

        try
        {
            return JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path)) ?? new ClientConfig();
        }
        catch
        {
            return new ClientConfig();
        }
    }

    private static void NormalizeFields(ClientConfig cfg)
    {
        string normalizedId = AuthCrypto.NormalizeDeviceId(cfg.DeviceId);
        cfg.DeviceId = normalizedId.Length == 9 ? normalizedId : AuthCrypto.GenerateDeviceId();

        if (string.IsNullOrWhiteSpace(cfg.ServerUrl) ||
            cfg.ServerUrl.Equals("ws://127.0.0.1:5150/ws", StringComparison.OrdinalIgnoreCase))
        {
            cfg.ServerUrl = DefaultServerUrl;
        }

        if (string.IsNullOrWhiteSpace(cfg.CustomerName))
            cfg.CustomerName = Environment.UserName;
    }

    private static void ApplyEmbeddedTrailer(ClientConfig cfg, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        if (!EmbeddedConfigTrailer.TryReadFromFile(exePath, out var embedded) || embedded is null)
            return;

        if (!string.IsNullOrWhiteSpace(embedded.ServerUrl))
            cfg.ServerUrl = embedded.ServerUrl.Trim();

        if (!string.IsNullOrWhiteSpace(embedded.UpdateManifestUrl))
            cfg.UpdateManifestUrl = embedded.UpdateManifestUrl.Trim();
    }

    private static void ApplyBundledServerJson(ClientConfig cfg, string bundledPath)
    {
        if (!File.Exists(bundledPath))
            return;

        try
        {
            var bundled = JsonSerializer.Deserialize<BundledServerConfig>(File.ReadAllText(bundledPath));
            if (bundled is null)
                return;

            if (!string.IsNullOrWhiteSpace(bundled.ServerUrl))
                cfg.ServerUrl = bundled.ServerUrl.Trim();

            if (!string.IsNullOrWhiteSpace(bundled.UpdateManifestUrl))
                cfg.UpdateManifestUrl = bundled.UpdateManifestUrl.Trim();
        }
        catch { }
    }
}
