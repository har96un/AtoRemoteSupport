using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Transport;

namespace HizliBaglan.Technician.Services;

public sealed class RemoteSession : IDisposable
{
    private const int ChunkSize = 64 * 1024;

    private sealed class IncomingFile
    {
        public uint BatchId { get; init; }
        public FileTransferPurpose Purpose { get; init; }
        public string DestPath { get; init; } = string.Empty;
        public long TotalSize { get; init; }
        public FileStream Stream { get; init; } = null!;
        public IncrementalHash Hasher { get; init; } = null!;
    }

    private readonly WebSocketChannel _channel;
    private readonly ConcurrentDictionary<uint, IncomingFile> _incomingFiles = new();
    private readonly ConcurrentDictionary<uint, string> _batchBaseDirs = new();
    private readonly ConcurrentDictionary<uint, List<string>> _batchRootPaths = new();
    private readonly ConcurrentDictionary<uint, long> _batchBytesTransferred = new();
    private readonly ConcurrentDictionary<uint, long> _batchTotalBytes = new();
    private readonly ConcurrentDictionary<uint, FileTransferPurpose> _batchPurposes = new();
    private readonly ConcurrentDictionary<uint, DateTime> _batchStartUtc = new();
    private readonly ConcurrentDictionary<uint, int> _batchFileCounts = new();
    private readonly ConcurrentDictionary<uint, bool> _cancelledBatches = new();
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<(bool Success, string CurrentPath, string Error, List<RemoteDirEntry> Entries)>> _pendingDirLists = new();

    private int _nextBatchId = 100;
    private int _nextFileId = 100;
    private int _nextDirReqId = 1;
    private volatile bool _disposed;

    public uint SessionId { get; }
    public string DeviceId { get; }
    public string HostMachineName { get; }
    public string TechnicianName { get; }
    public IReadOnlyList<MonitorInfo> Monitors { get; }

    public long BytesReceived => _channel.BytesReceived;

    public event Action<VideoFrameData>? FrameReceived;
    public event Action<float, float, bool, bool>? CursorPositionReceived;
    public event Action<string>? ClipboardTextReceived;
    public event Action<uint, long, List<RemoteFileMetadata>>? ClipboardFilesAnnounced;
    public event Action<uint, string[]>? ClipboardFilesDownloaded;
    public event Action<uint, long, long, string>? TransferProgress;
    public event Action<uint, FileTransferPurpose, bool>? TransferBatchCompleted;
    public event Action<string>? DirectDownloadCompleted;
    public event Action<string, string, long>? ChatMessageReceived;
    public event Action<string>? SessionEnded;

    public RemoteSession(
        uint sessionId,
        string deviceId,
        string hostMachineName,
        IReadOnlyList<MonitorInfo> monitors,
        WebSocketChannel channel,
        string technicianName = "Teknisyen")
    {
        SessionId = sessionId;
        DeviceId = deviceId;
        HostMachineName = hostMachineName;
        TechnicianName = string.IsNullOrWhiteSpace(technicianName) ? "Teknisyen" : technicianName.Trim();
        Monitors = monitors;
        _channel = channel;
    }

    public void SendMouse(MouseActionKind kind, float normX, float normY, short wheelDelta = 0)
        => _channel.Enqueue(PacketCodec.BuildMouseEvent(SessionId, kind, normX, normY, wheelDelta), SendPriority.High);

    public void SendKey(ushort vk, ushort scanCode, bool isKeyUp, bool isExtended)
        => _channel.Enqueue(PacketCodec.BuildKeyEvent(SessionId, vk, scanCode, isKeyUp, isExtended), SendPriority.High);

    public void SendSpecialAction(SpecialActionKind action)
        => _channel.Enqueue(PacketCodec.BuildSpecialAction(SessionId, action), SendPriority.High);

    public void SendVideoSettings(byte monitorIndex, QualityPreset preset, byte maxFps)
        => _channel.Enqueue(PacketCodec.BuildVideoSettings(SessionId, monitorIndex, preset, maxFps), SendPriority.High);

    public void SendFrameAck(uint frameId)
        => _channel.Enqueue(PacketCodec.BuildFrameAck(SessionId, frameId), SendPriority.High);

