using System.Buffers;
using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Threading.Channels;
using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Core.Transport;

public enum SendPriority
{
    High = 0,   // Control, Auth, Ping/Pong, Input, FrameAck
    Normal = 1, // VideoFrame
    Low = 2     // FileTransferChunk, DirList
}

public sealed class WebSocketChannel : IAsyncDisposable
{
    public const int MaxMessageSize = 16 * 1024 * 1024;

    private readonly WebSocket _ws;
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<byte[]> _highQueue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<byte[]> _normalQueue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<byte[]> _lowQueue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _signal = new(0);
    private Task? _sendTask;
    private Task? _receiveTask;
    private int _disposed;

    public long BytesSent => Interlocked.Read(ref _bytesSent);
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);
    private long _bytesSent;
    private long _bytesReceived;

    public bool IsConnected => _ws.State == WebSocketState.Open && Volatile.Read(ref _disposed) == 0;

    public event Func<PacketType, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, Task>? PacketReceived;
    public event Action<string>? Disconnected;

    public WebSocketChannel(WebSocket webSocket)
    {
        _ws = webSocket;
    }

    public void Start()
    {
        _sendTask = Task.Run(SendLoopAsync);
        _receiveTask = Task.Run(ReceiveLoopAsync);
    }

    public bool Enqueue(byte[] frame, SendPriority priority = SendPriority.High)
    {
        if (Volatile.Read(ref _disposed) != 0 || _ws.State != WebSocketState.Open)
            return false;

        var queue = priority switch
        {
            SendPriority.High => _highQueue,
            SendPriority.Normal => _normalQueue,
            _ => _lowQueue
        };

        if (!queue.Writer.TryWrite(frame))
            return false;

        _signal.Release();
        return true;
    }

    public static SendPriority GetDefaultPriority(PacketType type) => type switch
    {
        PacketType.VideoFrame => SendPriority.Normal,
        PacketType.FileTransferChunk or PacketType.FileTransferStart or PacketType.FileTransferComplete or PacketType.DirListResponse or PacketType.TransferBatchInfo or PacketType.TransferBatchComplete => SendPriority.Low,
        _ => SendPriority.High
    };

    private async Task SendLoopAsync()
    {
        var ct = _cts.Token;
        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                await _signal.WaitAsync(ct).ConfigureAwait(false);

                while (TryDequeueHighest(out byte[]? frame))
                {
                    if (frame is null || _ws.State != WebSocketState.Open) break;
                    await _ws.SendAsync(frame, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                    Interlocked.Add(ref _bytesSent, frame.Length);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            NotifyDisconnected($"Send error: {ex.Message}");
        }
    }

    private bool TryDequeueHighest(out byte[]? frame)
    {
        if (_highQueue.Reader.TryRead(out frame)) return true;
        if (_normalQueue.Reader.TryRead(out frame)) return true;
        if (_lowQueue.Reader.TryRead(out frame)) return true;
        frame = null;
        return false;
    }

    private async Task ReceiveLoopAsync()
    {
        var ct = _cts.Token;
        byte[] recvBuf = ArrayPool<byte>.Shared.Rent(65536);
        using var ms = new MemoryStream(65536);
        string reason = "Closed";

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(recvBuf, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        reason = result.CloseStatusDescription ?? "Peer closed connection";
                        return;
                    }

                    if (ms.Length + result.Count > MaxMessageSize)
                    {
                        reason = "Packet exceeded maximum allowed size";
                        return;
                    }

                    ms.Write(recvBuf, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Binary || ms.Length < PacketCodec.HeaderSize)
                    continue;

                Interlocked.Add(ref _bytesReceived, ms.Length);
                byte[] fullBuffer = ms.GetBuffer();
                int totalLen = (int)ms.Length;

                PacketType type = (PacketType)fullBuffer[0];
                int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(fullBuffer.AsSpan(1, 4));
                if (payloadLen < 0 || payloadLen != totalLen - PacketCodec.HeaderSize)
                    continue;

                // Copy raw frame only if handler needs async ownership beyond this iteration.
                // Using a single exact-sized array allows zero-copy relay forwarding and safe async handlers.
                byte[] ownedFrame = new byte[totalLen];
                Buffer.BlockCopy(fullBuffer, 0, ownedFrame, 0, totalLen);

                var handler = PacketReceived;
                if (handler is not null)
                {
                    await handler(
                        type,
                        ownedFrame.AsMemory(PacketCodec.HeaderSize, payloadLen),
                        ownedFrame.AsMemory()).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "Cancelled";
        }
        catch (WebSocketException ex)
        {
            reason = ex.Message;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(recvBuf);
            NotifyDisconnected(reason);
        }
    }

    private void NotifyDisconnected(string reason)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _cts.Cancel();
            Disconnected?.Invoke(reason);
        }
    }

    public async Task CloseAsync(string reason = "Normal closure")
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, closeCts.Token).ConfigureAwait(false);
            }
        }
        catch { }
        finally
        {
            NotifyDisconnected(reason);
        }
    }

    public async ValueTask DisposeAsync()
    {
        NotifyDisconnected("Disposed");
        try { if (_sendTask is not null) await _sendTask.ConfigureAwait(false); } catch { }
        try { if (_receiveTask is not null) await _receiveTask.ConfigureAwait(false); } catch { }
        _ws.Dispose();
        _cts.Dispose();
        _signal.Dispose();
    }
}
