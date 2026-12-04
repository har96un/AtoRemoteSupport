using System.Net.WebSockets;
using HizliBaglan.Client.Capture;
using HizliBaglan.Client.Clipboard;
using HizliBaglan.Client.Config;
using HizliBaglan.Client.Input;
using HizliBaglan.Client.Transfer;
using HizliBaglan.Core.Input;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Transport;

namespace HizliBaglan.Client.Services;

public sealed class HostAgent : IAsyncDisposable
{
    private sealed class PendingAuth
    {
        public uint SessionId { get; init; }
        public uint ClientRequestId { get; init; }
        public string TechName { get; init; } = string.Empty;
        public byte[] ExpectedHmac { get; init; } = [];
    }

    private sealed class ActiveSession : IDisposable
    {
        public uint SessionId { get; init; }
        public string TechName { get; init; } = string.Empty;
        public HybridScreenCapturer Capturer { get; init; } = null!;
        public TileEncoder Encoder { get; init; } = null!;
        public HostFileManager FileManager { get; init; } = null!;
        public CancellationTokenSource Cts { get; } = new();
        public int MonitorIndex;
        public QualityPreset Preset = QualityPreset.Balanced;
        public int MaxFps = 45;
        public volatile bool ForceKeyFrame = true;
        public uint LastSentFrameId;
        public uint LastAckedFrameId;
        public DateTime LastSentUtc = DateTime.UtcNow;
        public DateTime LastTechMouseUtc = DateTime.MinValue;
        public DateTime LastNudgeUtc = DateTime.MinValue;
        public MouseArbitrator MouseArbitrator { get; } = new();
        public HashSet<ushort> PressedKeys { get; } = [];
        public object KeysLock { get; } = new();

        public void ReleaseAllTrackedKeys()
        {
            ushort[] snapshot;
            lock (KeysLock)
            {
                snapshot = PressedKeys.ToArray();
                PressedKeys.Clear();
            }
            NativeInput.ReleaseKeys(snapshot);
        }

        public void Dispose()
        {
            Cts.Cancel();
            FileManager.Dispose();
            Encoder.Dispose();
            Capturer.Dispose();
            Cts.Dispose();
        }
    }

    private readonly ClientConfig _config;
    private readonly ClipboardMonitor _clipboard;
    private readonly CancellationTokenSource _agentCts = new();
    private WebSocketChannel? _channel;
    private Task? _connectionTask;
    private Task? _pingTask;

    private string _currentPassword;
    private bool _serviceCallActive;
    private string _serviceCallCustomer = string.Empty;
    private string _serviceCallNote = string.Empty;

    private PendingAuth? _pendingAuth;
    private ActiveSession? _activeSession;
    private readonly object _sessionLock = new();

    public string CurrentPassword => _currentPassword;
    public bool IsRelayConnected => _channel?.IsConnected == true;
    public bool IsServiceCallActive => _serviceCallActive;
    public string? ActiveTechnicianName => _activeSession?.TechName;

    public event Action<string, bool>? RelayStatusChanged;
    public event Action<string?>? ActiveSessionChanged;
    public event Action<bool>? ServiceCallStatusChanged;
    public event Action<string, string, long>? ChatMessageReceived;
    public event Action<string>? NudgeReceived;

    public HostAgent(ClientConfig config, ClipboardMonitor clipboard)
    {
        _config = config;
        _clipboard = clipboard;
        _currentPassword = config.UseFixedPassword && !string.IsNullOrWhiteSpace(config.FixedPassword)
            ? config.FixedPassword
            : AuthCrypto.GeneratePassword();

        _clipboard.TextChanged += OnLocalClipboardText;
        _clipboard.FilesCopied += OnLocalClipboardFiles;
    }

