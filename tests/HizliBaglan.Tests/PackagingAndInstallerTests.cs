using System.IO.Compression;
using System.Text;
using System.Text.Json;
using HizliBaglan.Client.Config;
using HizliBaglan.Core.Packaging;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class PackagingAndInstallerTests : IDisposable
{
    private readonly string _tempRoot;

    public PackagingAndInstallerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglan_PkgTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void TryReadFromFile_ReturnsFalse_OnNonStampedAndMissingFiles()
    {
        string missingPath = Path.Combine(_tempRoot, "missing.exe");
        Assert.False(EmbeddedConfigTrailer.TryReadFromFile(missingPath, out var missingCfg));
        Assert.Null(missingCfg);

        string plainExe = CreateDummyExecutable("plain.exe", 4096);
        Assert.False(EmbeddedConfigTrailer.TryReadFromFile(plainExe, out var plainCfg));
        Assert.Null(plainCfg);
    }

    [Fact]
    public void StampExecutable_And_TryReadFromFile_RoundTripsUrlsAndTurkishCompanyName()
    {
        string sourceExe = CreateDummyExecutable("source.exe", 8192);
        string stampedExe = Path.Combine(_tempRoot, "stamped.exe");

        var expected = new EmbeddedClientConfig
        {
            ServerUrl = "wss://destek.atocam.app/ws",
            UpdateManifestUrl = "https://destek.atocam.app/update/manifest.json",
            CompanyName = "Atölye Bilişim Çözümleri Şti. — İstanbul"
        };

        EmbeddedConfigTrailer.StampExecutable(sourceExe, stampedExe, expected);

        Assert.True(File.Exists(stampedExe));
        Assert.True(new FileInfo(stampedExe).Length > new FileInfo(sourceExe).Length);

        bool readOk = EmbeddedConfigTrailer.TryReadFromFile(stampedExe, out EmbeddedClientConfig? actual);
        Assert.True(readOk);
        Assert.NotNull(actual);
        Assert.Equal(expected.ServerUrl, actual.ServerUrl);
        Assert.Equal(expected.UpdateManifestUrl, actual.UpdateManifestUrl);
        Assert.Equal(expected.CompanyName, actual.CompanyName);
    }

    [Fact]
    public void StampExecutable_ReStampingAlreadyStampedFile_ReplacesTrailerWithoutStacking()
    {
        string sourceExe = CreateDummyExecutable("base.exe", 6144);
        long baseLength = new FileInfo(sourceExe).Length;
        byte[] originalBaseBytes = File.ReadAllBytes(sourceExe);

        var firstConfig = new EmbeddedClientConfig
        {
            ServerUrl = "wss://relay-one.atocam.app/ws",
            UpdateManifestUrl = "https://relay-one.atocam.app/update/manifest.json",
            CompanyName = "Birinci Firma A.Ş."
        };

        string stampedPath = Path.Combine(_tempRoot, "restamp.exe");
        EmbeddedConfigTrailer.StampExecutable(sourceExe, stampedPath, firstConfig);
        long firstStampedLength = new FileInfo(stampedPath).Length;

        // Re-stamp in-place with the exact same config -> length must stay identical
        EmbeddedConfigTrailer.StampExecutable(stampedPath, stampedPath, firstConfig);
        long repeatSameLength = new FileInfo(stampedPath).Length;
        Assert.Equal(firstStampedLength, repeatSameLength);

        // Re-stamp in-place with a different config -> replaces trailer cleanly without stacking
        var secondConfig = new EmbeddedClientConfig
        {
            ServerUrl = "wss://relay-two.atocam.app/ws",
            UpdateManifestUrl = "https://relay-two.atocam.app/v2/manifest.json",
            CompanyName = "İkinci Şirket Ltd."
        };

        string reStampedOut = Path.Combine(_tempRoot, "restamp-second.exe");
        EmbeddedConfigTrailer.StampExecutable(stampedPath, reStampedOut, secondConfig);

        using (var fs = new FileStream(reStampedOut, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(baseLength, EmbeddedConfigTrailer.GetBaseLengthWithoutTrailer(fs));
        }

        // Re-stamping again with secondConfig yields identical byte length
        EmbeddedConfigTrailer.StampExecutable(reStampedOut, reStampedOut, secondConfig);
        long secondStampedLength = new FileInfo(reStampedOut).Length;

        string freshFromBase = Path.Combine(_tempRoot, "fresh-second.exe");
        EmbeddedConfigTrailer.StampExecutable(sourceExe, freshFromBase, secondConfig);
        Assert.Equal(new FileInfo(freshFromBase).Length, secondStampedLength);

        // Verify base bytes before the trailer were preserved verbatim
        byte[] reStampedBaseBytes = File.ReadAllBytes(reStampedOut)[..(int)baseLength];
        Assert.Equal(originalBaseBytes, reStampedBaseBytes);

        Assert.True(EmbeddedConfigTrailer.TryReadFromFile(reStampedOut, out var actual));
        Assert.NotNull(actual);
        Assert.Equal(secondConfig.ServerUrl, actual.ServerUrl);
        Assert.Equal(secondConfig.UpdateManifestUrl, actual.UpdateManifestUrl);
        Assert.Equal(secondConfig.CompanyName, actual.CompanyName);
    }

    [Fact]
    public void CreateCustomerZipPackage_CreatesValidArchiveWithStampedExeServerJsonAndTurkishGuide()
    {
        string sourceExe = CreateDummyExecutable("template.exe", 5000);
        string zipPath = Path.Combine(_tempRoot, "AtoRemoteSupport-Musteri.zip");

        var config = new EmbeddedClientConfig
        {
            ServerUrl = "wss://musteri.atocam.app/ws",
            UpdateManifestUrl = "https://musteri.atocam.app/update/manifest.json",
            CompanyName = "Güneş Teknoloji Çözümleri"
        };

        EmbeddedConfigTrailer.CreateCustomerZipPackage(sourceExe, zipPath, config);

        Assert.True(File.Exists(zipPath));

        string extractDir = Path.Combine(_tempRoot, "extracted");
        ZipFile.ExtractToDirectory(zipPath, extractDir);

        string exePath = Path.Combine(extractDir, "AtoRemoteSupport.exe");
        string serverJsonPath = Path.Combine(extractDir, "server.json");
        string guidePath = Path.Combine(extractDir, "KULLANIM.txt");

        Assert.True(File.Exists(exePath));
        Assert.True(File.Exists(serverJsonPath));
        Assert.True(File.Exists(guidePath));

        // Embedded trailer inside extracted AtoRemoteSupport.exe must be readable and match config
        Assert.True(EmbeddedConfigTrailer.TryReadFromFile(exePath, out var embedded));
        Assert.NotNull(embedded);
        Assert.Equal(config.ServerUrl, embedded.ServerUrl);
        Assert.Equal(config.UpdateManifestUrl, embedded.UpdateManifestUrl);
        Assert.Equal(config.CompanyName, embedded.CompanyName);

        // server.json must be valid JSON matching URLs
        var serverJson = JsonSerializer.Deserialize<BundledServerConfig>(File.ReadAllText(serverJsonPath, Encoding.UTF8));
        Assert.NotNull(serverJson);
        Assert.Equal(config.ServerUrl, serverJson.ServerUrl);
        Assert.Equal(config.UpdateManifestUrl, serverJson.UpdateManifestUrl);

        // KULLANIM.txt must be readable UTF-8 Turkish text mentioning the company and QuickSupport usage
        string guideText = File.ReadAllText(guidePath, Encoding.UTF8);
        Assert.Contains("Güneş Teknoloji Çözümleri", guideText);
        Assert.Contains("QuickSupport", guideText);
        Assert.Contains("Bu Bilgisayara Kur (Servis + UAC)", guideText);
    }

    [Fact]
    public void MigrateConfigToMachine_PreservesDeviceIdentityAndAppliesEmbeddedUrls_InIsolatedTempDirs()
    {
        string sourceUserDir = Path.Combine(_tempRoot, "user-config");
        string sourceExeDir = Path.Combine(_tempRoot, "source-exe");
        string isolatedMachineDir = Path.Combine(_tempRoot, "isolated-machine-config");
        Directory.CreateDirectory(sourceUserDir);
        Directory.CreateDirectory(sourceExeDir);

        string sourceConfigPath = Path.Combine(sourceUserDir, "client.json");
        var existingUserConfig = new ClientConfig
        {
            DeviceId = "987654321",
            ServerUrl = "wss://old-server.example.com/ws",
            UseFixedPassword = true,
            FixedPassword = "SabitSifre42!",
            CustomerName = "Ömer Faruk Şahin",
            UpdateManifestUrl = "https://old-server.example.com/manifest.json"
        };
        File.WriteAllText(sourceConfigPath, JsonSerializer.Serialize(existingUserConfig), Encoding.UTF8);

        string baseExe = CreateDummyExecutable("base-client.exe", 4096);
        string stampedSourceExe = Path.Combine(sourceExeDir, "AtoRemoteSupport.exe");
        EmbeddedConfigTrailer.StampExecutable(baseExe, stampedSourceExe, new EmbeddedClientConfig
        {
            ServerUrl = "wss://new-prod.atocam.app/ws",
            UpdateManifestUrl = "https://new-prod.atocam.app/update/manifest.json",
            CompanyName = "Atölye Destek"
        });

        bool migrated = ClientConfig.MigrateConfigToMachine(
            sourceConfigPath,
            stampedSourceExe,
            machineConfigDirOverride: isolatedMachineDir);

        Assert.True(migrated);

        string targetMachineConfigPath = Path.Combine(isolatedMachineDir, "client.json");
        Assert.True(File.Exists(targetMachineConfigPath));

        var migratedCfg = JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(targetMachineConfigPath, Encoding.UTF8));
        Assert.NotNull(migratedCfg);
        Assert.Equal("987654321", migratedCfg.DeviceId);
        Assert.True(migratedCfg.UseFixedPassword);
        Assert.Equal("SabitSifre42!", migratedCfg.FixedPassword);
        Assert.Equal("Ömer Faruk Şahin", migratedCfg.CustomerName);
        Assert.Equal("wss://new-prod.atocam.app/ws", migratedCfg.ServerUrl);
        Assert.Equal("https://new-prod.atocam.app/update/manifest.json", migratedCfg.UpdateManifestUrl);
    }

    private string CreateDummyExecutable(string fileName, int byteCount)
    {
        string path = Path.Combine(_tempRoot, fileName);
        byte[] data = new byte[byteCount];
        // MZ header prefix + deterministic pseudo-random content
        data[0] = (byte)'M';
        data[1] = (byte)'Z';
        for (int i = 2; i < data.Length; i++)
            data[i] = (byte)((i * 31 + 17) & 0xFF);
        File.WriteAllBytes(path, data);
        return path;
    }
}
