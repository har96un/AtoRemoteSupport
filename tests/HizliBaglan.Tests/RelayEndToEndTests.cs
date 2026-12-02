using System.Net.WebSockets;
using System.Security.Cryptography;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Relay;
using HizliBaglan.Core.Security;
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
}
