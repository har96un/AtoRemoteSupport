using HizliBaglan.Core.Protocol;
using HizliBaglan.Core.Security;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class CryptoAndProtocolTests
{
    [Fact]
    public void DeviceId_GenerateFormatAndNormalize_Works()
    {
        string id = AuthCrypto.GenerateDeviceId();
        Assert.Equal(9, id.Length);
        Assert.All(id, c => Assert.InRange(c, '0', '9'));

        string formatted = AuthCrypto.FormatDeviceId(id);
        Assert.Equal(11, formatted.Length);
        Assert.Equal(id, AuthCrypto.NormalizeDeviceId(formatted));
        Assert.Equal(id, AuthCrypto.NormalizeDeviceId($" {formatted[..3]}-{formatted[4..7]} {formatted[8..]} "));
    }

    [Fact]
    public void ChallengeResponse_ValidatesCorrectAndRejectsWrongPassword()
    {
        byte[] salt = AuthCrypto.GenerateSalt();
        byte[] nonce = AuthCrypto.GenerateNonce();

        byte[] hostKey = AuthCrypto.ComputePasswordKey("A9K4M2", salt);
        byte[] expectedHmac = AuthCrypto.ComputeChallengeHmac(hostKey, nonce);

        byte[] goodTechKey = AuthCrypto.ComputePasswordKey("A9K4M2", salt);
        byte[] goodHmac = AuthCrypto.ComputeChallengeHmac(goodTechKey, nonce);
        Assert.True(AuthCrypto.VerifyHmac(expectedHmac, goodHmac));

        byte[] badTechKey = AuthCrypto.ComputePasswordKey("WRONG1", salt);
        byte[] badHmac = AuthCrypto.ComputeChallengeHmac(badTechKey, nonce);
        Assert.False(AuthCrypto.VerifyHmac(expectedHmac, badHmac));
    }

    [Fact]
    public void SanitizeRelativePath_RejectsTraversalAndRootedPaths()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "HizliBaglanSafeTest");
        string ok = AuthCrypto.SanitizeRelativePath("sub/folder/rapor.pdf", baseDir);
        Assert.StartsWith(Path.GetFullPath(baseDir), ok, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidOperationException>(() => AuthCrypto.SanitizeRelativePath("../evil.exe", baseDir));
        Assert.Throws<InvalidOperationException>(() => AuthCrypto.SanitizeRelativePath(@"sub\..\..\evil.exe", baseDir));
        Assert.Throws<InvalidOperationException>(() => AuthCrypto.SanitizeRelativePath(@"C:\Windows\System32\cmd.exe", baseDir));
        Assert.Throws<InvalidOperationException>(() => AuthCrypto.SanitizeRelativePath("", baseDir));
    }

    [Fact]
    public void PacketCodec_RoundTrips_VideoAndServiceCalls()
    {
        var tiles = new List<EncodedTile>
        {
            new(0, 64, 128, 64, TileEncoding.Solid, [10, 20, 30, 255]),
            new(256, 128, 64, 64, TileEncoding.Jpeg, [0xFF, 0xD8, 0xFF, 0xD9])
        };

        byte[] frame = PacketCodec.BuildVideoFrame(42, 7, 1920, 1080, 1, true, tiles);
        Assert.Equal((byte)PacketType.VideoFrame, frame[0]);
        Assert.True(PacketCodec.TryReadSessionId(PacketType.VideoFrame, frame.AsSpan(PacketCodec.HeaderSize), out uint sid));
        Assert.Equal(42u, sid);

        var decoded = PacketCodec.ReadVideoFrame(frame.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(42u, decoded.SessionId);
        Assert.Equal(7u, decoded.FrameId);
        Assert.Equal((ushort)1920, decoded.Width);
        Assert.Equal((ushort)1080, decoded.Height);
        Assert.Equal((byte)1, decoded.MonitorIndex);
        Assert.True(decoded.IsKeyFrame);
        Assert.Equal(2, decoded.Tiles.Count);
        Assert.Equal(TileEncoding.Solid, decoded.Tiles[0].Encoding);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, decoded.Tiles[1].Data);

        var calls = new List<ServiceCallEntry>
        {
            new("123456789", "Ahmet Yilmaz", "Yazıcı sorunu", "MUHASEBE-PC", 1700000000000)
        };
        byte[] callPkt = PacketCodec.BuildServiceCallListUpdate(calls);
        var decodedCalls = PacketCodec.ReadServiceCallListUpdate(callPkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Single(decodedCalls);
        Assert.Equal("123456789", decodedCalls[0].DeviceId);
        Assert.Equal("Ahmet Yilmaz", decodedCalls[0].CustomerName);
        Assert.Equal("Yazıcı sorunu", decodedCalls[0].Note);

        byte[] cursorPkt = PacketCodec.BuildCursorPosition(42, 0.35f, 0.75f, true, true);
        Assert.True(PacketCodec.TryReadSessionId(PacketType.CursorPosition, cursorPkt.AsSpan(PacketCodec.HeaderSize), out uint csid));
        Assert.Equal(42u, csid);
        var cDec = PacketCodec.ReadCursorPosition(cursorPkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(0.35f, cDec.NormX, 3);
        Assert.Equal(0.75f, cDec.NormY, 3);
        Assert.True(cDec.Visible);
        Assert.True(cDec.MovedByRemoteUser);

        byte[] relPkt = PacketCodec.BuildSpecialAction(42, SpecialActionKind.ReleaseAllKeys);
        var relDec = PacketCodec.ReadSpecialAction(relPkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(SpecialActionKind.ReleaseAllKeys, relDec.Action);
    }

    [Fact]
    public void PacketCodec_RoundTrips_ChatMessage_WithTurkishUtf8AndClamping()
    {
        const uint sessionId = 777;
        const string sender = "Teknisyen Harun Şimşek";
        const string turkishText = "Merhaba! Türkçe karakter testi: ğüşıöçĞÜŞİÖÇ — bağlantı hazır.";
        const long sentUnixMs = 1764825600123L;

        byte[] pkt = PacketCodec.BuildChatMessage(sessionId, sender, turkishText, sentUnixMs);
        Assert.Equal((byte)PacketType.ChatMessage, pkt[0]);

        Assert.True(PacketCodec.TryReadSessionId(PacketType.ChatMessage, pkt.AsSpan(PacketCodec.HeaderSize), out uint parsedSessionId));
        Assert.Equal(sessionId, parsedSessionId);

        var decoded = PacketCodec.ReadChatMessage(pkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(sessionId, decoded.SessionId);
        Assert.Equal(sender, decoded.SenderName);
        Assert.Equal(turkishText, decoded.Text);
        Assert.Equal(sentUnixMs, decoded.SentUnixMs);

        // Exceeding MaxChatTextLength clamps cleanly even across a surrogate pair boundary.
        string prefix = new('a', PacketCodec.MaxChatTextLength - 1);
        string longText = prefix + "😀" + "tail";
        byte[] clampedPkt = PacketCodec.BuildChatMessage(sessionId, sender, longText, sentUnixMs);
        var clampedDecoded = PacketCodec.ReadChatMessage(clampedPkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(PacketCodec.MaxChatTextLength - 1, clampedDecoded.Text.Length);
        Assert.Equal(prefix, clampedDecoded.Text);
    }

    [Fact]
    public void PacketCodec_RoundTrips_ScreenNudge_AndReadsSessionId()
    {
        const uint sessionId = 888;
        const string sender = "Teknisyen Çağrı";

        byte[] pkt = PacketCodec.BuildScreenNudge(sessionId, sender);
        Assert.Equal((byte)PacketType.ScreenNudge, pkt[0]);

        Assert.True(PacketCodec.TryReadSessionId(PacketType.ScreenNudge, pkt.AsSpan(PacketCodec.HeaderSize), out uint parsedSessionId));
        Assert.Equal(sessionId, parsedSessionId);

        var decoded = PacketCodec.ReadScreenNudge(pkt.AsSpan(PacketCodec.HeaderSize));
        Assert.Equal(sessionId, decoded.SessionId);
        Assert.Equal(sender, decoded.SenderName);
    }
}
