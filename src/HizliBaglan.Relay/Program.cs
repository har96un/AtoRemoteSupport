using System.Text.Json;
using HizliBaglan.Core.Relay;
using HizliBaglan.Core.Security;

namespace HizliBaglan.Relay;

internal sealed class RelayConfig
{
    public string BindIp { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 5150;
    public string TechnicianKey { get; set; } = string.Empty;
    public string? UpdatesDirectory { get; set; }
}

internal static class Program
{
    public static async Task Main(string[] args)
    {
        Console.Title = "AtoRemoteSupport Relay Sunucusu";

        string configPath = Path.Combine(AppContext.BaseDirectory, "relay-config.json");
        RelayConfig config = File.Exists(configPath)
            ? JsonSerializer.Deserialize<RelayConfig>(File.ReadAllText(configPath)) ?? new RelayConfig()
            : new RelayConfig();

        if (string.IsNullOrWhiteSpace(config.TechnicianKey))
        {
            config.TechnicianKey = AuthCrypto.GenerateRandomKey();
            File.WriteAllText(configPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
        }

        string? envPort = Environment.GetEnvironmentVariable("PORT");
        if (int.TryParse(envPort, out int p) && p > 0) config.Port = p;

        string? envHost = Environment.GetEnvironmentVariable("HOST");
        if (!string.IsNullOrWhiteSpace(envHost)) config.BindIp = envHost;

        string? envKey = Environment.GetEnvironmentVariable("TECH_KEY");
        if (!string.IsNullOrWhiteSpace(envKey)) config.TechnicianKey = envKey;

        string? envUpdatesDir = Environment.GetEnvironmentVariable("UPDATES_DIR");
        if (!string.IsNullOrWhiteSpace(envUpdatesDir)) config.UpdatesDirectory = envUpdatesDir;

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--port" && int.TryParse(args[i + 1], out int ap)) config.Port = ap;
            if (args[i] == "--host") config.BindIp = args[i + 1];
            if (args[i] == "--key") config.TechnicianKey = args[i + 1];
            if (args[i] == "--updates-dir") config.UpdatesDirectory = args[i + 1];
        }

        string updatesDir = string.IsNullOrWhiteSpace(config.UpdatesDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "updates")
            : config.UpdatesDirectory;

        Console.WriteLine("==========================================");
        Console.WriteLine("  AtoRemoteSupport Relay Sunucusu");
        Console.WriteLine("==========================================");
        Console.WriteLine($"Dinleme Adresi : {config.BindIp}:{config.Port}");
        Console.WriteLine($"Teknisyen Key  : {config.TechnicianKey}");
        Console.WriteLine($"Health Endpoint: http://127.0.0.1:{config.Port}/health");
        Console.WriteLine($"Güncelleme Dizini: {updatesDir}");
        Console.WriteLine("Durdurmak için Ctrl+C tuşlarına basın.");
        Console.WriteLine();

        await using var server = new RelayServer(config.BindIp, config.Port, config.TechnicianKey)
        {
            UpdatesDirectory = updatesDir
        };
        server.LogMessage += msg => Console.WriteLine(msg);
        server.Start();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException) { }

        Console.WriteLine("Sunucu kapatılıyor...");
    }
}
