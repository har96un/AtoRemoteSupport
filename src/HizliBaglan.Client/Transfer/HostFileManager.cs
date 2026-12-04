using System.Collections.Concurrent;
using System.Security.Cryptography;
using HizliBaglan.Client.Clipboard;
using HizliBaglan.Client.Input;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Transport;

namespace HizliBaglan.Client.Transfer;

public sealed class HostFileManager : IDisposable
{
    private const int ChunkSize = 64 * 1024;

    private sealed class OutgoingBatch
    {
        public uint BatchId { get; init; }
        public long TotalSize { get; init; }
        public List<(string FullPath, string RelativePath, long Size, bool IsDirectory)> Items { get; init; } = [];
    }

    private sealed class IncomingFileState
    {
        public uint BatchId { get; init; }
        public uint FileId { get; init; }
        public FileTransferPurpose Purpose { get; init; }
        public string DestPath { get; init; } = string.Empty;
        public FileStream Stream { get; init; } = null!;
        public IncrementalHash Hasher { get; init; } = null!;
    }

    private readonly uint _sessionId;
    private readonly WebSocketChannel _channel;
    private readonly ClipboardMonitor _clipboard;
    private readonly string _sessionTempRoot;
    private readonly ConcurrentDictionary<uint, OutgoingBatch> _announcedBatches = new();
    private readonly ConcurrentDictionary<uint, IncomingFileState> _incomingFiles = new();
    private readonly ConcurrentDictionary<uint, List<string>> _batchRootPaths = new();
    private readonly ConcurrentDictionary<uint, string> _batchBaseDirs = new();
    private readonly ConcurrentDictionary<uint, bool> _cancelledBatches = new();
    private int _nextBatchId = 1;
    private int _nextFileId = 1;
    private volatile bool _disposed;

    public HostFileManager(uint sessionId, WebSocketChannel channel, ClipboardMonitor clipboard)
    {
        _sessionId = sessionId;
        _channel = channel;
        _clipboard = clipboard;
        _sessionTempRoot = Path.Combine(Path.GetTempPath(), "AtoRemoteSupport_HostIn", $"{sessionId}_{Guid.NewGuid():N}");
    }

    public void AnnounceCopiedFiles(string[] paths)
    {
        if (_disposed) return;

        var items = ExpandPaths(paths, out long totalSize);
        if (items.Count == 0) return;

        uint batchId = (uint)Interlocked.Increment(ref _nextBatchId);
        _announcedBatches[batchId] = new OutgoingBatch { BatchId = batchId, TotalSize = totalSize, Items = items };

        var meta = items.Select(x => new RemoteFileMetadata(x.RelativePath, x.Size, x.IsDirectory)).ToList();
        _channel.Enqueue(PacketCodec.BuildClipboardFilesAnnounce(_sessionId, batchId, totalSize, meta), SendPriority.High);
    }

    public void HandleClipboardFilesRequest(uint batchId)
    {
        if (_disposed || !_announcedBatches.TryGetValue(batchId, out var batch))
            return;

        _ = Task.Run(() => StreamBatchAsync(batch, FileTransferPurpose.ClipboardPaste, batch.TotalSize));
    }

    public void HandleDirectDownloadRequest(uint batchId, string remotePath)
    {
        HandleDirectDownloadMultiRequest(batchId, [remotePath]);
    }

    public void HandleDirectDownloadMultiRequest(uint batchId, IReadOnlyList<string> remotePaths)
    {
        if (_disposed) return;

        var validPaths = remotePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .ToArray();

        var items = ExpandPaths(validPaths, out long totalSize);
        if (items.Count == 0)
        {
            _channel.Enqueue(
                PacketCodec.BuildTransferBatchComplete(_sessionId, batchId, FileTransferPurpose.DirectDownload, cancelled: false),
                SendPriority.Low);
            return;
        }

        var batch = new OutgoingBatch { BatchId = batchId, TotalSize = totalSize, Items = items };
        _ = Task.Run(() => StreamBatchAsync(batch, FileTransferPurpose.DirectDownload, totalSize));
    }

    public void HandleDirListRequest(uint requestId, string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                var roots = new List<RemoteDirEntry>();
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

                if (Directory.Exists(desktop)) roots.Add(new RemoteDirEntry("Masaüstü", desktop, true, 0, 0));
                if (Directory.Exists(docs)) roots.Add(new RemoteDirEntry("Belgeler", docs, true, 0, 0));
                if (Directory.Exists(downloads)) roots.Add(new RemoteDirEntry("İndirilenler", downloads, true, 0, 0));

                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                {
                    roots.Add(new RemoteDirEntry($"{d.Name} ({d.VolumeLabel})", d.RootDirectory.FullName, true, d.TotalSize, 0));
                }

                _channel.Enqueue(PacketCodec.BuildDirListResponse(_sessionId, requestId, "", true, "", roots), SendPriority.Low);
                return;
            }