    public void Start()
    {
        _ = Task.Run(() => TransferPathHelper.CleanupStaleSubdirectories(
            Path.Combine(Path.GetTempPath(), "AtoRemoteSupport_HostIn"),
            TimeSpan.FromHours(24)));
        _connectionTask = Task.Run(ConnectionLoopAsync);
        _pingTask = Task.Run(PingLoopAsync);
    }

    public string RefreshDynamicPassword()
    {
        _currentPassword = AuthCrypto.GeneratePassword();
        if (_config.UseFixedPassword)
        {
            _config.FixedPassword = _currentPassword;
            _config.Save();
        }
        return _currentPassword;
    }

    public void UpdatePasswordSettings(bool useFixed, string fixedPass)
    {
        _config.UseFixedPassword = useFixed;
        if (useFixed && !string.IsNullOrWhiteSpace(fixedPass))
        {
            _config.FixedPassword = fixedPass.Trim();
            _currentPassword = _config.FixedPassword;
        }
        else if (!useFixed)
        {
            _currentPassword = AuthCrypto.GeneratePassword();
        }
        _config.Save();
    }

    public void UpdateServerUrl(string url)
    {
        _config.ServerUrl = url.Trim();
        _config.Save();
        _ = Task.Run(async () =>
        {
            if (_channel is not null)
                await _channel.CloseAsync("Sunucu adresi değiştirildi").ConfigureAwait(false);
        });
    }

    public void SetServiceCall(bool active, string customerName, string note)
    {
        _serviceCallActive = active;
        _serviceCallCustomer = customerName.Trim();
        _serviceCallNote = note.Trim();
        _config.CustomerName = _serviceCallCustomer;
        _config.Save();

        if (_channel?.IsConnected == true)
        {
            byte[] pkt = active
                ? PacketCodec.BuildServiceCallCreate(_serviceCallCustomer, _serviceCallNote)
                : PacketCodec.BuildServiceCallCancel();
            _channel.Enqueue(pkt, SendPriority.High);
        }
        ServiceCallStatusChanged?.Invoke(active);
    }