    public void SendClipboardText(string text)
        => _channel.Enqueue(PacketCodec.BuildClipboardText(SessionId, text), SendPriority.High);

    public void SendChatMessage(string text)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return;

        _channel.Enqueue(
            PacketCodec.BuildChatMessage(SessionId, TechnicianName, trimmed, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            SendPriority.High);
    }

    public void SendNudge()
        => _channel.Enqueue(PacketCodec.BuildScreenNudge(SessionId, TechnicianName), SendPriority.High);

    public double GetBatchSpeedBytesPerSec(uint batchId)
    {
        if (!_batchStartUtc.TryGetValue(batchId, out var startUtc) ||
            !_batchBytesTransferred.TryGetValue(batchId, out long bytes))
        {
            return 0;
        }

        double elapsedSec = (DateTime.UtcNow - startUtc).TotalSeconds;
        return elapsedSec < 0.05 ? 0 : bytes / elapsedSec;
    }

    public void RequestClipboardFiles(uint batchId, long totalBytes)
    {
        _batchTotalBytes[batchId] = totalBytes;
        _batchBytesTransferred[batchId] = 0;
        _batchPurposes[batchId] = FileTransferPurpose.ClipboardPaste;
        _batchStartUtc[batchId] = DateTime.UtcNow;
        _batchBaseDirs[batchId] = Path.Combine(Path.GetTempPath(), "AtoRemoteSupport_TechIn", batchId.ToString());
        _channel.Enqueue(PacketCodec.BuildClipboardFilesRequest(SessionId, batchId), SendPriority.High);
    }

    public uint RequestDirectDownloads(IReadOnlyList<string> remotePaths, string targetLocalDir)
    {
        ArgumentNullException.ThrowIfNull(remotePaths);
        if (remotePaths.Count == 0 || remotePaths.All(string.IsNullOrWhiteSpace))
            throw new ArgumentException("İndirilecek en az bir uzak yol belirtilmelidir.", nameof(remotePaths));
        if (string.IsNullOrWhiteSpace(targetLocalDir))
            throw new ArgumentException("Hedef yerel klasör belirtilmelidir.", nameof(targetLocalDir));

        uint batchId = (uint)Interlocked.Increment(ref _nextBatchId);
        _batchBaseDirs[batchId] = targetLocalDir;
        _batchPurposes[batchId] = FileTransferPurpose.DirectDownload;
        _batchStartUtc[batchId] = DateTime.UtcNow;
        _batchBytesTransferred[batchId] = 0;
        _channel.Enqueue(PacketCodec.BuildDirectDownloadMultiRequest(SessionId, batchId, remotePaths), SendPriority.High);
        return batchId;
    }

    public void RequestDirectDownload(string remotePath, string targetLocalDir)
        => RequestDirectDownloads([remotePath], targetLocalDir);

