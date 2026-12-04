using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Relay;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Transport;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class RelayEndToEndTests
{
    private static async Task<(ClientWebSocket Ws, WebSocketChannel Channel)> ConnectWsAsync(int port)
    {
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None);
        var ch = new WebSocketChannel(ws);
        ch.Start();
        return (ws, ch);
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsOkJson()
    {
        await using var relay = new RelayServer("127.0.0.1", 0, "secret-key");
        relay.Start();

        using var http = new HttpClient();
        var resp = await http.GetAsync($"http://127.0.0.1:{relay.ListeningPort}/health");
        resp.EnsureSuccessStatusCode();
        string body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("AtoRemoteSupport.Relay", body);
    }

    [Fact]
    public async Task PasswordAuth_RejectsWrongPassword_AndAcceptsValidPassword()
    {
        const string techKey = "tech-master-123";
        const string hostPassword = "PASS99";
        await using var relay = new RelayServer("127.0.0.1", 0, techKey);
        relay.Start();

        var (hostWs, hostCh) = await ConnectWsAsync(relay.ListeningPort);
        var (techWs, techCh) = await ConnectWsAsync(relay.ListeningPort);

        var hostAckTcs = new TaskCompletionSource<bool>();
        var techAckTcs = new TaskCompletionSource<bool>();
        var sessionResTcs = new TaskCompletionSource<(uint Sid, bool Accepted, string Msg)>();

        hostCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.RegisterHostAck)
                hostAckTcs.TrySetResult(PacketCodec.ReadRegisterHostAck(payload.Span).Accepted);
            else if (type == PacketType.IncomingSession)
            {
                var (sid, reqId, _, _) = PacketCodec.ReadIncomingSession(payload.Span);
                byte[] salt = AuthCrypto.GenerateSalt();
                byte[] nonce = AuthCrypto.GenerateNonce();
                byte[] expected = AuthCrypto.ComputeChallengeHmac(AuthCrypto.ComputePasswordKey(hostPassword, salt), nonce);
                hostCh.PacketReceived += (t2, p2, _) =>
                {
                    if (t2 == PacketType.AuthResponse)
                    {
                        var (s2, hmac) = PacketCodec.ReadAuthResponse(p2.Span);
                        if (s2 == sid)
                        {
                            bool ok = AuthCrypto.VerifyHmac(expected, hmac);
                            hostCh.Enqueue(PacketCodec.BuildSessionResult(sid, reqId, ok, ok ? "OK" : "Bad", [], "HOST-PC"));
                        }
                    }
                    return Task.CompletedTask;
                };
                hostCh.Enqueue(PacketCodec.BuildAuthChallenge(sid, salt, nonce));
            }
            return Task.CompletedTask;
        };

        string currentAttemptPwd = "WRONG1";
        techCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.RegisterTechnicianAck)
                techAckTcs.TrySetResult(PacketCodec.ReadRegisterTechnicianAck(payload.Span).Accepted);
            else if (type == PacketType.AuthChallenge)
            {
                var (sid, salt, nonce) = PacketCodec.ReadAuthChallenge(payload.Span);
                byte[] hmac = AuthCrypto.ComputeChallengeHmac(AuthCrypto.ComputePasswordKey(currentAttemptPwd, salt), nonce);
                techCh.Enqueue(PacketCodec.BuildAuthResponse(sid, hmac));
            }
            else if (type == PacketType.SessionResult)
            {
                var res = PacketCodec.ReadSessionResult(payload.Span);
                sessionResTcs.TrySetResult((res.SessionId, res.Accepted, res.Message));
            }
            return Task.CompletedTask;
        };

        hostCh.Enqueue(PacketCodec.BuildRegisterHost("111222333", "HOST-PC", "Ali"));
        techCh.Enqueue(PacketCodec.BuildRegisterTechnician(techKey, "Harun"));
        Assert.True(await hostAckTcs.Task);
        Assert.True(await techAckTcs.Task);

        // 1. Wrong password -> rejected
        techCh.Enqueue(PacketCodec.BuildConnectRequest(1, "111222333", ConnectMode.Password));
        var badRes = await sessionResTcs.Task;
        Assert.False(badRes.Accepted);

        // 2. Correct password -> accepted
        sessionResTcs = new TaskCompletionSource<(uint, bool, string)>();
        currentAttemptPwd = hostPassword;
        techCh.Enqueue(PacketCodec.BuildConnectRequest(2, "111222333", ConnectMode.Password));
        var okRes = await sessionResTcs.Task;
        Assert.True(okRes.Accepted);

        await hostCh.DisposeAsync();
        await techCh.DisposeAsync();
        hostWs.Dispose();
        techWs.Dispose();
    }

    [Fact]
    public async Task ServiceCall_DirectConnect_WorksWithoutPassword_AndTransfersVideoAndFile()
    {
        const string techKey = "tech-master-456";
        await using var relay = new RelayServer("127.0.0.1", 0, techKey);
        relay.Start();

        var (hostWs, hostCh) = await ConnectWsAsync(relay.ListeningPort);
        var (techWs, techCh) = await ConnectWsAsync(relay.ListeningPort);

        var serviceCallReceived = new TaskCompletionSource<List<ServiceCallEntry>>();
        var sessionAccepted = new TaskCompletionSource<uint>();
        var videoReceived = new TaskCompletionSource<VideoFrameData>();
        var fileCompleteReceived = new TaskCompletionSource<(byte[] Data, byte[] Sha)>();
        var fileChunks = new MemoryStream();

        hostCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.IncomingSession)
            {
                var (sid, reqId, _, mode) = PacketCodec.ReadIncomingSession(payload.Span);
                Assert.Equal(ConnectMode.DirectServiceCall, mode);
                hostCh.Enqueue(PacketCodec.BuildSessionResult(sid, reqId, true, "Direkt kabul", [new MonitorInfo(0, "Ekran 1", 1920, 1080, true)], "MUSTERI-PC"));
            }
            return Task.CompletedTask;
        };

        techCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.ServiceCallListUpdate)
            {
                var list = PacketCodec.ReadServiceCallListUpdate(payload.Span);
                if (list.Count > 0) serviceCallReceived.TrySetResult(list);
            }
            else if (type == PacketType.SessionResult)
            {
                var res = PacketCodec.ReadSessionResult(payload.Span);
                if (res.Accepted) sessionAccepted.TrySetResult(res.SessionId);
            }
            else if (type == PacketType.VideoFrame)
            {
                videoReceived.TrySetResult(PacketCodec.ReadVideoFrame(payload.Span));
            }
            else if (type == PacketType.FileTransferChunk)
            {
                var (_, _, _, data) = PacketCodec.ReadFileTransferChunk(payload.Span);
                fileChunks.Write(data, 0, data.Length);
            }
            else if (type == PacketType.FileTransferComplete)
            {
                var (_, _, sha) = PacketCodec.ReadFileTransferComplete(payload.Span);
                fileCompleteReceived.TrySetResult((fileChunks.ToArray(), sha));
            }
            return Task.CompletedTask;
        };

        hostCh.Enqueue(PacketCodec.BuildRegisterHost("987654321", "MUSTERI-PC", "Mehmet"));
        techCh.Enqueue(PacketCodec.BuildRegisterTechnician(techKey, "Harun"));
        await Task.Delay(100);

        // Customer creates service call
        hostCh.Enqueue(PacketCodec.BuildServiceCallCreate("Mehmet Bey", "Muhasebe hata veriyor"));
        var calls = await serviceCallReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(calls);
        Assert.Equal("987654321", calls[0].DeviceId);

        // Technician connects directly without password or confirmation prompt
        techCh.Enqueue(PacketCodec.BuildConnectRequest(10, "987654321", ConnectMode.DirectServiceCall));
        uint sid = await sessionAccepted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Relay routes video frame + chunked file transfer
        hostCh.Enqueue(PacketCodec.BuildVideoFrame(sid, 1, 1280, 720, 0, true, [new EncodedTile(0, 0, 64, 64, TileEncoding.Solid, [1, 2, 3, 255])]), SendPriority.Normal);
        var vf = await videoReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1280, vf.Width);
        Assert.Single(vf.Tiles);

        byte[] testFile = new byte[100_000];
        RandomNumberGenerator.Fill(testFile);
        byte[] expectedSha = SHA256.HashData(testFile);

        hostCh.Enqueue(PacketCodec.BuildFileTransferStart(sid, 1, 1, FileTransferPurpose.ClipboardPaste, "test.bin", testFile.Length, false), SendPriority.Low);
        hostCh.Enqueue(PacketCodec.BuildFileTransferChunk(sid, 1, 0, testFile.AsSpan(0, 65536)), SendPriority.Low);
        hostCh.Enqueue(PacketCodec.BuildFileTransferChunk(sid, 1, 65536, testFile.AsSpan(65536)), SendPriority.Low);
        hostCh.Enqueue(PacketCodec.BuildFileTransferComplete(sid, 1, expectedSha), SendPriority.Low);

        var (receivedBytes, receivedSha) = await fileCompleteReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expectedSha, receivedSha);
        Assert.Equal(testFile, receivedBytes);

        // Cancel service call -> future direct connect must fail
        hostCh.Enqueue(PacketCodec.BuildServiceCallCancel());
        await Task.Delay(100);

        var rejectedTcs = new TaskCompletionSource<bool>();
        techCh.PacketReceived += (t, p, _) =>
        {
            if (t == PacketType.SessionResult)
                rejectedTcs.TrySetResult(PacketCodec.ReadSessionResult(p.Span).Accepted);
            return Task.CompletedTask;
        };
        techCh.Enqueue(PacketCodec.BuildConnectRequest(11, "987654321", ConnectMode.DirectServiceCall));
        Assert.False(await rejectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        await hostCh.DisposeAsync();
        await techCh.DisposeAsync();
        hostWs.Dispose();
        techWs.Dispose();
    }

    [Fact]
    public async Task ChatAndScreenNudge_RelayRouting_WorksAndBlocksHostToTechNudge()
    {
        const string techKey = "tech-chat-nudge-key";
        await using var relay = new RelayServer("127.0.0.1", 0, techKey);
        relay.Start();

        var (hostWs, hostCh) = await ConnectWsAsync(relay.ListeningPort);
        var (techWs, techCh) = await ConnectWsAsync(relay.ListeningPort);

        var hostAckTcs = new TaskCompletionSource<bool>();
        var techAckTcs = new TaskCompletionSource<bool>();
        var sessionAccepted = new TaskCompletionSource<uint>();
        var hostReceivedChat = new TaskCompletionSource<(uint Sid, string Sender, string Text, long Ts)>();
        var techReceivedChat = new TaskCompletionSource<(uint Sid, string Sender, string Text, long Ts)>();
        var hostReceivedNudge = new TaskCompletionSource<(uint Sid, string Sender)>();
        var techReceivedNudge = new TaskCompletionSource<(uint Sid, string Sender)>();

        hostCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.RegisterHostAck)
                hostAckTcs.TrySetResult(PacketCodec.ReadRegisterHostAck(payload.Span).Accepted);
            else if (type == PacketType.IncomingSession)
            {
                var (sid, reqId, _, _) = PacketCodec.ReadIncomingSession(payload.Span);
                hostCh.Enqueue(PacketCodec.BuildSessionResult(sid, reqId, true, "OK", [new MonitorInfo(0, "Ekran 1", 1920, 1080, true)], "MUSTERI-PC"));
            }
            else if (type == PacketType.ChatMessage)
                hostReceivedChat.TrySetResult(PacketCodec.ReadChatMessage(payload.Span));
            else if (type == PacketType.ScreenNudge)
                hostReceivedNudge.TrySetResult(PacketCodec.ReadScreenNudge(payload.Span));
            return Task.CompletedTask;
        };

        techCh.PacketReceived += (type, payload, _) =>
        {
            if (type == PacketType.RegisterTechnicianAck)
                techAckTcs.TrySetResult(PacketCodec.ReadRegisterTechnicianAck(payload.Span).Accepted);
            else if (type == PacketType.SessionResult)
            {
                var res = PacketCodec.ReadSessionResult(payload.Span);
                if (res.Accepted) sessionAccepted.TrySetResult(res.SessionId);
            }
            else if (type == PacketType.ChatMessage)
                techReceivedChat.TrySetResult(PacketCodec.ReadChatMessage(payload.Span));
            else if (type == PacketType.ScreenNudge)
                techReceivedNudge.TrySetResult(PacketCodec.ReadScreenNudge(payload.Span));
            return Task.CompletedTask;
        };

        hostCh.Enqueue(PacketCodec.BuildRegisterHost("555666777", "MUSTERI-PC", "Ayşe"));
        techCh.Enqueue(PacketCodec.BuildRegisterTechnician(techKey, "Harun"));
        Assert.True(await hostAckTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await techAckTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // Direct service call session for fast authenticated session setup
        hostCh.Enqueue(PacketCodec.BuildServiceCallCreate("Ayşe Hanım", "Sohbet testi"));
        await Task.Delay(100);
        techCh.Enqueue(PacketCodec.BuildConnectRequest(20, "555666777", ConnectMode.DirectServiceCall));
        uint sid = await sessionAccepted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 1. Tech -> Host ChatMessage
        const long t1 = 1764825600001L;
        techCh.Enqueue(PacketCodec.BuildChatMessage(sid, "Harun", "Merhaba Ayşe Hanım, bağlandım. ğüşıöç", t1), SendPriority.High);
        var hostChat = await hostReceivedChat.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sid, hostChat.Sid);
        Assert.Equal("Harun", hostChat.Sender);
        Assert.Equal("Merhaba Ayşe Hanım, bağlandım. ğüşıöç", hostChat.Text);
        Assert.Equal(t1, hostChat.Ts);

        // 2. Host -> Tech ChatMessage
        const long t2 = 1764825600002L;
        hostCh.Enqueue(PacketCodec.BuildChatMessage(sid, "Ayşe", "Teşekkürler, bekliyorum ĞÜŞİÖÇ!", t2), SendPriority.High);
        var techChat = await techReceivedChat.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sid, techChat.Sid);
        Assert.Equal("Ayşe", techChat.Sender);
        Assert.Equal("Teşekkürler, bekliyorum ĞÜŞİÖÇ!", techChat.Text);
        Assert.Equal(t2, techChat.Ts);

        // 3. Tech -> Host ScreenNudge delivered
        techCh.Enqueue(PacketCodec.BuildScreenNudge(sid, "Harun"), SendPriority.High);
        var nudge = await hostReceivedNudge.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sid, nudge.Sid);
        Assert.Equal("Harun", nudge.Sender);

        // 4. Host -> Tech ScreenNudge silently rejected by RelayServer
        hostCh.Enqueue(PacketCodec.BuildScreenNudge(sid, "Ayşe"), SendPriority.High);
        var completed = await Task.WhenAny(techReceivedNudge.Task, Task.Delay(350));
        Assert.NotSame(techReceivedNudge.Task, completed);
        Assert.False(techReceivedNudge.Task.IsCompleted);

        await hostCh.DisposeAsync();
        await techCh.DisposeAsync();
        hostWs.Dispose();
        techWs.Dispose();
    }

    [Fact]
    public async Task UpdateHttpEndpoints_ServeManifestAndFiles_AndRejectTraversal()
    {
        string updatesRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanRelayUpdates_{Guid.NewGuid():N}");
        string secretOutside = Path.Combine(Path.GetTempPath(), $"HizliBaglanSecret_{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(updatesRoot);

        try
        {
            string manifestJson = "{\"version\":\"1.2.0\",\"notes\":\"Test\"}";
            await File.WriteAllTextAsync(Path.Combine(updatesRoot, "manifest.json"), manifestJson);

            byte[] sampleBytes = new byte[4096];
            RandomNumberGenerator.Fill(sampleBytes);
            await File.WriteAllBytesAsync(Path.Combine(updatesRoot, "sample.bin"), sampleBytes);
            await File.WriteAllTextAsync(secretOutside, "TOP_SECRET");

            await using var relay = new RelayServer("127.0.0.1", 0, "update-test-key")
            {
                UpdatesDirectory = updatesRoot
            };
            relay.Start();

            using var http = new HttpClient();
            string baseUrl = $"http://127.0.0.1:{relay.ListeningPort}";

            // 1. /update/manifest.json -> 200 OK + application/json
            using var manifestResp = await http.GetAsync($"{baseUrl}/update/manifest.json");
            Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);
            Assert.Equal("application/json", manifestResp.Content.Headers.ContentType?.MediaType);
            Assert.Equal(manifestJson, await manifestResp.Content.ReadAsStringAsync());

            // 2. /update/files/sample.bin -> 200 OK + application/octet-stream + exact bytes
            using var fileResp = await http.GetAsync($"{baseUrl}/update/files/sample.bin");
            Assert.Equal(HttpStatusCode.OK, fileResp.StatusCode);
            Assert.Equal("application/octet-stream", fileResp.Content.Headers.ContentType?.MediaType);
            Assert.Equal(sampleBytes, await fileResp.Content.ReadAsByteArrayAsync());

            // 3. Missing file -> 404 Not Found
            using var missingResp = await http.GetAsync($"{baseUrl}/update/files/does-not-exist.bin");
            Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);

            // 4. Path traversal -> 400 Bad Request (raw TCP so URI normalization doesn't rewrite "..")
            Assert.StartsWith("HTTP/1.1 400", await SendRawHttpGetAsync(relay.ListeningPort, "/update/files/..%2Fsecret.txt"));
            Assert.StartsWith("HTTP/1.1 400", await SendRawHttpGetAsync(relay.ListeningPort, "/update/files/../secret.txt"));
            Assert.StartsWith("HTTP/1.1 400", await SendRawHttpGetAsync(relay.ListeningPort, "/update/files/..\\secret.txt"));
        }
        finally
        {
            if (Directory.Exists(updatesRoot))
                Directory.Delete(updatesRoot, recursive: true);
            if (File.Exists(secretOutside))
                File.Delete(secretOutside);
        }
    }

    [Fact]
    public async Task DirectDownloadMultiRequest_RoutesBatchInfoFilesAndComplete_WithoutClipboardBatchReady()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanMultiDl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            byte[] file1Bytes = new byte[70_000];
            byte[] file2Bytes = Encoding.UTF8.GetBytes("İkinci dosya içeriği — Türkçe UTF-8!");
            RandomNumberGenerator.Fill(file1Bytes);

            string file1Path = Path.Combine(tempRoot, "arsiv.bin");
            string file2Path = Path.Combine(tempRoot, "notlar.txt");
            await File.WriteAllBytesAsync(file1Path, file1Bytes);
            await File.WriteAllBytesAsync(file2Path, file2Bytes);

            long expectedTotalBytes = file1Bytes.Length + file2Bytes.Length;
            const uint expectedBatchId = 42;

            await using var relay = new RelayServer("127.0.0.1", 0, "multi-dl-key");
            relay.Start();

            var (hostWs, hostCh, techWs, techCh, sid) = await EstablishDirectSessionAsync(
                relay.ListeningPort, "multi-dl-key", "333444555", "HOST-DL");

            var hostReceivedMultiReq = new TaskCompletionSource<(uint Sid, uint BatchId, List<string> Paths)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var batchInfoTcs = new TaskCompletionSource<(uint BatchId, FileTransferPurpose Purpose, long TotalBytes, int FileCount)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var batchCompleteTcs = new TaskCompletionSource<(uint BatchId, FileTransferPurpose Purpose, bool Cancelled)>(TaskCreationOptions.RunContinuationsAsynchronously);

            var incomingBuffers = new ConcurrentDictionary<uint, (string RelPath, MemoryStream Buffer)>();
            var completedFiles = new ConcurrentDictionary<string, (byte[] Data, byte[] ExpectedSha, byte[] ActualSha)>();
            int clipboardBatchReadyCount = 0;

            hostCh.PacketReceived += (type, payload, rawFrame) =>
            {
                if (type == PacketType.DirectDownloadMultiRequest)
                {
                    var req = PacketCodec.ReadDirectDownloadMultiRequest(payload.Span);
                    hostReceivedMultiReq.TrySetResult(req);

                    _ = Task.Run(async () =>
                    {
                        var sourceFiles = new[]
                        {
                            (RelPath: Path.GetFileName(req.RemotePaths[0]), Bytes: await File.ReadAllBytesAsync(req.RemotePaths[0])),
                            (RelPath: Path.GetFileName(req.RemotePaths[1]), Bytes: await File.ReadAllBytesAsync(req.RemotePaths[1]))
                        };

                        long total = sourceFiles.Sum(f => (long)f.Bytes.Length);
                        hostCh.Enqueue(
                            PacketCodec.BuildTransferBatchInfo(sid, req.BatchId, FileTransferPurpose.DirectDownload, total, sourceFiles.Length),
                            SendPriority.Low);

                        uint nextFileId = 1;
                        foreach (var f in sourceFiles)
                        {
                            uint fid = nextFileId++;
                            hostCh.Enqueue(
                                PacketCodec.BuildFileTransferStart(sid, req.BatchId, fid, FileTransferPurpose.DirectDownload, f.RelPath, f.Bytes.Length, false),
                                SendPriority.Low);

                            const int chunkSize = 32768;
                            for (int offset = 0; offset < f.Bytes.Length; offset += chunkSize)
                            {
                                int len = Math.Min(chunkSize, f.Bytes.Length - offset);
                                hostCh.Enqueue(
                                    PacketCodec.BuildFileTransferChunk(sid, fid, offset, f.Bytes.AsSpan(offset, len)),
                                    SendPriority.Low);
                            }

                            hostCh.Enqueue(
                                PacketCodec.BuildFileTransferComplete(sid, fid, SHA256.HashData(f.Bytes)),
                                SendPriority.Low);
                        }

                        hostCh.Enqueue(
                            PacketCodec.BuildTransferBatchComplete(sid, req.BatchId, FileTransferPurpose.DirectDownload, cancelled: false),
                            SendPriority.Low);
                    });
                }
                return Task.CompletedTask;
            };

            techCh.PacketReceived += (type, payload, _) =>
            {
                switch (type)
                {
                    case PacketType.TransferBatchInfo:
                    {
                        var (_, bid, purpose, totalBytes, fileCount) = PacketCodec.ReadTransferBatchInfo(payload.Span);
                        batchInfoTcs.TrySetResult((bid, purpose, totalBytes, fileCount));
                        break;
                    }
                    case PacketType.FileTransferStart:
                    {
                        var (_, _, fid, _, relPath, _, _, _) = PacketCodec.ReadFileTransferStart(payload.Span);
                        incomingBuffers[fid] = (relPath, new MemoryStream());
                        break;
                    }
                    case PacketType.FileTransferChunk:
                    {
                        var (_, fid, offset, data) = PacketCodec.ReadFileTransferChunk(payload.Span);
                        if (incomingBuffers.TryGetValue(fid, out var entry))
                        {
                            if (entry.Buffer.Position != offset)
                                entry.Buffer.Seek(offset, SeekOrigin.Begin);
                            entry.Buffer.Write(data, 0, data.Length);
                        }
                        break;
                    }
                    case PacketType.FileTransferComplete:
                    {
                        var (_, fid, expectedSha) = PacketCodec.ReadFileTransferComplete(payload.Span);
                        if (incomingBuffers.TryRemove(fid, out var entry))
                        {
                            byte[] bytes = entry.Buffer.ToArray();
                            entry.Buffer.Dispose();
                            completedFiles[entry.RelPath] = (bytes, expectedSha, SHA256.HashData(bytes));
                        }
                        break;
                    }
                    case PacketType.ClipboardBatchReady:
                        Interlocked.Increment(ref clipboardBatchReadyCount);
                        break;
                    case PacketType.TransferBatchComplete:
                    {
                        var (_, bid, purpose, cancelled) = PacketCodec.ReadTransferBatchComplete(payload.Span);
                        batchCompleteTcs.TrySetResult((bid, purpose, cancelled));
                        break;
                    }
                }
                return Task.CompletedTask;
            };

            techCh.Enqueue(
                PacketCodec.BuildDirectDownloadMultiRequest(sid, expectedBatchId, [file1Path, file2Path]),
                SendPriority.High);

            var reqInfo = await hostReceivedMultiReq.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(sid, reqInfo.Sid);
            Assert.Equal(expectedBatchId, reqInfo.BatchId);
            Assert.Equal([file1Path, file2Path], reqInfo.Paths);

            var batchInfo = await batchInfoTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expectedBatchId, batchInfo.BatchId);
            Assert.Equal(FileTransferPurpose.DirectDownload, batchInfo.Purpose);
            Assert.Equal(expectedTotalBytes, batchInfo.TotalBytes);
            Assert.Equal(2, batchInfo.FileCount);

            var batchComplete = await batchCompleteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expectedBatchId, batchComplete.BatchId);
            Assert.Equal(FileTransferPurpose.DirectDownload, batchComplete.Purpose);
            Assert.False(batchComplete.Cancelled);

            // Allow a brief window to ensure no delayed ClipboardBatchReady arrives
            await Task.Delay(150);
            Assert.Equal(0, Volatile.Read(ref clipboardBatchReadyCount));

            Assert.Equal(2, completedFiles.Count);
            Assert.Equal(file1Bytes, completedFiles["arsiv.bin"].Data);
            Assert.Equal(completedFiles["arsiv.bin"].ExpectedSha, completedFiles["arsiv.bin"].ActualSha);
            Assert.Equal(file2Bytes, completedFiles["notlar.txt"].Data);
            Assert.Equal(completedFiles["notlar.txt"].ExpectedSha, completedFiles["notlar.txt"].ActualSha);

            await hostCh.DisposeAsync();
            await techCh.DisposeAsync();
            hostWs.Dispose();
            techWs.Dispose();
        }
        finally
        {
            TransferPathHelper.CleanupDirectorySafe(tempRoot);
        }
    }

    [Fact]
    public async Task FileTransferCancel_PerBatch_CancelsTargetedBatchWhilePreservingConcurrentBatch()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanPerBatchCancel_{Guid.NewGuid():N}");
        string techOutDir = Path.Combine(tempRoot, "tech_out");
        Directory.CreateDirectory(techOutDir);

        try
        {
            const uint batchCancelled = 101;
            const uint batchPreserved = 102;
            byte[] cancelPayload = new byte[128 * 1024];
            byte[] keepPayload = new byte[96 * 1024];
            RandomNumberGenerator.Fill(cancelPayload);
            RandomNumberGenerator.Fill(keepPayload);
            byte[] keepExpectedSha = SHA256.HashData(keepPayload);

            await using var relay = new RelayServer("127.0.0.1", 0, "cancel-batch-key");
            relay.Start();

            var (hostWs, hostCh, techWs, techCh, sid) = await EstablishDirectSessionAsync(
                relay.ListeningPort, "cancel-batch-key", "777888999", "HOST-CANCEL");

            var cancelledBatches = new ConcurrentDictionary<uint, bool>();
            var batch1CancelReceivedOnHost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var batch1CompleteTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var batch2CompleteTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var batch1FirstChunkTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var techIncoming = new ConcurrentDictionary<uint, (uint BatchId, string DestPath, MemoryStream Buffer)>();
            var techCompletedByBatch = new ConcurrentDictionary<uint, string>();

            hostCh.PacketReceived += (type, payload, _) =>
            {
                if (type == PacketType.FileTransferCancel)
                {
                    var (_, bid) = PacketCodec.ReadFileTransferCancel(payload.Span);
                    cancelledBatches[bid] = true;
                    if (bid == batchCancelled)
                        batch1CancelReceivedOnHost.TrySetResult();
                }
                return Task.CompletedTask;
            };

            techCh.PacketReceived += (type, payload, _) =>
            {
                switch (type)
                {
                    case PacketType.FileTransferStart:
                    {
                        var (_, bid, fid, _, relPath, _, _, _) = PacketCodec.ReadFileTransferStart(payload.Span);
                        if (cancelledBatches.ContainsKey(bid))
                            break;
                        string batchDir = Path.Combine(techOutDir, $"batch_{bid}");
                        Directory.CreateDirectory(batchDir);
                        string destPath = AuthCrypto.SanitizeRelativePath(relPath, batchDir);
                        techIncoming[fid] = (bid, destPath, new MemoryStream());
                        break;
                    }
                    case PacketType.FileTransferChunk:
                    {
                        var (_, fid, offset, data) = PacketCodec.ReadFileTransferChunk(payload.Span);
                        if (techIncoming.TryGetValue(fid, out var st) && !cancelledBatches.ContainsKey(st.BatchId))
                        {
                            if (st.Buffer.Position != offset)
                                st.Buffer.Seek(offset, SeekOrigin.Begin);
                            st.Buffer.Write(data, 0, data.Length);
                            if (st.BatchId == batchCancelled)
                                batch1FirstChunkTcs.TrySetResult();
                        }
                        break;
                    }
                    case PacketType.FileTransferComplete:
                    {
                        var (_, fid, expectedSha) = PacketCodec.ReadFileTransferComplete(payload.Span);
                        if (techIncoming.TryRemove(fid, out var st))
                        {
                            byte[] bytes = st.Buffer.ToArray();
                            st.Buffer.Dispose();
                            if (SHA256.HashData(bytes).AsSpan().SequenceEqual(expectedSha))
                            {
                                File.WriteAllBytes(st.DestPath, bytes);
                                techCompletedByBatch[st.BatchId] = st.DestPath;
                            }
                        }
                        break;
                    }
                    case PacketType.TransferBatchComplete:
                    {
                        var (_, bid, _, cancelled) = PacketCodec.ReadTransferBatchComplete(payload.Span);
                        if (cancelled)
                        {
                            cancelledBatches[bid] = true;
                            foreach (var kv in techIncoming.Where(x => x.Value.BatchId == bid).ToList())
                            {
                                if (techIncoming.TryRemove(kv.Key, out var removed))
                                    removed.Buffer.Dispose();
                            }
                        }
                        if (bid == batchCancelled) batch1CompleteTcs.TrySetResult(cancelled);
                        else if (bid == batchPreserved) batch2CompleteTcs.TrySetResult(cancelled);
                        break;
                    }
                }
                return Task.CompletedTask;
            };

            // Stream batch 1 (will be cancelled after first chunk) and batch 2 (must finish intact) concurrently
            Task streamBatch1 = Task.Run(async () =>
            {
                const uint fileId = 1001;
                hostCh.Enqueue(PacketCodec.BuildTransferBatchInfo(sid, batchCancelled, FileTransferPurpose.DirectDownload, cancelPayload.Length, 1), SendPriority.Low);
                hostCh.Enqueue(PacketCodec.BuildFileTransferStart(sid, batchCancelled, fileId, FileTransferPurpose.DirectDownload, "iptal_edilecek.bin", cancelPayload.Length, false), SendPriority.Low);

                const int chunk = 32 * 1024;
                hostCh.Enqueue(PacketCodec.BuildFileTransferChunk(sid, fileId, 0, cancelPayload.AsSpan(0, chunk)), SendPriority.Low);

                // Wait until technician sends per-batch cancel for batchCancelled
                await batch1CancelReceivedOnHost.Task.WaitAsync(TimeSpan.FromSeconds(5));

                if (cancelledBatches.ContainsKey(batchCancelled))
                {
                    hostCh.Enqueue(PacketCodec.BuildTransferBatchComplete(sid, batchCancelled, FileTransferPurpose.DirectDownload, cancelled: true), SendPriority.Low);
                    return;
                }
            });

            Task streamBatch2 = Task.Run(async () =>
            {
                const uint fileId = 2001;
                hostCh.Enqueue(PacketCodec.BuildTransferBatchInfo(sid, batchPreserved, FileTransferPurpose.DirectDownload, keepPayload.Length, 1), SendPriority.Low);
                hostCh.Enqueue(PacketCodec.BuildFileTransferStart(sid, batchPreserved, fileId, FileTransferPurpose.DirectDownload, "korunacak.bin", keepPayload.Length, false), SendPriority.Low);

                const int chunk = 32 * 1024;
                for (int offset = 0; offset < keepPayload.Length; offset += chunk)
                {
                    Assert.False(cancelledBatches.ContainsKey(batchPreserved));
                    int len = Math.Min(chunk, keepPayload.Length - offset);
                    hostCh.Enqueue(PacketCodec.BuildFileTransferChunk(sid, fileId, offset, keepPayload.AsSpan(offset, len)), SendPriority.Low);
                    await Task.Delay(15);
                }

                hostCh.Enqueue(PacketCodec.BuildFileTransferComplete(sid, fileId, keepExpectedSha), SendPriority.Low);
                hostCh.Enqueue(PacketCodec.BuildTransferBatchComplete(sid, batchPreserved, FileTransferPurpose.DirectDownload, cancelled: false), SendPriority.Low);
            });

            // Once batch 1's first chunk arrives at technician, cancel ONLY batch 1
            await batch1FirstChunkTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancelledBatches[batchCancelled] = true;
            techCh.Enqueue(PacketCodec.BuildFileTransferCancel(sid, batchCancelled), SendPriority.High);

            await Task.WhenAll(streamBatch1, streamBatch2).WaitAsync(TimeSpan.FromSeconds(5));

            bool batch1WasCancelled = await batch1CompleteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bool batch2WasCancelled = await batch2CompleteTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(batch1WasCancelled);
            Assert.False(batch2WasCancelled);

            Assert.False(techCompletedByBatch.ContainsKey(batchCancelled));
            Assert.True(techCompletedByBatch.TryGetValue(batchPreserved, out string? savedPath));
            Assert.True(File.Exists(savedPath));
            Assert.Equal(keepPayload, await File.ReadAllBytesAsync(savedPath!));

            await hostCh.DisposeAsync();
            await techCh.DisposeAsync();
            hostWs.Dispose();
            techWs.Dispose();
        }
        finally
        {
            TransferPathHelper.CleanupDirectorySafe(tempRoot);
        }
    }

    private static async Task<(ClientWebSocket HostWs, WebSocketChannel HostCh, ClientWebSocket TechWs, WebSocketChannel TechCh, uint SessionId)>
        EstablishDirectSessionAsync(int port, string techKey, string deviceId, string machineName)
    {
        var (hostWs, hostCh) = await ConnectWsAsync(port);
        var (techWs, techCh) = await ConnectWsAsync(port);

        var hostAck = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var techAck = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sessionAccepted = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task HostHandshake(PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> _)
        {
            if (type == PacketType.RegisterHostAck)
                hostAck.TrySetResult(PacketCodec.ReadRegisterHostAck(payload.Span).Accepted);
            else if (type == PacketType.IncomingSession)
            {
                var (sid, reqId, _, _) = PacketCodec.ReadIncomingSession(payload.Span);
                hostCh.Enqueue(PacketCodec.BuildSessionResult(sid, reqId, true, "OK", [new MonitorInfo(0, "Ekran 1", 1920, 1080, true)], machineName));
            }
            return Task.CompletedTask;
        }

        Task TechHandshake(PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> _)
        {
            if (type == PacketType.RegisterTechnicianAck)
                techAck.TrySetResult(PacketCodec.ReadRegisterTechnicianAck(payload.Span).Accepted);
            else if (type == PacketType.SessionResult)
            {
                var res = PacketCodec.ReadSessionResult(payload.Span);
                if (res.Accepted) sessionAccepted.TrySetResult(res.SessionId);
            }
            return Task.CompletedTask;
        }

        hostCh.PacketReceived += HostHandshake;
        techCh.PacketReceived += TechHandshake;

        hostCh.Enqueue(PacketCodec.BuildRegisterHost(deviceId, machineName, "Kullanıcı"));
        techCh.Enqueue(PacketCodec.BuildRegisterTechnician(techKey, "Harun"));
        Assert.True(await hostAck.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await techAck.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        hostCh.Enqueue(PacketCodec.BuildServiceCallCreate("Kullanıcı", "Test oturumu"));
        await Task.Delay(100);
        techCh.Enqueue(PacketCodec.BuildConnectRequest(100, deviceId, ConnectMode.DirectServiceCall));
        uint sid = await sessionAccepted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        hostCh.PacketReceived -= HostHandshake;
        techCh.PacketReceived -= TechHandshake;

        return (hostWs, hostCh, techWs, techCh, sid);
    }

    private static async Task<string> SendRawHttpGetAsync(int port, string rawPath)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        await using var stream = tcp.GetStream();
        string req = $"GET {rawPath} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(req));
        await stream.FlushAsync();

        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? statusLine = await reader.ReadLineAsync();
        return statusLine ?? string.Empty;
    }
}
