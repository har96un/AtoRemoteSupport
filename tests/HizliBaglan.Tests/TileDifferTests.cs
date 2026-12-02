using System.Buffers.Binary;
using HizliBaglan.Core.Video;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class TileDifferTests
{
    [Fact]
    public void DetectAndCoalesce_IdenticalFrames_ProducesZeroRects()
    {
        const int w = 256;
        const int h = 192;
        const int stride = w * 4;
        byte[] a = new byte[stride * h];
        byte[] b = new byte[stride * h];
        for (int i = 0; i < a.Length; i++)
        {
            byte val = (byte)(i * 13 + 7);
            a[i] = val;
            b[i] = val;
        }

        var rects = new List<DirtyRect>();
        TileDiffer.DetectAndCoalesce(a, b, w, h, stride, forceFullFrame: false, rects);
        Assert.Empty(rects);
    }

    [Fact]
    public void DetectAndCoalesce_AdjacentDirtyTiles_CoalesceIntoSingleRect()
    {
        const int w = 256;
        const int h = 256;
        const int stride = w * 4;
        byte[] prev = new byte[stride * h];
        byte[] curr = new byte[stride * h];

        // Modify pixels spanning tiles (1,1), (2,1), (1,2), (2,2) => [64..192, 64..192]
        for (int y = 70; y < 140; y++)
        {
            for (int x = 70; x < 140; x++)
            {
                int idx = y * stride + x * 4;
                curr[idx] = 100;
                curr[idx + 1] = 150;
                curr[idx + 2] = 200;
                curr[idx + 3] = 255;
            }
        }

        var rects = new List<DirtyRect>();
        TileDiffer.DetectAndCoalesce(prev, curr, w, h, stride, forceFullFrame: false, rects);
        Assert.Single(rects);
        Assert.Equal(new DirtyRect(64, 64, 128, 128), rects[0]);
    }

    [Fact]
    public void TryGetSolidColor_DetectsUniformAndNonUniformRegions()
    {
        const int w = 64;
        const int h = 64;
        const int stride = w * 4;
        byte[] buf = new byte[stride * h];

        uint solid = 0xFF336699u;
        for (int i = 0; i < buf.Length; i += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(i, 4), solid);

        Assert.True(TileDiffer.TryGetSolidColor(buf, stride, 0, 0, w, h, out uint detected));
        Assert.Equal(solid, detected);

        buf[120] ^= 0x01;
        Assert.False(TileDiffer.TryGetSolidColor(buf, stride, 0, 0, w, h, out _));
    }

    [Fact]
    public void DeflateBgr24_RoundTripsLosslessly()
    {
        const int w = 64;
        const int h = 64;
        const int stride = w * 4;
        byte[] src = new byte[stride * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * stride + x * 4;
                src[idx] = (byte)(x * 3);
                src[idx + 1] = (byte)(y * 4);
                src[idx + 2] = (byte)((x + y) * 2);
                src[idx + 3] = 255;
            }
        }

        byte[] compressed = TileDiffer.CompressDeflateBgr24(src, stride, 0, 0, w, h);
        byte[] dst = new byte[stride * h];
        TileDiffer.DecompressDeflateBgr24ToBgra32(compressed, dst, stride, w, h);

        Assert.Equal(src, dst);
    }
}
