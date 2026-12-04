using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HizliBaglan.Core.Security;

namespace HizliBaglan.Technician.Config;

public sealed class SavedHostEntry
{
    public string Alias { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string EncryptedPasswordBase64 { get; set; } = string.Empty;

    public void SetPassword(string plainPassword)
    {
        if (string.IsNullOrEmpty(plainPassword))
        {
            EncryptedPasswordBase64 = string.Empty;
            return;
        }
        byte[] raw = Encoding.UTF8.GetBytes(plainPassword);
        byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
        EncryptedPasswordBase64 = Convert.ToBase64String(enc);
    }

    public string GetPassword()
    {
        if (string.IsNullOrEmpty(EncryptedPasswordBase64)) return string.Empty;
        try
        {
            byte[] enc = Convert.FromBase64String(EncryptedPasswordBase64);
            byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return string.Empty;
        }
    }
}

public sealed class TechConfig
{
    public bool UseEmbeddedRelay { get; set; } = true;
    public int EmbeddedPort { get; set; } = 5150;
    public string ExternalServerUrl { get; set; } = "ws://127.0.0.1:5150/ws";
    public string TechnicianKey { get; set; } = string.Empty;
    public string TechnicianName { get; set; } = Environment.UserName;
    public string CloudflareTunnelTokenEncrypted { get; set; } = string.Empty;
    public string FixedPublicWssUrl { get; set; } = "wss://remote.atocam.app/ws";
    public string UpdateManifestUrl { get; set; } = string.Empty;
    public string UpdatesDirectory { get; set; } = string.Empty;
    public string ClientTemplateExePath { get; set; } = string.Empty;
    public List<SavedHostEntry> SavedHosts { get; set; } = [];

    private static string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AtoRemoteSupport");

    public void SetTunnelToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            CloudflareTunnelTokenEncrypted = string.Empty;
            return;
        }
        byte[] raw = Encoding.UTF8.GetBytes(token.Trim());
        byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
        CloudflareTunnelTokenEncrypted = Convert.ToBase64String(enc);
    }

    public string GetTunnelToken()
    {
        if (string.IsNullOrEmpty(CloudflareTunnelTokenEncrypted)) return string.Empty;
        try
        {
            byte[] enc = Convert.FromBase64String(CloudflareTunnelTokenEncrypted);
            byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ConfigPath => Path.Combine(ConfigDir, "tech.json");

    public static TechConfig Load()
    {
        Directory.CreateDirectory(ConfigDir);
        TechConfig cfg;
        if (File.Exists(ConfigPath))
        {
            try
            {
                cfg = JsonSerializer.Deserialize<TechConfig>(File.ReadAllText(ConfigPath)) ?? new TechConfig();
            }
            catch
            {
                cfg = new TechConfig();
            }
        }
        else
        {
            cfg = new TechConfig();
        }

        if (string.IsNullOrWhiteSpace(cfg.TechnicianKey))
            cfg.TechnicianKey = AuthCrypto.GenerateRandomKey();

        if (cfg.EmbeddedPort <= 0 || cfg.EmbeddedPort > 65535)
            cfg.EmbeddedPort = 5150;

        if (string.IsNullOrWhiteSpace(cfg.TechnicianName))
            cfg.TechnicianName = Environment.UserName;

        if (string.IsNullOrWhiteSpace(cfg.FixedPublicWssUrl))
            cfg.FixedPublicWssUrl = "wss://remote.atocam.app/ws";

        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
