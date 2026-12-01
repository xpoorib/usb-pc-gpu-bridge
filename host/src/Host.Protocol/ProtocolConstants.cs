namespace UsbPcGpuBridge.Protocol;

/// <summary>
/// Wire-protocol constants. MUST match protocol/spec.md and the TypeScript
/// reference implementation in /tools exactly.
/// </summary>
public static class ProtocolConstants
{
    /// <summary>Magic preamble "BRG1".</summary>
    public static readonly byte[] Magic = { 0x42, 0x52, 0x47, 0x31 };

    public const byte ProtocolVersion = 1;

    /// <summary>Hard cap on a single payload (16 MiB) to bound memory.</summary>
    public const int MaxPayload = 16 * 1024 * 1024;

    public const int HeaderSize = 11;
}

/// <summary>Message types on the bridge stream.</summary>
public enum MessageType : byte
{
    Hello = 1,
    Auth = 2,
    HostInfo = 3,
    ClientInfo = 4,
    StreamConfig = 5,
    Control = 6,
    VideoFrame = 7,
    AudioFrame = 8,
    InputEvent = 9,
    InputAck = 10,
    Ping = 11,
    Pong = 12,
    Stats = 13,
    Error = 14,
    Disconnect = 15,
}

/// <summary>Video codecs (binary header values).</summary>
public enum VideoCodec : byte
{
    H264 = 1,
    Hevc = 2,
    Av1 = 3,
}

/// <summary>Audio codecs (binary header values).</summary>
public enum AudioCodec : ushort
{
    Opus = 1,
    Aac = 2,
    Pcm = 3,
}

/// <summary>Flags byte in a video frame header.</summary>
[Flags]
public enum VideoFlags : byte
{
    None = 0,
    LastFragment = 1,
    Fragmented = 2,
}
