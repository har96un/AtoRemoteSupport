using System.Text.Json;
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

    public string DeviceId { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = DefaultServerUrl;
    public bool UseFixedPassword { get; set; }
    public string FixedPassword { get; set; } = string.Empty;
    public string CustomerName { get; set; } = Environment.UserName;
    public string UpdateManifestUrl { get; set; } = string.Empty;

    private static string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AtoRemoteSupport");

    private static string ConfigPath => Path.Combine(ConfigDir, "client.json");

    public static ClientConfig Load()
    {
        Directory.CreateDirectory(ConfigDir);
        ClientConfig cfg;
        if (File.Exists(ConfigPath))
        {
            try
            {
                cfg = JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(ConfigPath)) ?? new ClientConfig();
            }
            catch
            {
                cfg = new ClientConfig();
            }
        }
        else
        {
            cfg = new ClientConfig();
        }

        if (AuthCrypto.NormalizeDeviceId(cfg.DeviceId).Length != 9)
        {
            cfg.DeviceId = AuthCrypto.GenerateDeviceId();
        }
        else
        {
            cfg.DeviceId = AuthCrypto.NormalizeDeviceId(cfg.DeviceId);
        }

        if (string.IsNullOrWhiteSpace(cfg.ServerUrl) ||
            cfg.ServerUrl.Equals("ws://127.0.0.1:5150/ws", StringComparison.OrdinalIgnoreCase))
        {
            cfg.ServerUrl = DefaultServerUrl;
        }

        // Check if technician distributed a pre-configured server.json alongside AtoRemoteSupport.exe
        string bundledPath = Path.Combine(AppContext.BaseDirectory, "server.json");
        if (File.Exists(bundledPath))
        {
            try
            {
                var bundled = JsonSerializer.Deserialize<BundledServerConfig>(File.ReadAllText(bundledPath));
                if (bundled is not null)
                {
                    if (!string.IsNullOrWhiteSpace(bundled.ServerUrl))
                    {
                        cfg.ServerUrl = bundled.ServerUrl.Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(bundled.UpdateManifestUrl))
                    {
                        cfg.UpdateManifestUrl = bundled.UpdateManifestUrl.Trim();
                    }
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(cfg.CustomerName))
            cfg.CustomerName = Environment.UserName;

        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
