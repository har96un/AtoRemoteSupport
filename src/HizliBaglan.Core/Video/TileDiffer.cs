using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace HizliBaglan.Core.Video;

public readonly record struct DirtyRect(int X, int Y, int Width, int Height);

public static class TileDiffer
{
    public const int TileSize = 64;
    public const int MaxCoalescedExtent = 512;

    /// <summary>
    /// Compares two top-down BGRA32 framebuffers using SIMD (AVX2/SSE2) in 64x64 tiles
    /// and merges adjacent dirty tiles via greedy rectangle coalescing.
    /// </summary>
    public static void DetectAndCoalesce(
        ReadOnlySpan<byte> prevBgra,
        ReadOnlySpan<byte> currBgra,
        int width,
        int height,
        int stride,
        bool forceFullFrame,
        List<DirtyRect> output)
    {
        output.Clear();
        if (width <= 0 || height <= 0) return;

        int cols = (width + TileSize - 1) / TileSize;
        int rows = (height + TileSize - 1) / TileSize;

        if (forceFullFrame || prevBgra.Length < height * stride)
        {
            EmitGridChunks(width, height, output);
            return;
        }

        int gridLen = rows * cols;
        bool[] dirty = ArrayPool<bool>.Shared.Rent(gridLen);
        try
        {
            Array.Clear(dirty, 0, gridLen);
            int anyDirty = 0;

            for (int ty = 0; ty < rows; ty++)
            {
                int py = ty * TileSize;
                int th = Math.Min(TileSize, height - py);
                for (int tx = 0; tx < cols; tx++)
                {
                    int px = tx * TileSize;
                    int tw = Math.Min(TileSize, width - px);
                    if (IsTileDirty(prevBgra, currBgra, stride, px, py, tw, th))
                    {
                        dirty[ty * cols + tx] = true;
                        anyDirty = 1;
                    }
                }
            }

            if (anyDirty == 0) return;

            int maxTilesPerSide = MaxCoalescedExtent / TileSize;
            for (int ty = 0; ty < rows; ty++)
            {
                for (int tx = 0; tx < cols; tx++)
                {
                    if (!dirty[ty * cols + tx]) continue;

                    int tw = 1;
                    while (tx + tw < cols && tw < maxTilesPerSide && dirty[ty * cols + tx + tw])
                        tw++;

                    int th = 1;
                    while (ty + th < rows && th < maxTilesPerSide)
                    {
                        bool rowAllDirty = true;
                        int rowOffset = (ty + th) * cols + tx;
                        for (int k = 0; k < tw; k++)
                        {
                            if (!dirty[rowOffset + k])
                            {
                                rowAllDirty = false;
                                break;
                            }
                        }
                        if (!rowAllDirty) break;
                        th++;
                    }

                    for (int dy = 0; dy < th; dy++)
                    {
                        int rowOffset = (ty + dy) * cols + tx;
                        for (int dx = 0; dx < tw; dx++)
                            dirty[rowOffset + dx] = false;
                    }

                    int rx = tx * TileSize;
                    int ry = ty * TileSize;
                    int rw = Math.Min(tw * TileSize, width - rx);
                    int rh = Math.Min(th * TileSize, height - ry);
                    output.Add(new DirtyRect(rx, ry, rw, rh));
                }
            }
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(dirty);
        }
    }