    public async Task<(bool Success, string CurrentPath, string Error, List<RemoteDirEntry> Entries)> RequestDirListAsync(string path)
    {
        uint reqId = (uint)Interlocked.Increment(ref _nextDirReqId);
        var tcs = new TaskCompletionSource<(bool, string, string, List<RemoteDirEntry>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingDirLists[reqId] = tcs;
        _channel.Enqueue(PacketCodec.BuildDirListRequest(SessionId, reqId, path), SendPriority.High);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using (cts.Token.Register(() => tcs.TrySetResult((false, path, "Zaman aşımı", []))))
        {
            var res = await tcs.Task.ConfigureAwait(false);
            _pendingDirLists.TryRemove(reqId, out _);
            return res;
        }
    }

    public uint UploadPaths(string[] localPaths, bool triggerPaste, string targetRemoteFolder = "")
    {
        var items = ExpandPaths(localPaths, out long totalSize);
        if (items.Count == 0) return 0;

        uint batchId = (uint)Interlocked.Increment(ref _nextBatchId);
        var purpose = string.IsNullOrWhiteSpace(targetRemoteFolder)
            ? FileTransferPurpose.ClipboardPaste
            : FileTransferPurpose.DirectUploadToPath;

        _batchPurposes[batchId] = purpose;
        _batchTotalBytes[batchId] = totalSize;
        _batchStartUtc[batchId] = DateTime.UtcNow;
        _batchBytesTransferred[batchId] = 0;
        _batchFileCounts[batchId] = items.Count(i => !i.IsDirectory);

        _ = Task.Run(async () =>
        {
            long sentTotal = 0;
            byte[] buffer = new byte[ChunkSize];

            foreach (var item in items)
            {
                if (_disposed || _cancelledBatches.ContainsKey(batchId) || !_channel.IsConnected)
                {
                    TransferBatchCompleted?.Invoke(batchId, purpose, true);
                    CleanupBatchTracking(batchId, keepRootPaths: false);
                    return;
                }

                uint fileId = (uint)Interlocked.Increment(ref _nextFileId);
                _channel.Enqueue(
                    PacketCodec.BuildFileTransferStart(SessionId, batchId, fileId, purpose, item.RelativePath, item.Size, item.IsDirectory, targetRemoteFolder),
                    SendPriority.Low);

                if (item.IsDirectory) continue;

                try
                {
                    using var fs = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ChunkSize, FileOptions.SequentialScan);
                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long offset = 0;
                    int read;
                    while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
                    {
                        if (_disposed || _cancelledBatches.ContainsKey(batchId) || !_channel.IsConnected)
                        {
                            TransferBatchCompleted?.Invoke(batchId, purpose, true);
                            CleanupBatchTracking(batchId, keepRootPaths: false);
                            return;
                        }

                        hasher.AppendData(buffer, 0, read);
                        _channel.Enqueue(PacketCodec.BuildFileTransferChunk(SessionId, fileId, offset, buffer.AsSpan(0, read)), SendPriority.Low);
                        offset += read;
                        sentTotal += read;
                        _batchBytesTransferred[batchId] = sentTotal;
                        TransferProgress?.Invoke(batchId, sentTotal, totalSize, item.RelativePath);
                        await Task.Delay(2).ConfigureAwait(false);
                    }
                    _channel.Enqueue(PacketCodec.BuildFileTransferComplete(SessionId, fileId, hasher.GetHashAndReset()), SendPriority.Low);
                }
                catch
                {
                    _channel.Enqueue(PacketCodec.BuildFileTransferComplete(SessionId, fileId, []), SendPriority.Low);
                }
            }

            if (_disposed || _cancelledBatches.ContainsKey(batchId) || !_channel.IsConnected)
            {
                TransferBatchCompleted?.Invoke(batchId, purpose, true);
                CleanupBatchTracking(batchId, keepRootPaths: false);
                return;
            }

            if (purpose == FileTransferPurpose.ClipboardPaste)
            {
                _channel.Enqueue(PacketCodec.BuildClipboardBatchReady(SessionId, batchId, triggerPaste), SendPriority.Low);
            }
            TransferProgress?.Invoke(batchId, totalSize, totalSize, "Tamamlandı");
            TransferBatchCompleted?.Invoke(batchId, purpose, false);
            CleanupBatchTracking(batchId, keepRootPaths: false);
        });

        return batchId;
    }

    public void CancelTransfers(uint batchId)
    {
        _cancelledBatches[batchId] = true;
        CleanupIncomingFilesForBatch(batchId);
        _channel.Enqueue(PacketCodec.BuildFileTransferCancel(SessionId, batchId), SendPriority.High);
        TransferBatchCompleted?.Invoke(batchId, _batchPurposes.GetValueOrDefault(batchId, FileTransferPurpose.DirectDownload), true);
    }

    public void EndSession()
    {
        _channel.Enqueue(PacketCodec.BuildSessionEnd(SessionId, "Teknisyen bağlantıyı kapattı."), SendPriority.High);
    }