    public void DisconnectActiveSession()
    {
        ActiveSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
            _activeSession = null;
        }
        if (session is not null)
        {
            _channel?.Enqueue(PacketCodec.BuildSessionEnd(session.SessionId, "Müşteri oturumu sonlandırdı."), SendPriority.High);
            session.Dispose();
            ActiveSessionChanged?.Invoke(null);
        }
    }

    public void SendChatMessage(string text)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return;

        var s = _activeSession;
        var ch = _channel;
        if (s is null || ch is null || !ch.IsConnected)
            return;

        string senderName = !string.IsNullOrWhiteSpace(_serviceCallCustomer)
            ? _serviceCallCustomer
            : Environment.MachineName;

        ch.Enqueue(
            PacketCodec.BuildChatMessage(s.SessionId, senderName, trimmed, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            SendPriority.High);
    }

    private async Task ConnectionLoopAsync()
    {
        int backoffMs = 2000;
        while (!_agentCts.IsCancellationRequested)
        {
            try
            {
                RelayStatusChanged?.Invoke("Sunucuya bağlanılıyor...", false);
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                await ws.ConnectAsync(new Uri(_config.ServerUrl), _agentCts.Token).ConfigureAwait(false);

                var ch = new WebSocketChannel(ws);
                _channel = ch;
                backoffMs = 2000;

                var disconnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ch.PacketReceived += HandlePacketAsync;
                ch.Disconnected += _ =>
                {
                    disconnectedTcs.TrySetResult();
                };

                ch.Start();
                ch.Enqueue(PacketCodec.BuildRegisterHost(_config.DeviceId, Environment.MachineName, Environment.UserName), SendPriority.High);

                if (_serviceCallActive)
                {
                    ch.Enqueue(PacketCodec.BuildServiceCallCreate(_serviceCallCustomer, _serviceCallNote), SendPriority.High);
                }

                await disconnectedTcs.Task.ConfigureAwait(false);
                await ch.DisposeAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // Retry with backoff
            }
            finally
            {
                _channel = null;
                EndSessionLocally();
                RelayStatusChanged?.Invoke("Bağlantı yok (yeniden deneniyor)", false);
            }

            try
            {
                await Task.Delay(backoffMs, _agentCts.Token).ConfigureAwait(false);
                backoffMs = Math.Min(10_000, backoffMs + 2000);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task PingLoopAsync()
    {
        while (!_agentCts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _agentCts.Token).ConfigureAwait(false);
                if (_channel?.IsConnected == true)
                {
                    _channel.Enqueue(PacketCodec.BuildPing(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), SendPriority.High);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private Task HandlePacketAsync(PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> rawFrame)
    {
        switch (type)
        {
            case PacketType.RegisterHostAck:
            {
                var (ok, msg) = PacketCodec.ReadRegisterHostAck(payload.Span);
                RelayStatusChanged?.Invoke(ok ? "Bağlı (Hazır)" : $"Kayıt hatası: {msg}", ok);
                return Task.CompletedTask;
            }
            case PacketType.IncomingSession:
            {
                var (sid, reqId, techName, mode) = PacketCodec.ReadIncomingSession(payload.Span);
                if (mode == ConnectMode.DirectServiceCall)
                {
                    if (!_serviceCallActive)
                    {
                        _channel?.Enqueue(PacketCodec.BuildSessionResult(sid, reqId, false, "Servis çağrısı aktif değil.", [], ""), SendPriority.High);
                        return Task.CompletedTask;
                    }
                    StartSession(sid, reqId, techName);
                    return Task.CompletedTask;
                }

                byte[] salt = AuthCrypto.GenerateSalt();
                byte[] nonce = AuthCrypto.GenerateNonce();
                byte[] pwdKey = AuthCrypto.ComputePasswordKey(_currentPassword, salt);
                byte[] expectedHmac = AuthCrypto.ComputeChallengeHmac(pwdKey, nonce);

                _pendingAuth = new PendingAuth
                {
                    SessionId = sid,
                    ClientRequestId = reqId,
                    TechName = techName,
                    ExpectedHmac = expectedHmac
                };
                _channel?.Enqueue(PacketCodec.BuildAuthChallenge(sid, salt, nonce), SendPriority.High);
                return Task.CompletedTask;
            }
            case PacketType.AuthResponse:
            {
                var (sid, hmac) = PacketCodec.ReadAuthResponse(payload.Span);
                var pending = _pendingAuth;
                if (pending is null || pending.SessionId != sid)
                {
                    _channel?.Enqueue(PacketCodec.BuildSessionResult(sid, 0, false, "Geçersiz oturum durumu.", [], ""), SendPriority.High);
                    return Task.CompletedTask;
                }
                _pendingAuth = null;

                if (!AuthCrypto.VerifyHmac(pending.ExpectedHmac, hmac))
                {
                    _channel?.Enqueue(PacketCodec.BuildSessionResult(sid, pending.ClientRequestId, false, "Hatalı şifre.", [], ""), SendPriority.High);
                    return Task.CompletedTask;
                }

                StartSession(sid, pending.ClientRequestId, pending.TechName);
                return Task.CompletedTask;
            }
            case PacketType.SessionEnd:
            {
                var (sid, _) = PacketCodec.ReadSessionEnd(payload.Span);
                if (_activeSession?.SessionId == sid)
                    EndSessionLocally();
                return Task.CompletedTask;
            }
            case PacketType.FrameAck:
            {
                var (sid, fid) = PacketCodec.ReadFrameAck(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                    Volatile.Write(ref s.LastAckedFrameId, fid);
                return Task.CompletedTask;
            }
            case PacketType.VideoSettings:
            {
                var (sid, mon, preset, maxFps) = PacketCodec.ReadVideoSettings(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                {
                    s.MonitorIndex = mon;
                    s.Preset = preset;
                    s.MaxFps = Math.Clamp((int)maxFps, 5, 60);
                    s.ForceKeyFrame = true;
                }
                return Task.CompletedTask;
            }
            case PacketType.MouseEvent:
            {
                var (sid, kind, nx, ny, wheel) = PacketCodec.ReadMouseEvent(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                {
                    if (!NativeInput.TryGetCursorPositionPixels(out int cx, out int cy))
                    {
                        cx = 0;
                        cy = 0;
                    }
                    if (!s.MouseArbitrator.ShouldApplyRemoteMouse(kind, cx, cy))
                        return Task.CompletedTask;

                    NativeInput.HandleMouseEvent(s.Capturer.GetMonitorBounds(s.MonitorIndex), kind, nx, ny, wheel);
                    s.LastTechMouseUtc = DateTime.UtcNow;
                    if (NativeInput.TryGetCursorPositionPixels(out int nxPx, out int nyPx))
                        s.MouseArbitrator.RecordRemoteInjection(nxPx, nyPx);
                }
                return Task.CompletedTask;
            }
            case PacketType.KeyEvent:
            {
                var (sid, vk, sc, up, ext) = PacketCodec.ReadKeyEvent(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                {
                    lock (s.KeysLock)
                    {
                        if (up) s.PressedKeys.Remove(vk);
                        else s.PressedKeys.Add(vk);
                    }
                    NativeInput.HandleKeyEvent(vk, sc, up, ext);
                }
                return Task.CompletedTask;
            }
            case PacketType.SpecialAction:
            {
                var (sid, action) = PacketCodec.ReadSpecialAction(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                {
                    if (action == SpecialActionKind.RefreshKeyFrame)
                        s.ForceKeyFrame = true;
                    else if (action == SpecialActionKind.ReleaseAllKeys)
                        s.ReleaseAllTrackedKeys();
                    else
                        NativeInput.HandleSpecialAction(action);
                }
                return Task.CompletedTask;
            }
            case PacketType.ClipboardText:
            {
                var (sid, text) = PacketCodec.ReadClipboardText(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _clipboard.SetRemoteText(text);
                return Task.CompletedTask;
            }
            case PacketType.ClipboardFilesRequest:
            {
                var (sid, batchId) = PacketCodec.ReadClipboardFilesRequest(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _activeSession.FileManager.HandleClipboardFilesRequest(batchId);
                return Task.CompletedTask;
            }
            case PacketType.FileTransferStart:
                _activeSession?.FileManager.HandleFileTransferStart(payload.Span);
                return Task.CompletedTask;
            case PacketType.FileTransferChunk:
                _activeSession?.FileManager.HandleFileTransferChunk(payload.Span);
                return Task.CompletedTask;
            case PacketType.FileTransferComplete:
                _activeSession?.FileManager.HandleFileTransferComplete(payload.Span);
                return Task.CompletedTask;
            case PacketType.ClipboardBatchReady:
            {
                var (sid, batchId, triggerPaste) = PacketCodec.ReadClipboardBatchReady(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _activeSession.FileManager.HandleClipboardBatchReady(batchId, triggerPaste);
                return Task.CompletedTask;
            }
            case PacketType.FileTransferCancel:
            {
                var (sid, batchId) = PacketCodec.ReadFileTransferCancel(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _activeSession.FileManager.HandleCancel(batchId);
                return Task.CompletedTask;
            }
            case PacketType.DirListRequest:
            {
                var (sid, reqId, path) = PacketCodec.ReadDirListRequest(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _activeSession.FileManager.HandleDirListRequest(reqId, path);
                return Task.CompletedTask;
            }
            case PacketType.DirectDownloadRequest:
            {
                var (sid, batchId, remotePath) = PacketCodec.ReadDirectDownloadRequest(payload.Span);
                if (_activeSession?.SessionId == sid)
                    _activeSession.FileManager.HandleDirectDownloadRequest(batchId, remotePath);
                return Task.CompletedTask;
            }
            case PacketType.DirectDownloadMultiRequest:
            {
                var (sid, batchId, remotePaths) = PacketCodec.ReadDirectDownloadMultiRequest(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                    s.FileManager.HandleDirectDownloadMultiRequest(batchId, remotePaths);
                return Task.CompletedTask;
            }
            case PacketType.ChatMessage:
            {
                var (sid, sender, text, ts) = PacketCodec.ReadChatMessage(payload.Span);
                if (_activeSession?.SessionId == sid)
                    ChatMessageReceived?.Invoke(sender, text, ts);
                return Task.CompletedTask;
            }
            case PacketType.ScreenNudge:
            {
                var (sid, sender) = PacketCodec.ReadScreenNudge(payload.Span);
                var s = _activeSession;
                if (s is not null && s.SessionId == sid)
                {
                    DateTime now = DateTime.UtcNow;
                    if ((now - s.LastNudgeUtc).TotalSeconds >= 4.5)
                    {
                        s.LastNudgeUtc = now;
                        NudgeReceived?.Invoke(string.IsNullOrWhiteSpace(sender) ? s.TechName : sender);
                    }
                }
                return Task.CompletedTask;
            }
        }
        return Task.CompletedTask;
    }

    private void StartSession(uint sessionId, uint clientRequestId, string techName)
    {
        EndSessionLocally();
        var ch = _channel;
        if (ch is null) return;

        var capturer = new HybridScreenCapturer();
        var monitors = capturer.GetMonitors();
        var session = new ActiveSession
        {
            SessionId = sessionId,
            TechName = techName,
            Capturer = capturer,
            Encoder = new TileEncoder(),
            FileManager = new HostFileManager(sessionId, ch, _clipboard)
        };

        lock (_sessionLock)
        {
            _activeSession = session;
        }

        ch.Enqueue(
            PacketCodec.BuildSessionResult(sessionId, clientRequestId, true, "Bağlantı kabul edildi", monitors, Environment.MachineName),
            SendPriority.High);

        ActiveSessionChanged?.Invoke(techName);
        _ = Task.Run(() => CaptureLoopAsync(session, ch));
        _ = Task.Run(() => CursorLoopAsync(session, ch));
    }

    private void EndSessionLocally()
    {
        ActiveSession? old;
        lock (_sessionLock)
        {
            old = _activeSession;
            _activeSession = null;
        }
        if (old is not null)
        {
            old.ReleaseAllTrackedKeys();
            old.Dispose();
            ActiveSessionChanged?.Invoke(null);
        }
    }

    private async Task CaptureLoopAsync(ActiveSession session, WebSocketChannel ch)
    {
        byte[] bgra = [];
        uint frameId = 0;
        var ct = session.Cts.Token;

        try
        {
            while (!ct.IsCancellationRequested && ch.IsConnected)
            {
                // Credit-based flow control: allow max 4 frames in flight, recover after 2s stall
                uint sent = Volatile.Read(ref session.LastSentFrameId);
                uint acked = Volatile.Read(ref session.LastAckedFrameId);
                if (sent - acked >= 4 && (DateTime.UtcNow - session.LastSentUtc).TotalSeconds < 2.0)
                {
                    await Task.Delay(4, ct).ConfigureAwait(false);
                    continue;
                }

                int targetIntervalMs = 1000 / Math.Clamp(session.MaxFps, 5, 60);
                var swStart = DateTime.UtcNow;

                bool forceKey = session.ForceKeyFrame;
                var cap = session.Capturer.Capture(session.MonitorIndex, ref bgra, timeoutMs: 16);
                if (!cap.Captured)
                {
                    if (!forceKey && cap.Width > 0 && bgra.Length >= cap.Stride * cap.Height)
                    {
                        var settle = session.Encoder.EncodeFrame(bgra, cap.Width, cap.Height, cap.Stride, session.Preset, false, out bool sk);
                        if (settle is { Count: > 0 })
                        {
                            uint fid = ++frameId;
                            Volatile.Write(ref session.LastSentFrameId, fid);
                            session.LastSentUtc = DateTime.UtcNow;
                            ch.Enqueue(PacketCodec.BuildVideoFrame(session.SessionId, fid, (ushort)cap.Width, (ushort)cap.Height, (byte)session.MonitorIndex, sk, settle), SendPriority.Normal);
                        }
                    }

                    int waitUsed = (int)(DateTime.UtcNow - swStart).TotalMilliseconds;
                    if (waitUsed < 5)
                        await Task.Delay(5 - waitUsed, ct).ConfigureAwait(false);
                    continue;
                }

                session.ForceKeyFrame = false;
                var tiles = session.Encoder.EncodeFrame(bgra, cap.Width, cap.Height, cap.Stride, session.Preset, forceKey, out bool isKey);
                if (tiles is { Count: > 0 })
                {
                    uint fid = ++frameId;
                    Volatile.Write(ref session.LastSentFrameId, fid);
                    session.LastSentUtc = DateTime.UtcNow;
                    ch.Enqueue(PacketCodec.BuildVideoFrame(session.SessionId, fid, (ushort)cap.Width, (ushort)cap.Height, (byte)session.MonitorIndex, isKey, tiles), SendPriority.Normal);
                }

                int elapsedMs = (int)(DateTime.UtcNow - swStart).TotalMilliseconds;
                int sleepMs = targetIntervalMs - elapsedMs;
                if (sleepMs > 1)
                    await Task.Delay(sleepMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private static async Task CursorLoopAsync(ActiveSession session, WebSocketChannel ch)
    {
        var ct = session.Cts.Token;
        float lastX = -1f;
        float lastY = -1f;
        bool lastVisible = false;

        try
        {
            while (!ct.IsCancellationRequested && ch.IsConnected)
            {
                if (NativeInput.TryGetCursorPositionPixels(out int px, out int py))
                    session.MouseArbitrator.ObserveCursor(px, py);

                var bounds = session.Capturer.GetMonitorBounds(session.MonitorIndex);
                if (NativeInput.GetCursorPositionNormalized(bounds, out float nx, out float ny, out bool inside))
                {
                    bool moved = Math.Abs(nx - lastX) > 0.0005f || Math.Abs(ny - lastY) > 0.0005f || inside != lastVisible;
                    if (moved)
                    {
                        lastX = nx;
                        lastY = ny;
                        lastVisible = inside;
                        bool byRemoteUser = session.MouseArbitrator.IsLocalPriorityActive || (DateTime.UtcNow - session.LastTechMouseUtc).TotalMilliseconds > 220;
                        ch.Enqueue(PacketCodec.BuildCursorPosition(session.SessionId, nx, ny, inside, byRemoteUser), SendPriority.High);
                    }
                }
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void OnLocalClipboardText(string text)
    {
        var s = _activeSession;
        if (s is not null && _channel?.IsConnected == true)
            _channel.Enqueue(PacketCodec.BuildClipboardText(s.SessionId, text), SendPriority.High);
    }

    private void OnLocalClipboardFiles(string[] paths)
    {
        _activeSession?.FileManager.AnnounceCopiedFiles(paths);
    }

    public async ValueTask DisposeAsync()
    {
        _clipboard.TextChanged -= OnLocalClipboardText;
        _clipboard.FilesCopied -= OnLocalClipboardFiles;
        _agentCts.Cancel();
        EndSessionLocally();
        if (_channel is not null)
            await _channel.DisposeAsync().ConfigureAwait(false);
        try { if (_connectionTask is not null) await _connectionTask.ConfigureAwait(false); } catch { }
        try { if (_pingTask is not null) await _pingTask.ConfigureAwait(false); } catch { }
        _agentCts.Dispose();
    }
}
