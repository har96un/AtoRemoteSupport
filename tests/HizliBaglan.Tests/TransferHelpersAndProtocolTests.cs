using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Transfer;
using HizliBaglan.Core.Transport;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class TransferHelpersAndProtocolTests
{
    [Fact]
    public void PacketCodec_RoundTrips_DirectDownloadMultiRequest_AndReadsSessionId()
    {
        const uint sessionId = 12345;
        const uint batchId = 67890;
        var paths = new[]
        {
            @"C:\Kullanıcılar\Ayşe\Belgeler\rapor.pdf",
            @"D:\Arşiv\Görseller\Ekran Görüntüsü (1).png",
            @"C:\Temp\extensionless"
        };

        byte[] pkt = PacketCodec.BuildDirectDownloadMultiRequest(sessionId, batchId, paths);
        Assert.Equal((byte)PacketType.DirectDownloadMultiRequest, pkt[0]);

        var payload = pkt.AsSpan(PacketCodec.HeaderSize);
        Assert.True(PacketCodec.TryReadSessionId(PacketType.DirectDownloadMultiRequest, payload, out uint parsedSid));
        Assert.Equal(sessionId, parsedSid);

        var decoded = PacketCodec.ReadDirectDownloadMultiRequest(payload);
        Assert.Equal(sessionId, decoded.SessionId);
        Assert.Equal(batchId, decoded.BatchId);
        Assert.Equal(paths, decoded.RemotePaths);

        // Empty list round-trips cleanly
        byte[] emptyPkt = PacketCodec.BuildDirectDownloadMultiRequest(sessionId, batchId + 1, []);
        var emptyDecoded = PacketCodec.ReadDirectDownloadMultiRequest(emptyPkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(sessionId, emptyDecoded.SessionId);
        Assert.Equal(batchId + 1, emptyDecoded.BatchId);
        Assert.Empty(emptyDecoded.RemotePaths);
    }

    [Fact]
    public void PacketCodec_RoundTrips_TransferBatchInfo_AndReadsSessionId()
    {
        const uint sessionId = 998877;
        const uint batchId = 445566;
        const long totalBytes = 5_368_709_120L; // 5 GiB (> int.MaxValue)
        const int fileCount = 42;

        foreach (var purpose in new[]
        {
            FileTransferPurpose.ClipboardPaste,
            FileTransferPurpose.DirectDownload,
            FileTransferPurpose.DirectUploadToPath
        })
        {
            byte[] pkt = PacketCodec.BuildTransferBatchInfo(sessionId, batchId, purpose, totalBytes, fileCount);
            Assert.Equal((byte)PacketType.TransferBatchInfo, pkt[0]);

            var payload = pkt.AsSpan(PacketCodec.HeaderSize);
            Assert.True(PacketCodec.TryReadSessionId(PacketType.TransferBatchInfo, payload, out uint parsedSid));
            Assert.Equal(sessionId, parsedSid);

            var decoded = PacketCodec.ReadTransferBatchInfo(payload);
            Assert.Equal(sessionId, decoded.SessionId);
            Assert.Equal(batchId, decoded.BatchId);
            Assert.Equal(purpose, decoded.Purpose);
            Assert.Equal(totalBytes, decoded.TotalBytes);
            Assert.Equal(fileCount, decoded.FileCount);
        }
    }

    [Fact]
    public void PacketCodec_RoundTrips_TransferBatchComplete_AndReadsSessionId()
    {
        const uint sessionId = 112233;
        const uint batchId = 778899;

        foreach (bool cancelled in new[] { false, true })
        {
            byte[] pkt = PacketCodec.BuildTransferBatchComplete(sessionId, batchId, FileTransferPurpose.DirectDownload, cancelled);
            Assert.Equal((byte)PacketType.TransferBatchComplete, pkt[0]);

            var payload = pkt.AsSpan(PacketCodec.HeaderSize);
            Assert.True(PacketCodec.TryReadSessionId(PacketType.TransferBatchComplete, payload, out uint parsedSid));
            Assert.Equal(sessionId, parsedSid);

            var decoded = PacketCodec.ReadTransferBatchComplete(payload);
            Assert.Equal(sessionId, decoded.SessionId);
            Assert.Equal(batchId, decoded.BatchId);
            Assert.Equal(FileTransferPurpose.DirectDownload, decoded.Purpose);
            Assert.Equal(cancelled, decoded.Cancelled);
        }
    }

    [Fact]
    public void WebSocketChannel_GetDefaultPriority_RoutesTransferBatchPacketsToLow()
    {
        Assert.Equal(SendPriority.Low, WebSocketChannel.GetDefaultPriority(PacketType.TransferBatchInfo));
        Assert.Equal(SendPriority.Low, WebSocketChannel.GetDefaultPriority(PacketType.TransferBatchComplete));
        Assert.Equal(SendPriority.High, WebSocketChannel.GetDefaultPriority(PacketType.DirectDownloadMultiRequest));
    }

    [Fact]
    public void TransferPathHelper_GetUniqueFilePath_HandlesNonExistentCollisionsAndExtensionless()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanUniquePath_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string docPath = Path.Combine(tempRoot, "doc.txt");
            Assert.Equal(docPath, TransferPathHelper.GetUniqueFilePath(docPath));

            File.WriteAllText(docPath, "v0");
            string firstCollision = TransferPathHelper.GetUniqueFilePath(docPath);
            Assert.Equal(Path.Combine(tempRoot, "doc (1).txt"), firstCollision);

            File.WriteAllText(firstCollision, "v1");
            string secondCollision = TransferPathHelper.GetUniqueFilePath(docPath);
            Assert.Equal(Path.Combine(tempRoot, "doc (2).txt"), secondCollision);

            // Extensionless files
            string extlessPath = Path.Combine(tempRoot, "README");
            Assert.Equal(extlessPath, TransferPathHelper.GetUniqueFilePath(extlessPath));

            File.WriteAllText(extlessPath, "r0");
            string extless1 = TransferPathHelper.GetUniqueFilePath(extlessPath);
            Assert.Equal(Path.Combine(tempRoot, "README (1)"), extless1);

            File.WriteAllText(extless1, "r1");
            string extless2 = TransferPathHelper.GetUniqueFilePath(extlessPath);
            Assert.Equal(Path.Combine(tempRoot, "README (2)"), extless2);
        }
        finally
        {
            TransferPathHelper.CleanupDirectorySafe(tempRoot);
        }
    }

    [Fact]
    public void TransferPathHelper_CleanupDirectorySafe_DeletesNestedTreeAndIgnoresMissing()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanCleanupSafe_{Guid.NewGuid():N}");
        string missingDir = Path.Combine(tempRoot, "does-not-exist");
        string nestedDir = Path.Combine(tempRoot, "a", "b", "c");
        Directory.CreateDirectory(nestedDir);

        try
        {
            string topFile = Path.Combine(tempRoot, "root.bin");
            string deepFile = Path.Combine(nestedDir, "deep.txt");
            File.WriteAllBytes(topFile, [1, 2, 3]);
            File.WriteAllText(deepFile, "nested");
            File.SetAttributes(deepFile, FileAttributes.ReadOnly);

            // Missing directory does not throw
            TransferPathHelper.CleanupDirectorySafe(missingDir);
            TransferPathHelper.CleanupDirectorySafe(string.Empty);

            // Nested tree including read-only file is completely deleted
            TransferPathHelper.CleanupDirectorySafe(tempRoot);
            Assert.False(Directory.Exists(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                TransferPathHelper.CleanupDirectorySafe(tempRoot);
        }
    }

    [Fact]
    public void TransferPathHelper_CleanupStaleSubdirectories_DeletesOlderThan24hAndPreservesNewer()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"HizliBaglanStaleCleanup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            DateTime fixedNow = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

            string staleDir = Path.Combine(tempRoot, "stale-25h");
            string staleNested = Path.Combine(staleDir, "nested");
            Directory.CreateDirectory(staleNested);
            string staleFile = Path.Combine(staleNested, "old.dat");
            File.WriteAllText(staleFile, "old");

            DateTime oldTime = fixedNow.AddHours(-25);
            File.SetLastWriteTimeUtc(staleFile, oldTime);
            Directory.SetLastWriteTimeUtc(staleNested, oldTime);
            Directory.SetLastWriteTimeUtc(staleDir, oldTime);

            string freshDir = Path.Combine(tempRoot, "fresh-23h");
            Directory.CreateDirectory(freshDir);
            string freshFile = Path.Combine(freshDir, "new.dat");
            File.WriteAllText(freshFile, "new");

            DateTime recentTime = fixedNow.AddHours(-23);
            File.SetLastWriteTimeUtc(freshFile, recentTime);
            Directory.SetLastWriteTimeUtc(freshDir, recentTime);

            // Directory timestamp is old, but nested file timestamp is recent -> must be preserved
            string oldDirWithFreshFile = Path.Combine(tempRoot, "old-dir-fresh-file");
            Directory.CreateDirectory(oldDirWithFreshFile);
            string activeFile = Path.Combine(oldDirWithFreshFile, "active.dat");
            File.WriteAllText(activeFile, "active");
            File.SetLastWriteTimeUtc(activeFile, fixedNow.AddHours(-2));
            Directory.SetLastWriteTimeUtc(oldDirWithFreshFile, fixedNow.AddHours(-30));

            int deleted = TransferPathHelper.CleanupStaleSubdirectories(
                tempRoot,
                TimeSpan.FromHours(24),
                () => fixedNow);

            Assert.Equal(1, deleted);
            Assert.False(Directory.Exists(staleDir));
            Assert.True(Directory.Exists(freshDir));
            Assert.True(File.Exists(freshFile));
            Assert.True(Directory.Exists(oldDirWithFreshFile));
            Assert.True(File.Exists(activeFile));

            // Missing parent directory returns 0 without throwing
            Assert.Equal(0, TransferPathHelper.CleanupStaleSubdirectories(
                Path.Combine(tempRoot, "missing"),
                TimeSpan.FromHours(24),
                () => fixedNow));
        }
        finally
        {
            TransferPathHelper.CleanupDirectorySafe(tempRoot);
        }
    }

    [Fact]
    public void TransferPathHelper_FormatTransferSpeed_FormatsAllUnitsInvariantly()
    {
        Assert.Equal("0 B/s", TransferPathHelper.FormatTransferSpeed(0));
        Assert.Equal("0 B/s", TransferPathHelper.FormatTransferSpeed(-100));
        Assert.Equal("0 B/s", TransferPathHelper.FormatTransferSpeed(double.NaN));
        Assert.Equal("0 B/s", TransferPathHelper.FormatTransferSpeed(double.PositiveInfinity));

        Assert.Equal("512 B/s", TransferPathHelper.FormatTransferSpeed(512));
        Assert.Equal("1023 B/s", TransferPathHelper.FormatTransferSpeed(1023));

        Assert.Equal("1 KB/s", TransferPathHelper.FormatTransferSpeed(1024));
        Assert.Equal("512 KB/s", TransferPathHelper.FormatTransferSpeed(512 * 1024));

        Assert.Equal("1.5 MB/s", TransferPathHelper.FormatTransferSpeed(1.5 * 1024 * 1024));
        Assert.Equal("25.0 MB/s", TransferPathHelper.FormatTransferSpeed(25.0 * 1024 * 1024));

        Assert.Equal("1.25 GB/s", TransferPathHelper.FormatTransferSpeed(1.25 * 1024 * 1024 * 1024));
    }
}
