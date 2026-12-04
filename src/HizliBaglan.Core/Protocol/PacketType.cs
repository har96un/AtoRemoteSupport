namespace HizliBaglan.Core.Protocol;

/// <summary>
/// Binary protocol packet identifiers.
/// Framing format: [1B PacketType][4B PayloadLength LE][Payload].
/// </summary>
public enum PacketType : byte
{
    // Auth & Control (0x01 - 0x0F)
    RegisterHost = 0x01,
    RegisterHostAck = 0x02,
    RegisterTechnician = 0x03,
    RegisterTechnicianAck = 0x04,
    ServiceCallCreate = 0x05,
    ServiceCallCancel = 0x06,
    ServiceCallListUpdate = 0x07,
    ConnectRequest = 0x08,
    IncomingSession = 0x09,
    AuthChallenge = 0x0A,
    AuthResponse = 0x0B,
    SessionResult = 0x0C,
    SessionEnd = 0x0D,
    Ping = 0x0E,
    Pong = 0x0F,

    // Video (0x20 - 0x2F)
    VideoFrame = 0x20,
    FrameAck = 0x21,
    VideoSettings = 0x22,
    CursorPosition = 0x23,

    // Input (0x30 - 0x3F)
    MouseEvent = 0x30,
    KeyEvent = 0x31,
    SpecialAction = 0x32,

    // Clipboard & Files (0x40 - 0x4F)
    ClipboardText = 0x40,
    ClipboardFilesAnnounce = 0x41,
    ClipboardFilesRequest = 0x42,
    FileTransferStart = 0x43,
    FileTransferChunk = 0x44,
    FileTransferComplete = 0x45,
    ClipboardBatchReady = 0x46,
    FileTransferCancel = 0x47,
    DirListRequest = 0x48,
    DirListResponse = 0x49,
    DirectDownloadRequest = 0x4A,
    DirectDownloadMultiRequest = 0x4B,
    TransferBatchInfo = 0x4C,
    TransferBatchComplete = 0x4D,

    // Chat & Nudge (0x50 - 0x5F)
    ChatMessage = 0x50,
    ScreenNudge = 0x51
}

public enum ConnectMode : byte
{
    Password = 0,
    DirectServiceCall = 1
}

public enum QualityPreset : byte
{
    Balanced = 0,
    HighClarity = 1,
    LowBandwidth = 2
}

public enum TileEncoding : byte
{
    Solid = 0,
    Jpeg = 1,
    DeflateBgr24 = 2
}

public enum MouseActionKind : byte
{
    Move = 0,
    LeftDown = 1,
    LeftUp = 2,
    RightDown = 3,
    RightUp = 4,
    MiddleDown = 5,
    MiddleUp = 6,
    Wheel = 7,
    HWheel = 8,
    XButton1Down = 9,
    XButton1Up = 10,
    XButton2Down = 11,
    XButton2Up = 12
}

public enum SpecialActionKind : byte
{
    AltTab = 0,
    WinD = 1,
    TaskManager = 2,
    CtrlV = 3,
    RefreshKeyFrame = 4,
    ReleaseAllKeys = 5
}

public enum FileTransferPurpose : byte
{
    ClipboardPaste = 0,
    DirectUploadToPath = 1,
    DirectDownload = 2
}
