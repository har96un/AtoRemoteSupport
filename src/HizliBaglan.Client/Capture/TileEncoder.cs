using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Video;

namespace HizliBaglan.Client.Capture;

public sealed class TileEncoder : IDisposable
{
    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders()
        .First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private byte[] _prevFrame = [];
    private int _prevWidth;
    private int _prevHeight;
    private readonly List<DirtyRect> _dirtyRects = new(64);
    private readonly List<DirtyRect> _pendingSettle = new(64);
    private DateTime _lastMotionUtc = DateTime.MinValue;
    private bool _needsSettle;

    public void Reset()
    {
        _prevWidth = 0;
        _prevHeight = 0;
        _pendingSettle.Clear();
        _needsSettle = false;
    }

    public unsafe List<EncodedTile>? EncodeFrame(
        byte[] currBgra,
        int width,
        int height,
        int stride,
        QualityPreset preset,
        bool forceKeyFrame,
        out bool isKeyFrame)
    {
        int frameBytes = stride * height;
        isKeyFrame = forceKeyFrame || _prevWidth != width || _prevHeight != height || _prevFrame.Length < frameBytes;

        TileDiffer.DetectAndCoalesce(
            isKeyFrame ? ReadOnlySpan<byte>.Empty : _prevFrame.AsSpan(0, frameBytes),
            currBgra.AsSpan(0, frameBytes),
            width,
            height,
            stride,
            isKeyFrame,
            _dirtyRects);

        if (_dirtyRects.Count == 0)
        {
            // If motion recently stopped, send one sharp settle pass for crisp text
            if (_needsSettle && (DateTime.UtcNow - _lastMotionUtc).TotalMilliseconds >= 220)
            {
                _needsSettle = false;
                var settleTiles = EncodeRects(currBgra, stride, _pendingSettle, quality: 88, preferLosslessSmall: true);
                _pendingSettle.Clear();
                return settleTiles.Count > 0 ? settleTiles : null;
            }
            return null;
        }

        if (_prevFrame.Length < frameBytes)
            _prevFrame = new byte[frameBytes];
        Buffer.BlockCopy(currBgra, 0, _prevFrame, 0, frameBytes);
        _prevWidth = width;
        _prevHeight = height;

        long dirtyPixels = 0;
        for (int i = 0; i < _dirtyRects.Count; i++)
            dirtyPixels += (long)_dirtyRects[i].Width * _dirtyRects[i].Height;
        double dirtyRatio = (double)dirtyPixels / Math.Max(1, (long)width * height);

        int jpegQuality = ChooseQuality(preset, dirtyRatio);
        bool preferLosslessSmall = preset == QualityPreset.HighClarity && dirtyRatio < 0.15;

        var tiles = EncodeRects(currBgra, stride, _dirtyRects, jpegQuality, preferLosslessSmall);

        if (jpegQuality < 86 && !isKeyFrame)
        {
            _lastMotionUtc = DateTime.UtcNow;
            _needsSettle = true;
            if (_pendingSettle.Count + _dirtyRects.Count <= 64)
            {
                _pendingSettle.AddRange(_dirtyRects);
            }
            else
            {
                _pendingSettle.Clear();
                _pendingSettle.AddRange(_dirtyRects.Take(32));
            }
        }
        else
        {
            _needsSettle = false;
            _pendingSettle.Clear();
        }

        return tiles;
    }

    private static int ChooseQuality(QualityPreset preset, double dirtyRatio)
    {
        return preset switch
        {
            QualityPreset.HighClarity => dirtyRatio > 0.35 ? 72 : (dirtyRatio > 0.10 ? 82 : 90),
            QualityPreset.LowBandwidth => dirtyRatio > 0.35 ? 38 : (dirtyRatio > 0.10 ? 48 : 58),
            _ => dirtyRatio > 0.35 ? 55 : (dirtyRatio > 0.10 ? 68 : 78)
        };
    }

    private static unsafe List<EncodedTile> EncodeRects(
        byte[] currBgra,
        int stride,
        List<DirtyRect> rects,
        int quality,
        bool preferLosslessSmall)
    {
        if (rects.Count == 0) return [];

        var results = new EncodedTile[rects.Count];
        fixed (byte* pBase = currBgra)
        {
            IntPtr basePtr = (IntPtr)pBase;

            if (rects.Count < 3)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                using var ms = new MemoryStream(16384);
                for (int i = 0; i < rects.Count; i++)
                {
                    results[i] = EncodeSingleRect(currBgra, basePtr, stride, rects[i], quality, preferLosslessSmall, ep, ms);
                }
            }
            else
            {
                Parallel.For(0, rects.Count, () =>
                {
                    var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                    return (Ep: ep, Ms: new MemoryStream(16384));
                },
                (i, _, state) =>
                {
                    results[i] = EncodeSingleRect(currBgra, basePtr, stride, rects[i], quality, preferLosslessSmall, state.Ep, state.Ms);
                    return state;
                },
                state =>
                {
                    state.Ep.Dispose();
                    state.Ms.Dispose();
                });
            }
        }

        return [.. results];
    }

    private static EncodedTile EncodeSingleRect(
        byte[] currBgra,
        IntPtr basePtr,
        int stride,
        DirtyRect r,
        int quality,
        bool preferLosslessSmall,
        EncoderParameters ep,
        MemoryStream ms)
    {
        if (TileDiffer.TryGetSolidColor(currBgra, stride, r.X, r.Y, r.Width, r.Height, out uint color))
        {
            byte[] solidData = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(solidData, color);
            return new EncodedTile((ushort)r.X, (ushort)r.Y, (ushort)r.Width, (ushort)r.Height, TileEncoding.Solid, solidData);
        }

        if (preferLosslessSmall && r.Width <= 128 && r.Height <= 128)
        {
            byte[] compressed = TileDiffer.CompressDeflateBgr24(currBgra, stride, r.X, r.Y, r.Width, r.Height);
            return new EncodedTile((ushort)r.X, (ushort)r.Y, (ushort)r.Width, (ushort)r.Height, TileEncoding.DeflateBgr24, compressed);
        }

        IntPtr scan0 = IntPtr.Add(basePtr, r.Y * stride + r.X * 4);
        using var bmp = new Bitmap(r.Width, r.Height, stride, PixelFormat.Format32bppRgb, scan0);
        ms.SetLength(0);
        bmp.Save(ms, JpegCodec, ep);
        return new EncodedTile((ushort)r.X, (ushort)r.Y, (ushort)r.Width, (ushort)r.Height, TileEncoding.Jpeg, ms.ToArray());
    }

    public void Dispose()
    {
        _prevFrame = [];
        _dirtyRects.Clear();
        _pendingSettle.Clear();
    }
}