    private static void EmitGridChunks(int width, int height, List<DirtyRect> output)
    {
        for (int y = 0; y < height; y += MaxCoalescedExtent)
        {
            int h = Math.Min(MaxCoalescedExtent, height - y);
            for (int x = 0; x < width; x += MaxCoalescedExtent)
            {
                int w = Math.Min(MaxCoalescedExtent, width - x);
                output.Add(new DirtyRect(x, y, w, h));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsTileDirty(
        ReadOnlySpan<byte> prevBgra,
        ReadOnlySpan<byte> currBgra,
        int stride,
        int x,
        int y,
        int w,
        int h)
    {
        int rowBytes = w * 4;
        int baseByteOffset = y * stride + x * 4;

        for (int row = 0; row < h; row++)
        {
            int offset = baseByteOffset + row * stride;
            ReadOnlySpan<byte> pRow = prevBgra.Slice(offset, rowBytes);
            ReadOnlySpan<byte> cRow = currBgra.Slice(offset, rowBytes);
            if (!SpansEqualFast(pRow, cRow))
                return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe bool SpansEqualFast(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int len = a.Length;
        fixed (byte* pa = a)
        fixed (byte* pb = b)
        {
            int i = 0;
            if (Vector256.IsHardwareAccelerated && len >= 32)
            {
                for (; i <= len - 32; i += 32)
                {
                    var va = Vector256.Load(pa + i);
                    var vb = Vector256.Load(pb + i);
                    if (va != vb) return false;
                }
            }
            else if (Vector128.IsHardwareAccelerated && len >= 16)
            {
                for (; i <= len - 16; i += 16)
                {
                    var va = Vector128.Load(pa + i);
                    var vb = Vector128.Load(pb + i);
                    if (va != vb) return false;
                }
            }

            for (; i <= len - 8; i += 8)
            {
                if (*(ulong*)(pa + i) != *(ulong*)(pb + i)) return false;
            }
            for (; i < len; i++)
            {
                if (pa[i] != pb[i]) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Checks if all pixels in a rectangle share a single BGRA32 color (ignoring minor alpha differences by forcing 255).
    /// </summary>
    public static unsafe bool TryGetSolidColor(
        ReadOnlySpan<byte> bgra,
        int stride,
        int x,
        int y,
        int w,
        int h,
        out uint bgraColor)
    {
        int startOffset = y * stride + x * 4;
        uint first = MemoryMarshal.Read<uint>(bgra.Slice(startOffset, 4)) | 0xFF000000u;
        Vector256<uint> vFirst256 = Vector256.Create(first);
        Vector256<uint> alphaMask256 = Vector256.Create(0xFF000000u);

        fixed (byte* pBase = bgra)
        {
            for (int row = 0; row < h; row++)
            {
                uint* pRow = (uint*)(pBase + (y + row) * stride + x * 4);
                int col = 0;
                if (Vector256.IsHardwareAccelerated && w >= 8)
                {
                    for (; col <= w - 8; col += 8)
                    {
                        var v = Vector256.Load(pRow + col) | alphaMask256;
                        if (v != vFirst256)
                        {
                            bgraColor = 0;
                            return false;
                        }
                    }
                }
                for (; col < w; col++)
                {
                    if ((pRow[col] | 0xFF000000u) != first)
                    {
                        bgraColor = 0;
                        return false;
                    }
                }
            }
        }

        bgraColor = first;
        return true;
    }

    public static byte[] CompressDeflateBgr24(ReadOnlySpan<byte> bgra, int stride, int x, int y, int w, int h)
    {
        int rawLen = w * h * 3;
        byte[] bgr = ArrayPool<byte>.Shared.Rent(rawLen);
        try
        {
            int dst = 0;
            for (int row = 0; row < h; row++)
            {
                int src = (y + row) * stride + x * 4;
                for (int col = 0; col < w; col++)
                {
                    bgr[dst++] = bgra[src];
                    bgr[dst++] = bgra[src + 1];
                    bgr[dst++] = bgra[src + 2];
                    src += 4;
                }
            }

            using var ms = new MemoryStream(rawLen / 2 + 32);
            using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                ds.Write(bgr, 0, rawLen);
            }
            return ms.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bgr);
        }
    }

    public static void DecompressDeflateBgr24ToBgra32(
        ReadOnlySpan<byte> compressed,
        Span<byte> dstBgra,
        int dstStride,
        int w,
        int h)
    {
        int expectedBgrLen = w * h * 3;
        byte[] bgr = ArrayPool<byte>.Shared.Rent(expectedBgrLen);
        try
        {
            unsafe
            {
                fixed (byte* pComp = compressed)
                {
                    using var um = new UnmanagedMemoryStream(pComp, compressed.Length);
                    using var ds = new DeflateStream(um, CompressionMode.Decompress);
                    int totalRead = 0;
                    while (totalRead < expectedBgrLen)
                    {
                        int n = ds.Read(bgr, totalRead, expectedBgrLen - totalRead);
                        if (n == 0) break;
                        totalRead += n;
                    }
                }
            }

            int src = 0;
            for (int row = 0; row < h; row++)
            {
                int dst = row * dstStride;
                for (int col = 0; col < w; col++)
                {
                    dstBgra[dst] = bgr[src];
                    dstBgra[dst + 1] = bgr[src + 1];
                    dstBgra[dst + 2] = bgr[src + 2];
                    dstBgra[dst + 3] = 255;
                    src += 3;
                    dst += 4;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bgr);
        }
    }
}
