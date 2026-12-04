using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HizliBaglan.Core.Updates;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class UpdateServiceTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    [Fact]
    public void SemVer_ParsingAndComparison_Works()
    {
        Assert.True(UpdateService.IsNewerVersion("1.0.0", "1.1.0"));
        Assert.False(UpdateService.IsNewerVersion("1.1.0", "1.0.0"));

        Assert.Equal(UpdateService.ParseSemVer("v1.1.0+abc"), UpdateService.ParseSemVer("1.1.0"));
        Assert.False(UpdateService.IsNewerVersion("1.1.0", "v1.1.0+abc"));
        Assert.False(UpdateService.IsNewerVersion("v1.1.0+abc", "1.1.0"));

        Assert.True(UpdateService.IsNewerVersion("1.1.9", "1.2.0"));
        Assert.False(UpdateService.IsNewerVersion("1.2.0", "1.1.9"));

        // Pre-release vs stable
        Assert.True(UpdateService.IsNewerVersion("1.1.0-beta.1", "1.1.0"));
        Assert.False(UpdateService.IsNewerVersion("1.1.0", "1.1.0-beta.1"));
    }

    [Fact]
    public async Task CheckForUpdate_ParsesManifestAndResolvesRelativeUrls()
    {
        var manifestObj = new
        {
            version = "1.2.0",
            notes = "Sohbet ve fare hakemi iyileştirmeleri",
            mandatory = true,
            client = new
            {
                url = "/update/files/AtoRemoteSupport.exe",
                sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                fileName = "AtoRemoteSupport.exe"
            },
            technician = new
            {
                url = "files/AtoRemoteSupport.Panel.exe",
                sha256 = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210",
                fileName = "AtoRemoteSupport.Panel.exe"
            }
        };
        string json = JsonSerializer.Serialize(manifestObj);

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
        using var service = new UpdateService(http);

        const string manifestUrl = "https://updates.example.com/update/manifest.json";

        UpdateCheckResult clientRes = await service.CheckForUpdateAsync(manifestUrl, "1.1.0", isTechnician: false);
        Assert.True(clientRes.IsUpdateAvailable);
        Assert.Equal("1.1.0", clientRes.CurrentVersion);
        Assert.Equal("1.2.0", clientRes.LatestVersion);
        Assert.True(clientRes.Mandatory);
        Assert.NotNull(clientRes.Artifact);
        Assert.Equal("AtoRemoteSupport.exe", clientRes.Artifact!.FileName);
        Assert.Equal(
            "https://updates.example.com/update/files/AtoRemoteSupport.exe",
            UpdateService.ResolveArtifactUrl(clientRes.Artifact.Url, manifestUrl));

        UpdateCheckResult techRes = await service.CheckForUpdateAsync(manifestUrl, "1.1.0", isTechnician: true);
        Assert.True(techRes.IsUpdateAvailable);
        Assert.NotNull(techRes.Artifact);
        Assert.Equal(
            "https://updates.example.com/update/files/AtoRemoteSupport.Panel.exe",
            UpdateService.ResolveArtifactUrl(techRes.Artifact!.Url, manifestUrl));
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_PassesOnValidSha256_AndDeletesTamperedFile()
    {
        byte[] validPayload = Encoding.UTF8.GetBytes("AtoRemoteSupport-Valid-Binary-1.2.0");
        string expectedSha = Convert.ToHexString(SHA256.HashData(validPayload)).ToLowerInvariant();

        string uniqueName = $"test-update-{Guid.NewGuid():N}.bin";
        string expectedStagedPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AtoRemoteSupport",
            "updates",
            uniqueName);

        try
        {
            // 1. Valid SHA-256 passes and keeps staged file
            using (var validHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(validPayload)
            }))
            using (var validHttp = new HttpClient(validHandler))
            using (var validService = new UpdateService(validHttp))
            {
                var artifact = new UpdateArtifact
                {
                    Url = "/update/files/" + uniqueName,
                    Sha256 = expectedSha,
                    FileName = uniqueName
                };

                string staged = await validService.DownloadAndVerifyAsync(artifact, "https://updates.example.com/update/manifest.json");
                Assert.Equal(expectedStagedPath, staged);
                Assert.True(File.Exists(staged));
                Assert.True(UpdateService.VerifyFileSha256(staged, expectedSha));
                Assert.Equal(expectedSha, UpdateService.ComputeSha256Hex(staged));
            }

            if (File.Exists(expectedStagedPath))
                File.Delete(expectedStagedPath);

            // 2. Tampered payload fails verification AND deletes staged file
            byte[] tamperedPayload = Encoding.UTF8.GetBytes("AtoRemoteSupport-TAMPERED-Binary");
            using (var badHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(tamperedPayload)
            }))
            using (var badHttp = new HttpClient(badHandler))
            using (var badService = new UpdateService(badHttp))
            {
                var artifact = new UpdateArtifact
                {
                    Url = "/update/files/" + uniqueName,
                    Sha256 = expectedSha,
                    FileName = uniqueName
                };

                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    badService.DownloadAndVerifyAsync(artifact, "https://updates.example.com/update/manifest.json"));

                Assert.False(File.Exists(expectedStagedPath));
            }
        }
        finally
        {
            if (File.Exists(expectedStagedPath))
                File.Delete(expectedStagedPath);
        }
    }

    [Fact]
    public void CreateApplyUpdateScript_GeneratesBatchWithPidWaitAndBakRollback()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanUpdateScriptTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string stagedExe = Path.Combine(tempRoot, "staged", "AtoRemoteSupport.exe");
            string targetExe = Path.Combine(tempRoot, "app", "AtoRemoteSupport.exe");
            const int pid = 42424;

            string scriptPath = UpdateService.CreateApplyUpdateScript(stagedExe, targetExe, pid);
            Assert.True(File.Exists(scriptPath));
            Assert.EndsWith(".cmd", scriptPath, StringComparison.OrdinalIgnoreCase);

            string content = File.ReadAllText(scriptPath);
            Assert.Contains($"PID eq {pid}", content);
            Assert.Contains("tasklist", content);
            Assert.Contains(".bak", content);
            Assert.Contains("move /y \"%TARGET%\" \"%BACKUP%\"", content);
            Assert.Contains("copy /y \"%STAGED%\" \"%TARGET%\"", content);
            Assert.Contains("move /y \"%BACKUP%\" \"%TARGET%\"", content);
            Assert.Contains($"set \"STAGED={Path.GetFullPath(stagedExe)}\"", content);
            Assert.Contains($"set \"TARGET={Path.GetFullPath(targetExe)}\"", content);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
