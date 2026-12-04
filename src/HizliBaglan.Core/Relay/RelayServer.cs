using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transport;

namespace HizliBaglan.Core.Relay;

public sealed class RelayServer : IAsyncDisposable
{
    private static readonly Guid WebSocketGuid = new("258EAFA5-E914-47DA-95CA-C5AB0DC85B11");

    private sealed class PeerConnection
    {
        public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public WebSocketChannel Channel { get; }
        public bool IsHost { get; set; }
        public bool IsTechnician { get; set; }
        public bool IsTechAuthenticated { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public string MachineName { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string TechName { get; set; } = string.Empty;
        public ServiceCallEntry? ActiveServiceCall { get; set; }

        public PeerConnection(WebSocketChannel channel) => Channel = channel;
    }

    private sealed class SessionPair
    {
        public uint SessionId { get; init; }
        public uint ClientRequestId { get; init; }
        public PeerConnection Host { get; init; } = null!;
        public PeerConnection Technician { get; init; } = null!;
        public ConnectMode Mode { get; init; }
        public volatile bool IsAuthenticated;
    }

    private readonly IPAddress _bindAddress;
    private readonly int _requestedPort;
    private readonly string _technicianKey;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _nextSessionId = 1000;

    private readonly ConcurrentDictionary<string, PeerConnection> _allPeers = new();
    private readonly ConcurrentDictionary<string, PeerConnection> _hosts = new();
    private readonly ConcurrentDictionary<string, PeerConnection> _technicians = new();
    private readonly ConcurrentDictionary<uint, SessionPair> _sessions = new();

    public int ListeningPort { get; private set; }
    public string? UpdatesDirectory { get; set; }
    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int ActiveHostCount => _hosts.Count;
    public int ActiveTechCount => _technicians.Count;
    public int ActiveCallCount => _hosts.Values.Count(h => h.ActiveServiceCall is not null);
    public int ActiveSessionCount => _sessions.Count;

    public event Action<string>? LogMessage;
    public event Action? StatsChanged;

    public RelayServer(string bindIp, int port, string technicianKey)
    {
        _bindAddress = IPAddress.Parse(bindIp);
        _requestedPort = port;
        _technicianKey = technicianKey;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddress, _requestedPort);
        _listener.Start();
        ListeningPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        Log($"Relay başlatıldı: {_bindAddress}:{ListeningPort}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;
                _ = Task.Run(() => HandleTcpClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                Log($"Accept hatası: {ex.Message}");
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        NetworkStream stream = client.GetStream();
        try
        {
            var requestText = await ReadHttpHeaderAsync(stream, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(requestText))
            {
                client.Dispose();
                return;
            }

            string[] lines = requestText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                client.Dispose();
                return;
            }

            string[] reqParts = lines[0].Split(' ');
            string method = reqParts.Length >= 1 ? reqParts[0] : "GET";
            string path = reqParts.Length >= 2 ? reqParts[1] : "/";
            int queryIndex = path.IndexOf('?');
            if (queryIndex >= 0)
                path = path[..queryIndex];

            string? wsKey = null;
            bool isUpgrade = false;
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line[..colon].Trim();
                string value = line[(colon + 1)..].Trim();
                if (name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                    wsKey = value;
                else if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) &&
                         value.Contains("websocket", StringComparison.OrdinalIgnoreCase))
                    isUpgrade = true;
            }

            if (!isUpgrade || string.IsNullOrEmpty(wsKey))
            {
                if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    await TryHandleUpdateHttpGetAsync(stream, path, ct).ConfigureAwait(false))
                {
                    client.Dispose();
                    return;
                }

                byte[] body = Encoding.UTF8.GetBytes("{\"status\":\"ok\",\"service\":\"AtoRemoteSupport.Relay\"}");
                await SendHttpBytesAsync(stream, 200, "OK", "application/json", body, ct).ConfigureAwait(false);
                client.Dispose();
                return;
            }

            string acceptKey = ComputeWebSocketAcceptKey(wsKey);
            string upgradeResp =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(upgradeResp), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            using WebSocket ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(20));
            var channel = new WebSocketChannel(ws);
            var peer = new PeerConnection(channel);
            _allPeers[peer.ConnectionId] = peer;

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.PacketReceived += (type, payload, rawFrame) => HandlePacketAsync(peer, type, payload, rawFrame);
            channel.Disconnected += _ =>
            {
                CleanupPeer(peer);
                tcs.TrySetResult();
            };