            var di = new DirectoryInfo(path);
            if (!di.Exists)
            {
                _channel.Enqueue(PacketCodec.BuildDirListResponse(_sessionId, requestId, path, false, "Klasör bulunamadı", []), SendPriority.Low);
                return;
            }

            var entries = new List<RemoteDirEntry>();
            foreach (var sub in di.EnumerateDirectories())
            {
                try
                {
                    entries.Add(new RemoteDirEntry(sub.Name, sub.FullName, true, 0, new DateTimeOffset(sub.LastWriteTimeUtc).ToUnixTimeMilliseconds()));
                }
                catch { }
            }
            foreach (var f in di.EnumerateFiles())
            {
                try
                {
                    entries.Add(new RemoteDirEntry(f.Name, f.FullName, false, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()));
                }
                catch { }
            }

            _channel.Enqueue(PacketCodec.BuildDirListResponse(_sessionId, requestId, di.FullName, true, "", entries), SendPriority.Low);
        }
        catch (Exception ex)
        {
            _channel.Enqueue(PacketCodec.BuildDirListResponse(_sessionId, requestId, path, false, ex.Message, []), SendPriority.Low);
        }
    }

    public void HandleFileTransferStart(ReadOnlySpan<byte> payload)
    {
        var (_, batchId, fileId, purpose, relPath, _, isDir, targetFolder) = PacketCodec.ReadFileTransferStart(payload);

        if (_disposed || _cancelledBatches.ContainsKey(batchId))
            return;

        string baseDir = purpose == FileTransferPurpose.DirectUploadToPath && !string.IsNullOrWhiteSpace(targetFolder) && Directory.Exists(targetFolder)
            ? targetFolder
            : _batchBaseDirs.GetOrAdd(batchId, _ => Path.Combine(_sessionTempRoot, batchId.ToString()));

        Directory.CreateDirectory(baseDir);

        string safeDest;
        try
        {
            safeDest = AuthCrypto.SanitizeRelativePath(relPath, baseDir);
        }
        catch
        {
            return;
        }

        // Track top-level items for CF_HDROP
        string[] segments = relPath.Replace('/', Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 0)
        {
            string topPath = Path.Combine(baseDir, segments[0]);
            var roots = _batchRootPaths.GetOrAdd(batchId, _ => []);
            lock (roots)
            {
                if (!roots.Contains(topPath, StringComparer.OrdinalIgnoreCase))
                    roots.Add(topPath);
            }
        }

        if (isDir)
        {
            Directory.CreateDirectory(safeDest);
            return;
        }

        string? parent = Path.GetDirectoryName(safeDest);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        if (purpose == FileTransferPurpose.DirectUploadToPath)
        {
            safeDest = TransferPathHelper.GetUniqueFilePath(safeDest);
        }

        var fs = new FileStream(safeDest, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        _incomingFiles[fileId] = new IncomingFileState
        {
            BatchId = batchId,
            FileId = fileId,
            Purpose = purpose,
            DestPath = safeDest,
            Stream = fs,
            Hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        };
    }

    public void HandleFileTransferChunk(ReadOnlySpan<byte> payload)
    {
        if (_disposed) return;

        var (_, fileId, offset, data) = PacketCodec.ReadFileTransferChunk(payload);
        if (!_incomingFiles.TryGetValue(fileId, out var state)) return;
        if (state.Stream.Position != offset) state.Stream.Seek(offset, SeekOrigin.Begin);
        state.Stream.Write(data, 0, data.Length);
        state.Hasher.AppendData(data);
    }

    public void HandleFileTransferComplete(ReadOnlySpan<byte> payload)
    {
        if (_disposed) return;

        var (_, fileId, expectedHash) = PacketCodec.ReadFileTransferComplete(payload);
        if (!_incomingFiles.TryRemove(fileId, out var state)) return;

        byte[] actualHash = state.Hasher.GetHashAndReset();
        state.Hasher.Dispose();
        state.Stream.Dispose();

        if (!actualHash.AsSpan().SequenceEqual(expectedHash))
        {
            try { File.Delete(state.DestPath); } catch { }
        }
    }

    public void HandleClipboardBatchReady(uint batchId, bool triggerPaste)
    {
        if (_disposed) return;

        if (!_batchRootPaths.TryRemove(batchId, out var roots) || roots.Count == 0)
            return;

        string[] existing;
        lock (roots)
        {
            existing = roots.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        }
        if (existing.Length == 0) return;

        _clipboard.SetRemoteFiles(existing);
        if (triggerPaste)
        {
            Thread.Sleep(120);
            NativeInput.SendCtrlV();
        }
    }

    public void HandleCancel(uint batchId)
    {
        _cancelledBatches[batchId] = true;
        foreach (var kvp in _incomingFiles.Where(x => x.Value.BatchId == batchId).ToList())
        {
            if (_incomingFiles.TryRemove(kvp.Key, out var state))
            {
                try { state.Hasher.Dispose(); } catch { }
                try { state.Stream.Dispose(); } catch { }
                try { File.Delete(state.DestPath); } catch { }
            }
        }
    }

    private async Task StreamBatchAsync(OutgoingBatch batch, FileTransferPurpose purpose, long totalSize)
    {
        if (_disposed || !_channel.IsConnected)
            return;

        int fileCount = batch.Items.Count(i => !i.IsDirectory);
        _channel.Enqueue(
            PacketCodec.BuildTransferBatchInfo(_sessionId, batch.BatchId, purpose, totalSize, fileCount),
            SendPriority.Low);

        byte[] buffer = new byte[ChunkSize];

        foreach (var item in batch.Items)
        {
            if (_disposed || !_channel.IsConnected)
                return;

            if (_cancelledBatches.ContainsKey(batch.BatchId))
            {
                _channel.Enqueue(
                    PacketCodec.BuildTransferBatchComplete(_sessionId, batch.BatchId, purpose, cancelled: true),
                    SendPriority.Low);
                return;
            }

            uint fileId = (uint)Interlocked.Increment(ref _nextFileId);
            _channel.Enqueue(
                PacketCodec.BuildFileTransferStart(_sessionId, batch.BatchId, fileId, purpose, item.RelativePath, item.Size, item.IsDirectory),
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
                    if (_disposed || !_channel.IsConnected)
                        return;

                    if (_cancelledBatches.ContainsKey(batch.BatchId))
                    {
                        _channel.Enqueue(
                            PacketCodec.BuildTransferBatchComplete(_sessionId, batch.BatchId, purpose, cancelled: true),
                            SendPriority.Low);
                        return;
                    }

                    hasher.AppendData(buffer, 0, read);
                    _channel.Enqueue(PacketCodec.BuildFileTransferChunk(_sessionId, fileId, offset, buffer.AsSpan(0, read)), SendPriority.Low);
                    offset += read;
                    await Task.Delay(2).ConfigureAwait(false); // yield so video/input queues stay snappy
                }
                _channel.Enqueue(PacketCodec.BuildFileTransferComplete(_sessionId, fileId, hasher.GetHashAndReset()), SendPriority.Low);
            }
            catch
            {
                _channel.Enqueue(PacketCodec.BuildFileTransferComplete(_sessionId, fileId, []), SendPriority.Low);
            }
        }

        if (_disposed || !_channel.IsConnected)
            return;

        if (_cancelledBatches.ContainsKey(batch.BatchId))
        {
            _channel.Enqueue(
                PacketCodec.BuildTransferBatchComplete(_sessionId, batch.BatchId, purpose, cancelled: true),
                SendPriority.Low);
            return;
        }

        if (purpose == FileTransferPurpose.ClipboardPaste)
        {
            _channel.Enqueue(PacketCodec.BuildClipboardBatchReady(_sessionId, batch.BatchId, triggerPaste: false), SendPriority.Low);
        }

        _channel.Enqueue(
            PacketCodec.BuildTransferBatchComplete(_sessionId, batch.BatchId, purpose, cancelled: false),
            SendPriority.Low);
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

    public void Dispose()
    {
        _disposed = true;
        foreach (uint fileId in _incomingFiles.Keys.ToList())
        {
            if (_incomingFiles.TryRemove(fileId, out var state))
            {
                try { state.Hasher.Dispose(); } catch { }
                try { state.Stream.Dispose(); } catch { }
            }
        }
        _incomingFiles.Clear();
        _announcedBatches.Clear();
        _batchRootPaths.Clear();
        _batchBaseDirs.Clear();
        _cancelledBatches.Clear();
        TransferPathHelper.CleanupDirectorySafe(_sessionTempRoot);
    }
}
