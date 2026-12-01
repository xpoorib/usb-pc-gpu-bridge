using System.Buffers;
using System.Buffers.Binary;

namespace UsbPcGpuBridge.Protocol;

/// <summary>
/// A single framed message ready to write to the socket.
/// </summary>
public sealed class Frame
{
    public MessageType Type { get; init; }
    public bool Encrypted { get; init; }
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    public Frame() { }

    public Frame(MessageType type, byte[] payload, bool encrypted = false)
    {
        Type = type;
        Payload = payload;
        Encrypted = encrypted;
    }

    /// <summary>Serialize to the on-wire byte layout.</summary>
    public byte[] Encode()
    {
        if (Payload.Length > ProtocolConstants.MaxPayload)
            throw new InvalidOperationException($"payload {Payload.Length} exceeds max {ProtocolConstants.MaxPayload}");

        var outBuf = new byte[ProtocolConstants.HeaderSize + Payload.Length];
        ProtocolConstants.Magic.CopyTo(outBuf, 0);
        outBuf[4] = ProtocolConstants.ProtocolVersion;
        outBuf[5] = Encrypted ? (byte)1 : (byte)0;
        outBuf[6] = (byte)Type;
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(7), (uint)Payload.Length);
        Payload.CopyTo(outBuf, ProtocolConstants.HeaderSize);
        return outBuf;
    }

    public static Frame EncodeJson(MessageType type, string json, bool encrypted = false)
        => new(type, System.Text.Encoding.UTF8.GetBytes(json), encrypted);

    public static Frame EncodeJson<T>(MessageType type, T obj, bool encrypted = false)
        => EncodeJson(type, System.Text.Json.JsonSerializer.Serialize(obj, ProtocolJson.Options), encrypted);
}