    internal void HandlePacket(PacketType type, ReadOnlySpan<byte> payload)
    {
        switch (type)
        {
            case PacketType.VideoFrame:
                FrameReceived?.Invoke(PacketCodec.ReadVideoFrame(payload));
                break;
            case PacketType.CursorPosition:
            {
                var (_, nx, ny, vis, byCustomer) = PacketCodec.ReadCursorPosition(payload);
                CursorPositionReceived?.Invoke(nx, ny, vis, byCustomer);
                break;
            }
            case PacketType.ClipboardText:
                ClipboardTextReceived?.Invoke(PacketCodec.ReadClipboardText(payload).Text);
                break;
            case PacketType.ClipboardFilesAnnounce:
            {
                var (_, bid, total, files) = PacketCodec.ReadClipboardFilesAnnounce(payload);
                ClipboardFilesAnnounced?.Invoke(bid, total, files);
                break;
            }
            case PacketType.TransferBatchInfo:
            {
                var (_, bid, purpose, totalBytes, fileCount) = PacketCodec.ReadTransferBatchInfo(payload);
                _batchTotalBytes[bid] = totalBytes;
                _batchPurposes[bid] = purpose;
                _batchFileCounts[bid] = fileCount;
                _batchStartUtc.TryAdd(bid, DateTime.UtcNow);
                break;
            }
            case PacketType.FileTransferStart:
            {
                var (_, bid, fid, purpose, relPath, totalSize, isDir, _) = PacketCodec.ReadFileTransferStart(payload);
                if (_disposed || _cancelledBatches.ContainsKey(bid)) return;
                _batchPurposes.TryAdd(bid, purpose);
                _batchStartUtc.TryAdd(bid, DateTime.UtcNow);

                string baseDir = _batchBaseDirs.GetOrAdd(bid, _ => Path.Combine(Path.GetTempPath(), "AtoRemoteSupport_TechIn", bid.ToString()));
                Directory.CreateDirectory(baseDir);

                string safeDest;
                try { safeDest = AuthCrypto.SanitizeRelativePath(relPath, baseDir); }
                catch { return; }

                string topSeg = relPath.Replace('/', Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)[0];
                string topPath = Path.Combine(baseDir, topSeg);
                var roots = _batchRootPaths.GetOrAdd(bid, _ => []);
                lock (roots)
                {
                    if (!roots.Contains(topPath, StringComparer.OrdinalIgnoreCase))
                        roots.Add(topPath);
                }

                if (isDir)
                {
                    Directory.CreateDirectory(safeDest);
                    return;
                }

                string? parent = Path.GetDirectoryName(safeDest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                if (purpose == FileTransferPurpose.DirectDownload)
                    safeDest = TransferPathHelper.GetUniqueFilePath(safeDest);

                _incomingFiles[fid] = new IncomingFile
                {
                    BatchId = bid,
                    Purpose = purpose,
                    DestPath = safeDest,
                    TotalSize = totalSize,
                    Stream = new FileStream(safeDest, FileMode.Create, FileAccess.Write, FileShare.None, 65536),
                    Hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                };
                break;
            }
            case PacketType.FileTransferChunk:
            {
                var (_, fid, offset, data) = PacketCodec.ReadFileTransferChunk(payload);
                if (!_incomingFiles.TryGetValue(fid, out var st)) return;
                if (_disposed || _cancelledBatches.ContainsKey(st.BatchId)) return;
                if (st.Stream.Position != offset) st.Stream.Seek(offset, SeekOrigin.Begin);
                st.Stream.Write(data, 0, data.Length);
                st.Hasher.AppendData(data);

                long done = _batchBytesTransferred.AddOrUpdate(st.BatchId, data.Length, (_, old) => old + data.Length);
                long tot = _batchTotalBytes.GetValueOrDefault(st.BatchId, Math.Max(done, st.TotalSize));
                TransferProgress?.Invoke(st.BatchId, done, tot, Path.GetFileName(st.DestPath));
                break;
            }
            case PacketType.FileTransferComplete:
            {
                var (_, fid, expectedHash) = PacketCodec.ReadFileTransferComplete(payload);
                if (!_incomingFiles.TryRemove(fid, out var st)) return;
                byte[] actual = st.Hasher.GetHashAndReset();
                st.Hasher.Dispose();
                st.Stream.Dispose();
                if (!actual.AsSpan().SequenceEqual(expectedHash))
                {
                    try { File.Delete(st.DestPath); } catch { }
                }
                else if (st.Purpose == FileTransferPurpose.DirectDownload)
                {
                    DirectDownloadCompleted?.Invoke(st.DestPath);
                }
                break;
            }
            case PacketType.TransferBatchComplete:
            {
                var (_, bid, purpose, cancelled) = PacketCodec.ReadTransferBatchComplete(payload);
                if (cancelled)
                {
                    _cancelledBatches[bid] = true;
                    CleanupIncomingFilesForBatch(bid);
                }
                TransferBatchCompleted?.Invoke(bid, purpose, cancelled);
                CleanupBatchTracking(bid, keepRootPaths: purpose == FileTransferPurpose.ClipboardPaste && !cancelled);
                break;
            }
            case PacketType.ClipboardBatchReady:
            {
                var (_, bid, _) = PacketCodec.ReadClipboardBatchReady(payload);
                if (_batchPurposes.GetValueOrDefault(bid, FileTransferPurpose.ClipboardPaste) != FileTransferPurpose.ClipboardPaste)
                    break;
                _batchPurposes.TryRemove(bid, out _);
                if (_batchRootPaths.TryRemove(bid, out var roots) && roots.Count > 0)
                {
                    string[] valid;
                    lock (roots) { valid = roots.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray(); }
                    if (valid.Length > 0)
                        ClipboardFilesDownloaded?.Invoke(bid, valid);
                }
                break;
            }
            case PacketType.DirListResponse:
            {
                var (_, reqId, curPath, ok, err, entries) = PacketCodec.ReadDirListResponse(payload);
                if (_pendingDirLists.TryRemove(reqId, out var tcs))
                    tcs.TrySetResult((ok, curPath, err, entries));
                break;
            }
            case PacketType.ChatMessage:
            {
                var (sid, sender, text, ts) = PacketCodec.ReadChatMessage(payload);
                if (sid == SessionId)
                    ChatMessageReceived?.Invoke(sender, text, ts);
                break;
            }
            case PacketType.SessionEnd:
            {
                var (_, reason) = PacketCodec.ReadSessionEnd(payload);
                SessionEnded?.Invoke(reason);
                break;
            }
        }
    }

    private static List<(string FullPath, string RelativePath, long Size, bool IsDirectory)> ExpandPaths(string[] paths, out long totalSize)
    {
        var result = new List<(string, string, long, bool)>();
        totalSize = 0;

        foreach (string p in paths)
        {
            if (File.Exists(p))
            {
                var fi = new FileInfo(p);
                result.Add((fi.FullName, fi.Name, fi.Length, false));
                totalSize += fi.Length;
            }
            else if (Directory.Exists(p))
            {
                var rootInfo = new DirectoryInfo(p);
                string rootName = rootInfo.Name;
                result.Add((rootInfo.FullName, rootName, 0, true));

                foreach (string subDir in Directory.EnumerateDirectories(p, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.Combine(rootName, Path.GetRelativePath(p, subDir));
                    result.Add((subDir, rel, 0, true));
                }
                foreach (string file in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                {
                    var fi = new FileInfo(file);
                    string rel = Path.Combine(rootName, Path.GetRelativePath(p, file));
                    result.Add((fi.FullName, rel, fi.Length, false));
                    totalSize += fi.Length;
                }
            }
        }
        return result;
    }

    private void CleanupIncomingFilesForBatch(uint batchId)
    {
        foreach (var kv in _incomingFiles)
        {
            if (kv.Value.BatchId == batchId && _incomingFiles.TryRemove(kv.Key, out var st))
            {
                try { st.Hasher.Dispose(); } catch { }
                try { st.Stream.Dispose(); } catch { }
                try { if (File.Exists(st.DestPath)) File.Delete(st.DestPath); } catch { }
            }
        }
    }

    private void CleanupBatchTracking(uint batchId, bool keepRootPaths)
    {
        _batchBaseDirs.TryRemove(batchId, out _);
        _batchBytesTransferred.TryRemove(batchId, out _);
        _batchTotalBytes.TryRemove(batchId, out _);
        _batchStartUtc.TryRemove(batchId, out _);
        _batchFileCounts.TryRemove(batchId, out _);
        if (!keepRootPaths)
        {
            _batchRootPaths.TryRemove(batchId, out _);
            _batchPurposes.TryRemove(batchId, out _);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var kv in _incomingFiles)
        {
            if (_incomingFiles.TryRemove(kv.Key, out var f))
            {
                try { f.Hasher.Dispose(); } catch { }
                try { f.Stream.Dispose(); } catch { }
            }
        }
        _incomingFiles.Clear();
    }
}

public sealed class TechnicianClient : IAsyncDisposable
{
    private sealed class PendingConnect
    {
        public uint RequestId { get; init; }
        public string DeviceId { get; init; } = string.Empty;
        public string Password { get; init; } = string.Empty;
        public TaskCompletionSource<(bool Success, string Message, RemoteSession? Session)> Tcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly CancellationTokenSource _cts = new();
    private WebSocketChannel? _channel;
    private Task? _connTask;
    private Task? _pingTask;

    private string _serverUrl = string.Empty;
    private string _techKey = string.Empty;
    private string _techName = string.Empty;
    private int _nextReqId = 1;

    private readonly ConcurrentDictionary<uint, PendingConnect> _pendingByReq = new();
    private readonly ConcurrentDictionary<uint, PendingConnect> _pendingBySid = new();
    private readonly ConcurrentDictionary<uint, RemoteSession> _sessions = new();

    public bool IsConnected => _channel?.IsConnected == true;

    public event Action<string, bool>? ConnectionStatusChanged;
    public event Action<List<ServiceCallEntry>>? ServiceCallsUpdated;

    public void Start(string serverUrl, string techKey, string techName)
    {
        _serverUrl = serverUrl.Trim();
        _techKey = techKey;
        _techName = techName;
        _connTask ??= Task.Run(ConnectLoopAsync);
        _pingTask ??= Task.Run(PingLoopAsync);
    }

    public void Reconnect(string serverUrl, string techKey, string techName)
    {
        _serverUrl = serverUrl.Trim();
        _techKey = techKey;
        _techName = techName;
        _ = Task.Run(async () =>
        {
            if (_channel is not null)
                await _channel.CloseAsync("Yeniden bağlanılıyor").ConfigureAwait(false);
        });
    }

    public async Task<(bool Success, string Message, RemoteSession? Session)> ConnectAsync(string deviceId, string password, ConnectMode mode)
    {
        var ch = _channel;
        if (ch is null || !ch.IsConnected)
            return (false, "Relay sunucusuna bağlı değil.", null);

        string cleanId = AuthCrypto.NormalizeDeviceId(deviceId);
        if (cleanId.Length != 9)
            return (false, "Cihaz ID 9 haneli olmalıdır.", null);

        uint reqId = (uint)Interlocked.Increment(ref _nextReqId);
        var pending = new PendingConnect { RequestId = reqId, DeviceId = cleanId, Password = password };
        _pendingByReq[reqId] = pending;

        ch.Enqueue(PacketCodec.BuildConnectRequest(reqId, cleanId, mode), SendPriority.High);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (timeoutCts.Token.Register(() => pending.Tcs.TrySetResult((false, "Bağlantı isteği zaman aşımına uğradı.", null))))
        {
            var res = await pending.Tcs.Task.ConfigureAwait(false);
            _pendingByReq.TryRemove(reqId, out _);
            return res;
        }
    }

    private async Task ConnectLoopAsync()
    {
        int backoffMs = 1500;
        while (!_cts.IsCancellationRequested)
        {
            if (string.IsNullOrWhiteSpace(_serverUrl))
            {
                await Task.Delay(500, _cts.Token).ConfigureAwait(false);
                continue;
            }

            try
            {
                ConnectionStatusChanged?.Invoke("Relay sunucusuna bağlanılıyor...", false);
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                await ws.ConnectAsync(new Uri(_serverUrl), _cts.Token).ConfigureAwait(false);

                var ch = new WebSocketChannel(ws);
                _channel = ch;
                backoffMs = 1500;

                var discTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ch.PacketReceived += HandlePacketAsync;
                ch.Disconnected += _ => discTcs.TrySetResult();

                ch.Start();
                ch.Enqueue(PacketCodec.BuildRegisterTechnician(_techKey, _techName), SendPriority.High);

                await discTcs.Task.ConfigureAwait(false);
                await ch.DisposeAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }
            finally
            {
                _channel = null;
                foreach (var s in _sessions.Values)
                {
                    s.HandlePacket(PacketType.SessionEnd, PacketCodec.BuildSessionEnd(s.SessionId, "Relay bağlantısı koptu.").AsSpan(PacketCodec.HeaderSize));
                }
                _sessions.Clear();
                ConnectionStatusChanged?.Invoke("Relay bağlantısı yok", false);
            }

            try
            {
                await Task.Delay(backoffMs, _cts.Token).ConfigureAwait(false);
                backoffMs = Math.Min(8000, backoffMs + 1500);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task PingLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _cts.Token).ConfigureAwait(false);
                if (_channel?.IsConnected == true)
                    _channel.Enqueue(PacketCodec.BuildPing(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), SendPriority.High);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private Task HandlePacketAsync(PacketType type, ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> rawFrame)
    {
        switch (type)
        {
            case PacketType.RegisterTechnicianAck:
            {
                var (ok, msg) = PacketCodec.ReadRegisterTechnicianAck(payload.Span);
                ConnectionStatusChanged?.Invoke(ok ? "Relay Bağlı (Teknisyen Hazır)" : $"Yetki hatası: {msg}", ok);
                return Task.CompletedTask;
            }
            case PacketType.ServiceCallListUpdate:
            {
                var list = PacketCodec.ReadServiceCallListUpdate(payload.Span);
                ServiceCallsUpdated?.Invoke(list);
                return Task.CompletedTask;
            }
            case PacketType.AuthChallenge:
            {
                var (sid, salt, nonce) = PacketCodec.ReadAuthChallenge(payload.Span);
                // Match first pending password connection that hasn't bound a sessionId yet
                var pending = _pendingByReq.Values.FirstOrDefault();
                if (pending is null) return Task.CompletedTask;

                _pendingBySid[sid] = pending;
                byte[] pwdKey = AuthCrypto.ComputePasswordKey(pending.Password, salt);
                byte[] hmac = AuthCrypto.ComputeChallengeHmac(pwdKey, nonce);
                _channel?.Enqueue(PacketCodec.BuildAuthResponse(sid, hmac), SendPriority.High);
                return Task.CompletedTask;
            }
            case PacketType.SessionResult:
            {
                var (sid, reqId, accepted, msg, hostMachine, monitors) = PacketCodec.ReadSessionResult(payload.Span);
                PendingConnect? pending = null;
                if (reqId != 0) _pendingByReq.TryRemove(reqId, out pending);
                if (pending is null) _pendingBySid.TryRemove(sid, out pending);
                else _pendingBySid.TryRemove(sid, out _);

                if (pending is null) return Task.CompletedTask;

                if (accepted && _channel is not null)
                {
                    string techName = string.IsNullOrWhiteSpace(_techName) ? "Teknisyen" : _techName.Trim();
                    var session = new RemoteSession(sid, pending.DeviceId, hostMachine, monitors, _channel, techName);
                    _sessions[sid] = session;
                    pending.Tcs.TrySetResult((true, msg, session));
                }
                else
                {
                    pending.Tcs.TrySetResult((false, msg, null));
                }
                return Task.CompletedTask;
            }
            default:
            {
                if (PacketCodec.TryReadSessionId(type, payload.Span, out uint sid) && _sessions.TryGetValue(sid, out var session))
                {
                    session.HandlePacket(type, payload.Span);
                    if (type == PacketType.SessionEnd)
                    {
                        _sessions.TryRemove(sid, out _);
                        session.Dispose();
                    }
                }
                return Task.CompletedTask;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        foreach (var s in _sessions.Values) s.Dispose();
        _sessions.Clear();
        if (_channel is not null)
            await _channel.DisposeAsync().ConfigureAwait(false);
        try { if (_connTask is not null) await _connTask.ConfigureAwait(false); } catch { }
        try { if (_pingTask is not null) await _pingTask.ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
