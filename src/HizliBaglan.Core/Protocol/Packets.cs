using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace HizliBaglan.Core.Protocol;

public sealed record MonitorInfo(int Index, string Name, int Width, int Height, bool IsPrimary);

public sealed record ServiceCallEntry(
    string DeviceId,
    string CustomerName,
    string Note,
    string MachineName,
    long CreatedUnixMs);

public sealed record RemoteFileMetadata(string RelativePath, long Size, bool IsDirectory);

public sealed record RemoteDirEntry(string Name, string FullPath, bool IsDirectory, long Size, long ModifiedUnixMs);

public sealed record EncodedTile(ushort X, ushort Y, ushort W, ushort H, TileEncoding Encoding, byte[] Data);

public sealed record VideoFrameData(
    uint SessionId,
    uint FrameId,
    ushort Width,
    ushort Height,
    byte MonitorIndex,
    bool IsKeyFrame,
    List<EncodedTile> Tiles);

/// <summary>
/// Fast zero-overhead binary writer producing framed packets: [1B Type][4B Length LE][Payload].
/// </summary>
public sealed class BinaryPacketWriter
{
    private readonly ArrayBufferWriter<byte> _buffer;

    public BinaryPacketWriter(int initialCapacity = 256)
    {
        _buffer = new ArrayBufferWriter<byte>(initialCapacity);
        // Reserve 5-byte frame header
        _buffer.Advance(5);
    }

    public void WriteByte(byte value)
    {
        var span = _buffer.GetSpan(1);
        span[0] = value;
        _buffer.Advance(1);
    }

    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteUInt16(ushort value)
    {
        var span = _buffer.GetSpan(2);
        BinaryPrimitives.WriteUInt16LittleEndian(span, value);
        _buffer.Advance(2);
    }

    public void WriteInt32(int value)
    {
        var span = _buffer.GetSpan(4);
        BinaryPrimitives.WriteInt32LittleEndian(span, value);
        _buffer.Advance(4);
    }

    public void WriteUInt32(uint value)
    {
        var span = _buffer.GetSpan(4);
        BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        _buffer.Advance(4);
    }

    public void WriteInt64(long value)
    {
        var span = _buffer.GetSpan(8);
        BinaryPrimitives.WriteInt64LittleEndian(span, value);
        _buffer.Advance(8);
    }

    public void WriteSingle(float value)
    {
        var span = _buffer.GetSpan(4);
        BinaryPrimitives.WriteSingleLittleEndian(span, value);
        _buffer.Advance(4);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.Length > 0)
        {
            var span = _buffer.GetSpan(bytes.Length);
            bytes.CopyTo(span);
            _buffer.Advance(bytes.Length);
        }
    }

    public void WriteRawBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0)
        {
            var span = _buffer.GetSpan(bytes.Length);
            bytes.CopyTo(span);
            _buffer.Advance(bytes.Length);
        }
    }

    public void WriteString(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteInt32(0);
            return;
        }

        int byteCount = Encoding.UTF8.GetByteCount(value);
        WriteInt32(byteCount);
        var span = _buffer.GetSpan(byteCount);
        Encoding.UTF8.GetBytes(value, span);
        _buffer.Advance(byteCount);
    }

    public byte[] Build(PacketType type)
    {
        var written = _buffer.WrittenMemory.ToArray();
        written[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(written.AsSpan(1, 4), written.Length - 5);
        return written;
    }
}