            channel.Start();
            await tcs.Task.ConfigureAwait(false);
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
        }
    }

    private static async Task<string?> ReadHttpHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buf = new byte[8192];
        int total = 0;
        while (total < buf.Length)
        {
            int read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct).ConfigureAwait(false);
            if (read == 0) return null;
            total += read;

            int idx = FindHeaderEnd(buf, total);
            if (idx >= 0)
            {
                return Encoding.ASCII.GetString(buf, 0, idx + 4);
            }
        }
        return null;
    }

    private static int FindHeaderEnd(byte[] buf, int length)
        => buf.AsSpan(0, length).IndexOf("\r\n\r\n"u8);

    private static string ComputeWebSocketAcceptKey(string secWebSocketKey)
    {
        string combined = secWebSocketKey.Trim() + WebSocketGuid.ToString("D").ToUpperInvariant();
        byte[] hash = SHA1.HashData(Encoding.ASCII.GetBytes(combined));
        return Convert.ToBase64String(hash);
    }

    private Task HandlePacketAsync(PeerConnection peer, PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> rawFrame)
    {
        switch (type)
        {
            case PacketType.Ping:
            {
                var r = new BinaryPacketReader(payload.Span);
                long ts = r.ReadInt64();
                peer.Channel.Enqueue(PacketCodec.BuildPong(ts), SendPriority.High);
                return Task.CompletedTask;
            }
            case PacketType.Pong:
                return Task.CompletedTask;

            case PacketType.RegisterHost:
            {
                var (devId, machine, user) = PacketCodec.ReadRegisterHost(payload.Span);
                string cleanId = AuthCrypto.NormalizeDeviceId(devId);
                if (cleanId.Length != 9)
                {
                    peer.Channel.Enqueue(PacketCodec.BuildRegisterHostAck(false, "Geçersiz Cihaz ID formatı"), SendPriority.High);
                    return Task.CompletedTask;
                }

                peer.IsHost = true;
                peer.DeviceId = cleanId;
                peer.MachineName = machine;
                peer.UserName = user;

                if (_hosts.TryGetValue(cleanId, out var existing) && existing.ConnectionId != peer.ConnectionId)
                {
                    _ = existing.Channel.CloseAsync("Aynı ID ile yeni bağlantı açıldı");
                }
                _hosts[cleanId] = peer;

                peer.Channel.Enqueue(PacketCodec.BuildRegisterHostAck(true, "Bağlandı"), SendPriority.High);
                Log($"Müşteri bağlandı: {AuthCrypto.FormatDeviceId(cleanId)} ({machine})");
                StatsChanged?.Invoke();
                return Task.CompletedTask;
            }

            case PacketType.RegisterTechnician:
            {
                var (key, name) = PacketCodec.ReadRegisterTechnician(payload.Span);
                if (!AuthCrypto.ConstantTimeEqualsString(key, _technicianKey))
                {
                    peer.Channel.Enqueue(PacketCodec.BuildRegisterTechnicianAck(false, "Geçersiz Teknisyen Anahtarı"), SendPriority.High);
                    Log($"Yetkisiz teknisyen giriş denemesi ({name})");
                    return Task.CompletedTask;
                }

                peer.IsTechnician = true;
                peer.IsTechAuthenticated = true;
                peer.TechName = string.IsNullOrWhiteSpace(name) ? "Teknisyen" : name;
                _technicians[peer.ConnectionId] = peer;

                peer.Channel.Enqueue(PacketCodec.BuildRegisterTechnicianAck(true, "Yetkilendirildi"), SendPriority.High);
                peer.Channel.Enqueue(PacketCodec.BuildServiceCallListUpdate(GetActiveServiceCalls()), SendPriority.High);
                Log($"Teknisyen bağlandı: {peer.TechName}");
                StatsChanged?.Invoke();
                return Task.CompletedTask;
            }

            case PacketType.ServiceCallCreate:
            {
                if (!peer.IsHost) return Task.CompletedTask;
                var (customerName, note) = PacketCodec.ReadServiceCallCreate(payload.Span);
                peer.ActiveServiceCall = new ServiceCallEntry(
                    peer.DeviceId,
                    string.IsNullOrWhiteSpace(customerName) ? peer.UserName : customerName,
                    note,
                    peer.MachineName,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                BroadcastServiceCalls();
                Log($"Servis çağrısı oluşturuldu: {AuthCrypto.FormatDeviceId(peer.DeviceId)} - {peer.ActiveServiceCall.CustomerName}");
                StatsChanged?.Invoke();
                return Task.CompletedTask;
            }

            case PacketType.ServiceCallCancel:
            {
                if (!peer.IsHost) return Task.CompletedTask;
                peer.ActiveServiceCall = null;
                BroadcastServiceCalls();
                Log($"Servis çağrısı iptal edildi: {AuthCrypto.FormatDeviceId(peer.DeviceId)}");
                StatsChanged?.Invoke();
                return Task.CompletedTask;
            }

            case PacketType.ConnectRequest:
            {
                var (reqId, targetId, mode) = PacketCodec.ReadConnectRequest(payload.Span);
                string cleanTarget = AuthCrypto.NormalizeDeviceId(targetId);

                if (!_hosts.TryGetValue(cleanTarget, out var hostPeer) || !hostPeer.Channel.IsConnected)
                {
                    peer.Channel.Enqueue(PacketCodec.BuildSessionResult(0, reqId, false, "Hedef bilgisayar çevrimdışı veya bulunamadı.", [], ""), SendPriority.High);
                    return Task.CompletedTask;
                }

                if (mode == ConnectMode.DirectServiceCall)
                {
                    if (!peer.IsTechAuthenticated)
                    {
                        peer.Channel.Enqueue(PacketCodec.BuildSessionResult(0, reqId, false, "Yetkisiz direkt bağlantı isteği.", [], ""), SendPriority.High);
                        return Task.CompletedTask;
                    }
                    if (hostPeer.ActiveServiceCall is null)
                    {
                        peer.Channel.Enqueue(PacketCodec.BuildSessionResult(0, reqId, false, "Bu cihazın aktif bir servis çağrısı yok.", [], ""), SendPriority.High);
                        return Task.CompletedTask;
                    }
                }

                uint sessionId = (uint)Interlocked.Increment(ref _nextSessionId);
                string callerName = peer.IsTechAuthenticated ? peer.TechName : "Uzaktan Bağlantı";
                var session = new SessionPair
                {
                    SessionId = sessionId,
                    ClientRequestId = reqId,
                    Host = hostPeer,
                    Technician = peer,
                    Mode = mode,
                    IsAuthenticated = false
                };
                _sessions[sessionId] = session;
                hostPeer.Channel.Enqueue(PacketCodec.BuildIncomingSession(sessionId, reqId, callerName, mode), SendPriority.High);
                StatsChanged?.Invoke();
                return Task.CompletedTask;
            }

            default:
                return RouteSessionPacketAsync(peer, type, payload, rawFrame);
        }
    }

    private Task RouteSessionPacketAsync(PeerConnection sender, PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> rawFrame)
    {
        if (!PacketCodec.TryReadSessionId(type, payload.Span, out uint sessionId))
            return Task.CompletedTask;

        if (!_sessions.TryGetValue(sessionId, out var session))
            return Task.CompletedTask;

        bool isFromHost = sender.ConnectionId == session.Host.ConnectionId;
        bool isFromTech = sender.ConnectionId == session.Technician.ConnectionId;
        if (!isFromHost && !isFromTech)
            return Task.CompletedTask;

        PeerConnection target = isFromHost ? session.Technician : session.Host;

        if (type == PacketType.SessionResult && isFromHost)
        {
            var res = PacketCodec.ReadSessionResult(payload.Span);
            if (res.Accepted)
            {
                session.IsAuthenticated = true;
                Log($"Oturum #{sessionId} başlatıldı ({session.Mode}): {AuthCrypto.FormatDeviceId(session.Host.DeviceId)}");
            }
            else
            {
                _sessions.TryRemove(sessionId, out _);
                StatsChanged?.Invoke();
            }
            target.Channel.Enqueue(rawFrame.ToArray(), SendPriority.High);
            return Task.CompletedTask;
        }

        if (type == PacketType.SessionEnd)
        {
            _sessions.TryRemove(sessionId, out _);
            target.Channel.Enqueue(rawFrame.ToArray(), SendPriority.High);
            StatsChanged?.Invoke();
            Log($"Oturum #{sessionId} sonlandı.");
            return Task.CompletedTask;
        }

        // Before SessionResult(Accepted), only AuthChallenge & AuthResponse are permitted
        if (!session.IsAuthenticated && type is not (PacketType.AuthChallenge or PacketType.AuthResponse))
            return Task.CompletedTask;

        if (type == PacketType.ScreenNudge && !isFromTech)
            return Task.CompletedTask;

        var priority = WebSocketChannel.GetDefaultPriority(type);
        target.Channel.Enqueue(rawFrame.ToArray(), priority);
        return Task.CompletedTask;
    }

    private async Task<bool> TryHandleUpdateHttpGetAsync(NetworkStream stream, string path, CancellationToken ct)
    {
        if (path.Equals("/update/manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(UpdatesDirectory))
            {
                await SendHttpTextAsync(stream, 404, "Not Found", "Not Found", ct).ConfigureAwait(false);
                return true;
            }

            string manifestPath = Path.Combine(Path.GetFullPath(UpdatesDirectory), "manifest.json");
            if (!File.Exists(manifestPath))
            {
                await SendHttpTextAsync(stream, 404, "Not Found", "Not Found", ct).ConfigureAwait(false);
                return true;
            }

            byte[] manifestBytes = await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false);
            await SendHttpBytesAsync(stream, 200, "OK", "application/json", manifestBytes, ct).ConfigureAwait(false);
            return true;
        }

        const string filesPrefix = "/update/files/";
        if (path.StartsWith(filesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rawSegment = path[filesPrefix.Length..];
            if (!TryValidateSingleFileName(rawSegment, out string fileName))
            {
                await SendHttpTextAsync(stream, 400, "Bad Request", "Bad Request", ct).ConfigureAwait(false);
                return true;
            }

            if (string.IsNullOrWhiteSpace(UpdatesDirectory))
            {
                await SendHttpTextAsync(stream, 404, "Not Found", "Not Found", ct).ConfigureAwait(false);
                return true;
            }

            string baseDir = Path.GetFullPath(UpdatesDirectory);
            string basePrefix = baseDir.EndsWith(Path.DirectorySeparatorChar)
                ? baseDir
                : baseDir + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(basePrefix, fileName));
            StringComparison cmp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!fullPath.StartsWith(basePrefix, cmp))
            {
                await SendHttpTextAsync(stream, 400, "Bad Request", "Bad Request", ct).ConfigureAwait(false);
                return true;
            }

            if (!File.Exists(fullPath))
            {
                await SendHttpTextAsync(stream, 404, "Not Found", "Not Found", ct).ConfigureAwait(false);
                return true;
            }

            await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            string header =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: application/octet-stream\r\n" +
                $"Content-Length: {fs.Length}\r\n" +
                "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
            await fs.CopyToAsync(stream, 65536, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private static bool TryValidateSingleFileName(string rawSegment, out string fileName)
    {
        fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(rawSegment) ||
            rawSegment.Contains('/') ||
            rawSegment.Contains('\\') ||
            rawSegment.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(rawSegment);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(decoded) ||
            decoded is "." or ".." ||
            decoded.Contains('/') ||
            decoded.Contains('\\') ||
            decoded.Contains("..", StringComparison.Ordinal) ||
            decoded.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        fileName = decoded;
        return true;
    }

    private static async Task SendHttpTextAsync(NetworkStream stream, int statusCode, string reason, string bodyText, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(bodyText);
        await SendHttpBytesAsync(stream, statusCode, reason, "text/plain; charset=utf-8", body, ct).ConfigureAwait(false);
    }

    private static async Task SendHttpBytesAsync(NetworkStream stream, int statusCode, string reason, string contentType, byte[] body, CancellationToken ct)
    {
        string header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private List<ServiceCallEntry> GetActiveServiceCalls()
    {
        return _hosts.Values
            .Where(h => h.Channel.IsConnected && h.ActiveServiceCall is not null)
            .Select(h => h.ActiveServiceCall!)
            .OrderByDescending(c => c.CreatedUnixMs)
            .ToList();
    }

    private void BroadcastServiceCalls()
    {
        byte[] packet = PacketCodec.BuildServiceCallListUpdate(GetActiveServiceCalls());
        foreach (var tech in _technicians.Values)
        {
            if (tech.IsTechAuthenticated && tech.Channel.IsConnected)
                tech.Channel.Enqueue(packet, SendPriority.High);
        }
    }

    private void CleanupPeer(PeerConnection peer)
    {
        _allPeers.TryRemove(peer.ConnectionId, out _);

        if (peer.IsHost && !string.IsNullOrEmpty(peer.DeviceId))
        {
            if (_hosts.TryGetValue(peer.DeviceId, out var current) && current.ConnectionId == peer.ConnectionId)
            {
                _hosts.TryRemove(peer.DeviceId, out _);
                if (peer.ActiveServiceCall is not null)
                    BroadcastServiceCalls();
                Log($"Müşteri ayrıldı: {AuthCrypto.FormatDeviceId(peer.DeviceId)}");
            }
        }

        if (peer.IsTechnician)
        {
            _technicians.TryRemove(peer.ConnectionId, out _);
        }

        foreach (var kvp in _sessions)
        {
            var s = kvp.Value;
            if (s.Host.ConnectionId == peer.ConnectionId || s.Technician.ConnectionId == peer.ConnectionId)
            {
                if (_sessions.TryRemove(kvp.Key, out _))
                {
                    var other = s.Host.ConnectionId == peer.ConnectionId ? s.Technician : s.Host;
                    other.Channel.Enqueue(PacketCodec.BuildSessionEnd(kvp.Key, "Karşı taraf bağlantıyı kapattı."), SendPriority.High);
                }
            }
        }

        StatsChanged?.Invoke();
    }

    private void Log(string message) => LogMessage?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;

        foreach (var peer in _allPeers.Values)
        {
            await peer.Channel.CloseAsync("Sunucu kapatılıyor").ConfigureAwait(false);
        }

        if (_acceptTask is not null)
        {
            try { await _acceptTask.ConfigureAwait(false); } catch { }
        }
        _cts?.Dispose();
    }
}