public ref struct BinaryPacketReader
{
    private ReadOnlySpan<byte> _span;
    private int _offset;

    public BinaryPacketReader(ReadOnlySpan<byte> payload)
    {
        _span = payload;
        _offset = 0;
    }

    public int Remaining => _span.Length - _offset;

    public byte ReadByte()
    {
        EnsureAvailable(1);
        return _span[_offset++];
    }

    public bool ReadBool() => ReadByte() != 0;

    public ushort ReadUInt16()
    {
        EnsureAvailable(2);
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(_span.Slice(_offset, 2));
        _offset += 2;
        return v;
    }

    public int ReadInt32()
    {
        EnsureAvailable(4);
        int v = BinaryPrimitives.ReadInt32LittleEndian(_span.Slice(_offset, 4));
        _offset += 4;
        return v;
    }

    public uint ReadUInt32()
    {
        EnsureAvailable(4);
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(_span.Slice(_offset, 4));
        _offset += 4;
        return v;
    }

    public long ReadInt64()
    {
        EnsureAvailable(8);
        long v = BinaryPrimitives.ReadInt64LittleEndian(_span.Slice(_offset, 8));
        _offset += 8;
        return v;
    }

    public float ReadSingle()
    {
        EnsureAvailable(4);
        float v = BinaryPrimitives.ReadSingleLittleEndian(_span.Slice(_offset, 4));
        _offset += 4;
        return v;
    }

    public byte[] ReadBytes()
    {
        int len = ReadInt32();
        if (len < 0 || len > Remaining)
            throw new InvalidDataException($"Invalid byte array length: {len}");
        if (len == 0) return [];
        byte[] result = _span.Slice(_offset, len).ToArray();
        _offset += len;
        return result;
    }

    public ReadOnlySpan<byte> ReadBytesSpan(int length)
    {
        EnsureAvailable(length);
        var slice = _span.Slice(_offset, length);
        _offset += length;
        return slice;
    }

    public string ReadString()
    {
        int len = ReadInt32();
        if (len < 0 || len > Remaining)
            throw new InvalidDataException($"Invalid string length: {len}");
        if (len == 0) return string.Empty;
        string s = Encoding.UTF8.GetString(_span.Slice(_offset, len));
        _offset += len;
        return s;
    }

    private void EnsureAvailable(int count)
    {
        if (_offset + count > _span.Length)
            throw new InvalidDataException("Unexpected end of packet payload.");
    }
}

public static class PacketCodec
{
    public const int HeaderSize = 5;
    public const int MaxChatTextLength = 4000;

    public static bool TryReadSessionId(PacketType type, ReadOnlySpan<byte> payload, out uint sessionId)
    {
        // All session-scoped packets carry uint SessionId as their first 4 payload bytes.
        bool isSessionScoped = type is
            PacketType.AuthChallenge or
            PacketType.AuthResponse or
            PacketType.SessionResult or
            PacketType.SessionEnd or
            PacketType.VideoFrame or
            PacketType.FrameAck or
            PacketType.VideoSettings or
            PacketType.CursorPosition or
            PacketType.MouseEvent or
            PacketType.KeyEvent or
            PacketType.SpecialAction or
            PacketType.ClipboardText or
            PacketType.ClipboardFilesAnnounce or
            PacketType.ClipboardFilesRequest or
            PacketType.FileTransferStart or
            PacketType.FileTransferChunk or
            PacketType.FileTransferComplete or
            PacketType.ClipboardBatchReady or
            PacketType.FileTransferCancel or
            PacketType.DirListRequest or
            PacketType.DirListResponse or
            PacketType.DirectDownloadRequest or
            PacketType.DirectDownloadMultiRequest or
            PacketType.TransferBatchInfo or
            PacketType.TransferBatchComplete or
            PacketType.ChatMessage or
            PacketType.ScreenNudge;

        if (isSessionScoped && payload.Length >= 4)
        {
            sessionId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            return true;
        }

        sessionId = 0;
        return false;
    }

    public static byte[] BuildPing(long timestampMs)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteInt64(timestampMs);
        return w.Build(PacketType.Ping);
    }

    public static byte[] BuildPong(long timestampMs)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteInt64(timestampMs);
        return w.Build(PacketType.Pong);
    }

    public static byte[] BuildRegisterHost(string deviceId, string machineName, string userName)
    {
        var w = new BinaryPacketWriter(128);
        w.WriteString(deviceId);
        w.WriteString(machineName);
        w.WriteString(userName);
        return w.Build(PacketType.RegisterHost);
    }

    public static (string DeviceId, string MachineName, string UserName) ReadRegisterHost(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadString(), r.ReadString(), r.ReadString());
    }

    public static byte[] BuildRegisterHostAck(bool accepted, string message)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteBool(accepted);
        w.WriteString(message);
        return w.Build(PacketType.RegisterHostAck);
    }

    public static (bool Accepted, string Message) ReadRegisterHostAck(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadBool(), r.ReadString());
    }

    public static byte[] BuildRegisterTechnician(string techKey, string techName)
    {
        var w = new BinaryPacketWriter(128);
        w.WriteString(techKey);
        w.WriteString(techName);
        return w.Build(PacketType.RegisterTechnician);
    }

    public static (string TechKey, string TechName) ReadRegisterTechnician(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadString(), r.ReadString());
    }

    public static byte[] BuildRegisterTechnicianAck(bool accepted, string message)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteBool(accepted);
        w.WriteString(message);
        return w.Build(PacketType.RegisterTechnicianAck);
    }

    public static (bool Accepted, string Message) ReadRegisterTechnicianAck(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadBool(), r.ReadString());
    }

    public static byte[] BuildServiceCallCreate(string customerName, string note)
    {
        var w = new BinaryPacketWriter(128);
        w.WriteString(customerName);
        w.WriteString(note);
        return w.Build(PacketType.ServiceCallCreate);
    }

    public static (string CustomerName, string Note) ReadServiceCallCreate(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadString(), r.ReadString());
    }

    public static byte[] BuildServiceCallCancel()
    {
        var w = new BinaryPacketWriter(8);
        return w.Build(PacketType.ServiceCallCancel);
    }

    public static byte[] BuildServiceCallListUpdate(IReadOnlyList<ServiceCallEntry> calls)
    {
        var w = new BinaryPacketWriter(64 + calls.Count * 96);
        w.WriteInt32(calls.Count);
        foreach (var c in calls)
        {
            w.WriteString(c.DeviceId);
            w.WriteString(c.CustomerName);
            w.WriteString(c.Note);
            w.WriteString(c.MachineName);
            w.WriteInt64(c.CreatedUnixMs);
        }
        return w.Build(PacketType.ServiceCallListUpdate);
    }

    public static List<ServiceCallEntry> ReadServiceCallListUpdate(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        int count = r.ReadInt32();
        var list = new List<ServiceCallEntry>(Math.Clamp(count, 0, 4096));
        for (int i = 0; i < count; i++)
        {
            list.Add(new ServiceCallEntry(
                r.ReadString(),
                r.ReadString(),
                r.ReadString(),
                r.ReadString(),
                r.ReadInt64()));
        }
        return list;
    }

    public static byte[] BuildConnectRequest(uint clientRequestId, string targetDeviceId, ConnectMode mode)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteUInt32(clientRequestId);
        w.WriteString(targetDeviceId);
        w.WriteByte((byte)mode);
        return w.Build(PacketType.ConnectRequest);
    }

    public static (uint ClientRequestId, string TargetDeviceId, ConnectMode Mode) ReadConnectRequest(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadString(), (ConnectMode)r.ReadByte());
    }

    public static byte[] BuildIncomingSession(uint sessionId, uint clientRequestId, string techName, ConnectMode mode)
    {
        var w = new BinaryPacketWriter(96);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(clientRequestId);
        w.WriteString(techName);
        w.WriteByte((byte)mode);
        return w.Build(PacketType.IncomingSession);
    }

    public static (uint SessionId, uint ClientRequestId, string TechName, ConnectMode Mode) ReadIncomingSession(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadString(), (ConnectMode)r.ReadByte());
    }

    public static byte[] BuildAuthChallenge(uint sessionId, byte[] salt, byte[] nonce)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteUInt32(sessionId);
        w.WriteBytes(salt);
        w.WriteBytes(nonce);
        return w.Build(PacketType.AuthChallenge);
    }

    public static (uint SessionId, byte[] Salt, byte[] Nonce) ReadAuthChallenge(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadBytes(), r.ReadBytes());
    }

    public static byte[] BuildAuthResponse(uint sessionId, byte[] hmac)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteUInt32(sessionId);
        w.WriteBytes(hmac);
        return w.Build(PacketType.AuthResponse);
    }

    public static (uint SessionId, byte[] Hmac) ReadAuthResponse(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadBytes());
    }

    public static byte[] BuildSessionResult(
        uint sessionId,
        uint clientRequestId,
        bool accepted,
        string message,
        IReadOnlyList<MonitorInfo> monitors,
        string hostMachineName)
    {
        var w = new BinaryPacketWriter(256);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(clientRequestId);
        w.WriteBool(accepted);
        w.WriteString(message);
        w.WriteString(hostMachineName);
        w.WriteInt32(monitors.Count);
        foreach (var m in monitors)
        {
            w.WriteInt32(m.Index);
            w.WriteString(m.Name);
            w.WriteInt32(m.Width);
            w.WriteInt32(m.Height);
            w.WriteBool(m.IsPrimary);
        }
        return w.Build(PacketType.SessionResult);
    }

    public static (uint SessionId, uint ClientRequestId, bool Accepted, string Message, string HostMachineName, List<MonitorInfo> Monitors)
        ReadSessionResult(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sid = r.ReadUInt32();
        uint reqId = r.ReadUInt32();
        bool acc = r.ReadBool();
        string msg = r.ReadString();
        string host = r.ReadString();
        int count = r.ReadInt32();
        var monitors = new List<MonitorInfo>(Math.Clamp(count, 0, 32));
        for (int i = 0; i < count; i++)
        {
            monitors.Add(new MonitorInfo(r.ReadInt32(), r.ReadString(), r.ReadInt32(), r.ReadInt32(), r.ReadBool()));
        }
        return (sid, reqId, acc, msg, host, monitors);
    }

    public static byte[] BuildSessionEnd(uint sessionId, string reason)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteUInt32(sessionId);
        w.WriteString(reason);
        return w.Build(PacketType.SessionEnd);
    }

    public static (uint SessionId, string Reason) ReadSessionEnd(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadString());
    }

    public static byte[] BuildVideoFrame(
        uint sessionId,
        uint frameId,
        ushort width,
        ushort height,
        byte monitorIndex,
        bool isKeyFrame,
        IReadOnlyList<EncodedTile> tiles)
    {
        int estSize = 32;
        for (int i = 0; i < tiles.Count; i++) estSize += 13 + tiles[i].Data.Length;

        var w = new BinaryPacketWriter(estSize);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(frameId);
        w.WriteUInt16(width);
        w.WriteUInt16(height);
        w.WriteByte(monitorIndex);
        w.WriteBool(isKeyFrame);
        w.WriteUInt16((ushort)tiles.Count);
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            w.WriteUInt16(t.X);
            w.WriteUInt16(t.Y);
            w.WriteUInt16(t.W);
            w.WriteUInt16(t.H);
            w.WriteByte((byte)t.Encoding);
            w.WriteInt32(t.Data.Length);
            w.WriteRawBytes(t.Data);
        }
        return w.Build(PacketType.VideoFrame);
    }

    public static VideoFrameData ReadVideoFrame(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sid = r.ReadUInt32();
        uint fid = r.ReadUInt32();
        ushort width = r.ReadUInt16();
        ushort height = r.ReadUInt16();
        byte mon = r.ReadByte();
        bool key = r.ReadBool();
        ushort tileCount = r.ReadUInt16();
        var tiles = new List<EncodedTile>(tileCount);
        for (int i = 0; i < tileCount; i++)
        {
            ushort x = r.ReadUInt16();
            ushort y = r.ReadUInt16();
            ushort w = r.ReadUInt16();
            ushort h = r.ReadUInt16();
            TileEncoding enc = (TileEncoding)r.ReadByte();
            int len = r.ReadInt32();
            byte[] data = r.ReadBytesSpan(len).ToArray();
            tiles.Add(new EncodedTile(x, y, w, h, enc, data));
        }
        return new VideoFrameData(sid, fid, width, height, mon, key, tiles);
    }

    public static byte[] BuildFrameAck(uint sessionId, uint frameId)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(frameId);
        return w.Build(PacketType.FrameAck);
    }

    public static (uint SessionId, uint FrameId) ReadFrameAck(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32());
    }

    public static byte[] BuildVideoSettings(uint sessionId, byte monitorIndex, QualityPreset preset, byte maxFps)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteByte(monitorIndex);
        w.WriteByte((byte)preset);
        w.WriteByte(maxFps);
        return w.Build(PacketType.VideoSettings);
    }

    public static (uint SessionId, byte MonitorIndex, QualityPreset Preset, byte MaxFps) ReadVideoSettings(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadByte(), (QualityPreset)r.ReadByte(), r.ReadByte());
    }

    public static byte[] BuildMouseEvent(uint sessionId, MouseActionKind kind, float normX, float normY, short wheelDelta)
    {
        var w = new BinaryPacketWriter(24);
        w.WriteUInt32(sessionId);
        w.WriteByte((byte)kind);
        w.WriteSingle(normX);
        w.WriteSingle(normY);
        w.WriteUInt16((ushort)wheelDelta);
        return w.Build(PacketType.MouseEvent);
    }

    public static (uint SessionId, MouseActionKind Kind, float NormX, float NormY, short WheelDelta) ReadMouseEvent(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), (MouseActionKind)r.ReadByte(), r.ReadSingle(), r.ReadSingle(), (short)r.ReadUInt16());
    }

    public static byte[] BuildKeyEvent(uint sessionId, ushort virtualKey, ushort scanCode, bool isKeyUp, bool isExtended)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt16(virtualKey);
        w.WriteUInt16(scanCode);
        w.WriteBool(isKeyUp);
        w.WriteBool(isExtended);
        return w.Build(PacketType.KeyEvent);
    }

    public static (uint SessionId, ushort VirtualKey, ushort ScanCode, bool IsKeyUp, bool IsExtended) ReadKeyEvent(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt16(), r.ReadUInt16(), r.ReadBool(), r.ReadBool());
    }

    public static byte[] BuildSpecialAction(uint sessionId, SpecialActionKind action)
    {
        var w = new BinaryPacketWriter(12);
        w.WriteUInt32(sessionId);
        w.WriteByte((byte)action);
        return w.Build(PacketType.SpecialAction);
    }

    public static (uint SessionId, SpecialActionKind Action) ReadSpecialAction(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), (SpecialActionKind)r.ReadByte());
    }

    public static byte[] BuildCursorPosition(uint sessionId, float normX, float normY, bool visible, bool movedByRemoteUser)
    {
        var w = new BinaryPacketWriter(20);
        w.WriteUInt32(sessionId);
        w.WriteSingle(normX);
        w.WriteSingle(normY);
        w.WriteBool(visible);
        w.WriteBool(movedByRemoteUser);
        return w.Build(PacketType.CursorPosition);
    }

    public static (uint SessionId, float NormX, float NormY, bool Visible, bool MovedByRemoteUser) ReadCursorPosition(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadSingle(), r.ReadSingle(), r.ReadBool(), r.ReadBool());
    }

    public static byte[] BuildClipboardText(uint sessionId, string text)
    {
        var w = new BinaryPacketWriter(64 + text.Length * 2);
        w.WriteUInt32(sessionId);
        w.WriteString(text);
        return w.Build(PacketType.ClipboardText);
    }

    public static (uint SessionId, string Text) ReadClipboardText(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadString());
    }

    public static byte[] BuildClipboardFilesAnnounce(uint sessionId, uint batchId, long totalSize, IReadOnlyList<RemoteFileMetadata> files)
    {
        var w = new BinaryPacketWriter(128 + files.Count * 64);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteInt64(totalSize);
        w.WriteInt32(files.Count);
        foreach (var f in files)
        {
            w.WriteString(f.RelativePath);
            w.WriteInt64(f.Size);
            w.WriteBool(f.IsDirectory);
        }
        return w.Build(PacketType.ClipboardFilesAnnounce);
    }

    public static (uint SessionId, uint BatchId, long TotalSize, List<RemoteFileMetadata> Files) ReadClipboardFilesAnnounce(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sid = r.ReadUInt32();
        uint bid = r.ReadUInt32();
        long total = r.ReadInt64();
        int count = r.ReadInt32();
        var list = new List<RemoteFileMetadata>(Math.Clamp(count, 0, 10000));
        for (int i = 0; i < count; i++)
        {
            list.Add(new RemoteFileMetadata(r.ReadString(), r.ReadInt64(), r.ReadBool()));
        }
        return (sid, bid, total, list);
    }

    public static byte[] BuildClipboardFilesRequest(uint sessionId, uint batchId)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        return w.Build(PacketType.ClipboardFilesRequest);
    }

    public static (uint SessionId, uint BatchId) ReadClipboardFilesRequest(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32());
    }

    public static byte[] BuildFileTransferStart(
        uint sessionId,
        uint batchId,
        uint fileId,
        FileTransferPurpose purpose,
        string relativePath,
        long totalSize,
        bool isDirectory,
        string targetFolder = "")
    {
        var w = new BinaryPacketWriter(256);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteUInt32(fileId);
        w.WriteByte((byte)purpose);
        w.WriteString(relativePath);
        w.WriteInt64(totalSize);
        w.WriteBool(isDirectory);
        w.WriteString(targetFolder);
        return w.Build(PacketType.FileTransferStart);
    }

    public static (uint SessionId, uint BatchId, uint FileId, FileTransferPurpose Purpose, string RelativePath, long TotalSize, bool IsDirectory, string TargetFolder)
        ReadFileTransferStart(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (
            r.ReadUInt32(),
            r.ReadUInt32(),
            r.ReadUInt32(),
            (FileTransferPurpose)r.ReadByte(),
            r.ReadString(),
            r.ReadInt64(),
            r.ReadBool(),
            r.ReadString());
    }

    public static byte[] BuildFileTransferChunk(uint sessionId, uint fileId, long offset, ReadOnlySpan<byte> data)
    {
        var w = new BinaryPacketWriter(32 + data.Length);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(fileId);
        w.WriteInt64(offset);
        w.WriteBytes(data);
        return w.Build(PacketType.FileTransferChunk);
    }

    public static (uint SessionId, uint FileId, long Offset, byte[] Data) ReadFileTransferChunk(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadInt64(), r.ReadBytes());
    }

    public static byte[] BuildFileTransferComplete(uint sessionId, uint fileId, byte[] sha256)
    {
        var w = new BinaryPacketWriter(48);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(fileId);
        w.WriteBytes(sha256);
        return w.Build(PacketType.FileTransferComplete);
    }

    public static (uint SessionId, uint FileId, byte[] Sha256) ReadFileTransferComplete(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadBytes());
    }

    public static byte[] BuildClipboardBatchReady(uint sessionId, uint batchId, bool triggerPaste)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteBool(triggerPaste);
        return w.Build(PacketType.ClipboardBatchReady);
    }

    public static (uint SessionId, uint BatchId, bool TriggerPaste) ReadClipboardBatchReady(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadBool());
    }

    public static byte[] BuildFileTransferCancel(uint sessionId, uint batchId)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        return w.Build(PacketType.FileTransferCancel);
    }

    public static (uint SessionId, uint BatchId) ReadFileTransferCancel(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32());
    }

    public static byte[] BuildDirListRequest(uint sessionId, uint requestId, string path)
    {
        var w = new BinaryPacketWriter(64);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(requestId);
        w.WriteString(path);
        return w.Build(PacketType.DirListRequest);
    }

    public static (uint SessionId, uint RequestId, string Path) ReadDirListRequest(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadString());
    }

    public static byte[] BuildDirListResponse(uint sessionId, uint requestId, string currentPath, bool success, string error, IReadOnlyList<RemoteDirEntry> entries)
    {
        var w = new BinaryPacketWriter(128 + entries.Count * 64);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(requestId);
        w.WriteString(currentPath);
        w.WriteBool(success);
        w.WriteString(error);
        w.WriteInt32(entries.Count);
        foreach (var e in entries)
        {
            w.WriteString(e.Name);
            w.WriteString(e.FullPath);
            w.WriteBool(e.IsDirectory);
            w.WriteInt64(e.Size);
            w.WriteInt64(e.ModifiedUnixMs);
        }
        return w.Build(PacketType.DirListResponse);
    }

    public static (uint SessionId, uint RequestId, string CurrentPath, bool Success, string Error, List<RemoteDirEntry> Entries)
        ReadDirListResponse(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sid = r.ReadUInt32();
        uint reqId = r.ReadUInt32();
        string path = r.ReadString();
        bool ok = r.ReadBool();
        string err = r.ReadString();
        int count = r.ReadInt32();
        var list = new List<RemoteDirEntry>(Math.Clamp(count, 0, 20000));
        for (int i = 0; i < count; i++)
        {
            list.Add(new RemoteDirEntry(r.ReadString(), r.ReadString(), r.ReadBool(), r.ReadInt64(), r.ReadInt64()));
        }
        return (sid, reqId, path, ok, err, list);
    }

    public static byte[] BuildDirectDownloadRequest(uint sessionId, uint batchId, string remotePath)
    {
        var w = new BinaryPacketWriter(128);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteString(remotePath);
        return w.Build(PacketType.DirectDownloadRequest);
    }

    public static (uint SessionId, uint BatchId, string RemotePath) ReadDirectDownloadRequest(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadUInt32(), r.ReadString());
    }

    public static byte[] BuildDirectDownloadMultiRequest(uint sessionId, uint batchId, IReadOnlyList<string> remotePaths)
    {
        int count = remotePaths?.Count ?? 0;
        var w = new BinaryPacketWriter(64 + count * 64);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteInt32(count);
        if (remotePaths is not null)
        {
            foreach (string path in remotePaths)
            {
                w.WriteString(path ?? string.Empty);
            }
        }
        return w.Build(PacketType.DirectDownloadMultiRequest);
    }

    public static (uint SessionId, uint BatchId, List<string> RemotePaths) ReadDirectDownloadMultiRequest(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sessionId = r.ReadUInt32();
        uint batchId = r.ReadUInt32();
        int count = Math.Clamp(r.ReadInt32(), 0, 10000);
        var remotePaths = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            remotePaths.Add(r.ReadString());
        }
        return (sessionId, batchId, remotePaths);
    }

    public static byte[] BuildTransferBatchInfo(uint sessionId, uint batchId, FileTransferPurpose purpose, long totalBytes, int fileCount)
    {
        var w = new BinaryPacketWriter(32);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteByte((byte)purpose);
        w.WriteInt64(totalBytes);
        w.WriteInt32(fileCount);
        return w.Build(PacketType.TransferBatchInfo);
    }

    public static (uint SessionId, uint BatchId, FileTransferPurpose Purpose, long TotalBytes, int FileCount)
        ReadTransferBatchInfo(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (
            r.ReadUInt32(),
            r.ReadUInt32(),
            (FileTransferPurpose)r.ReadByte(),
            r.ReadInt64(),
            r.ReadInt32());
    }

    public static byte[] BuildTransferBatchComplete(uint sessionId, uint batchId, FileTransferPurpose purpose, bool cancelled)
    {
        var w = new BinaryPacketWriter(16);
        w.WriteUInt32(sessionId);
        w.WriteUInt32(batchId);
        w.WriteByte((byte)purpose);
        w.WriteBool(cancelled);
        return w.Build(PacketType.TransferBatchComplete);
    }

    public static (uint SessionId, uint BatchId, FileTransferPurpose Purpose, bool Cancelled)
        ReadTransferBatchComplete(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (
            r.ReadUInt32(),
            r.ReadUInt32(),
            (FileTransferPurpose)r.ReadByte(),
            r.ReadBool());
    }

    public static byte[] BuildChatMessage(uint sessionId, string senderName, string text, long sentUnixMs)
    {
        string safeSender = senderName ?? string.Empty;
        string clampedText = ClampChatText(text);
        var w = new BinaryPacketWriter(64 + Encoding.UTF8.GetByteCount(safeSender) + Encoding.UTF8.GetByteCount(clampedText));
        w.WriteUInt32(sessionId);
        w.WriteString(safeSender);
        w.WriteString(clampedText);
        w.WriteInt64(sentUnixMs);
        return w.Build(PacketType.ChatMessage);
    }

    public static (uint SessionId, string SenderName, string Text, long SentUnixMs) ReadChatMessage(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        uint sessionId = r.ReadUInt32();
        string senderName = r.ReadString();
        string text = ClampChatText(r.ReadString());
        long sentUnixMs = r.ReadInt64();
        return (sessionId, senderName, text, sentUnixMs);
    }

    public static byte[] BuildScreenNudge(uint sessionId, string senderName)
    {
        string safeSender = senderName ?? string.Empty;
        var w = new BinaryPacketWriter(32 + Encoding.UTF8.GetByteCount(safeSender));
        w.WriteUInt32(sessionId);
        w.WriteString(safeSender);
        return w.Build(PacketType.ScreenNudge);
    }

    public static (uint SessionId, string SenderName) ReadScreenNudge(ReadOnlySpan<byte> payload)
    {
        var r = new BinaryPacketReader(payload);
        return (r.ReadUInt32(), r.ReadString());
    }

    private static string ClampChatText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (text.Length <= MaxChatTextLength)
            return text;

        int len = MaxChatTextLength;
        if (char.IsHighSurrogate(text[len - 1]))
            len--;
        return text[..len];
    }
}
