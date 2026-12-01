using System.Buffers;
using System.Buffers.Binary;

namespace UsbPcGpuBridge.Protocol;

/// <summary>Binary video frame header + payload packing/unpacking.</summary>
public sealed class VideoFrameHeader
{
    public uint FrameIndex { get; set; }
    public ushort Width { get; set; }
    public ushort Height { get; set; }
    public VideoCodec Codec { get; set; }
    public byte FrameType { get; set; } // 1 = IDR/key, 0 = inter
    public uint Pts { get; set; }        // 90 kHz
    public uint Dts { get; set; }
    public ushort DurationMs { get; set; }
    public VideoFlags Flags { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

public static class VideoFrameCodec
{
    public const int HeaderSize = 24;

    public static byte[] Pack(VideoFrameHeader h)
    {
        var outBuf = new byte[HeaderSize + h.Data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(0), h.FrameIndex);
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(4), h.Width);
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(6), h.Height);
        outBuf[8] = (byte)h.Codec;
        outBuf[9] = h.FrameType;
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(10), h.Pts);
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(14), h.Dts);
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(18), h.DurationMs);
        outBuf[20] = (byte)h.Flags;
        outBuf[21] = 0;
        h.Data.CopyTo(outBuf, HeaderSize);
        return outBuf;
    }

    public static VideoFrameHeader Unpack(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < HeaderSize) throw new InvalidOperationException("video frame too short");
        return new VideoFrameHeader
        {
            FrameIndex = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(0, 4)),
            Width = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(4, 2)),
            Height = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(6, 2)),
            Codec = (VideoCodec)buf[8],
            FrameType = buf[9],
            Pts = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(10, 4)),
            Dts = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(14, 4)),
            DurationMs = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(18, 2)),
            Flags = (VideoFlags)buf[20],
            Data = buf[HeaderSize..].ToArray(),
        };
    }
}

/// <summary>Binary audio frame header + payload packing/unpacking.</summary>
public sealed class AudioFrameHeader
{
    public AudioCodec Codec { get; set; }
    public ushort Channels { get; set; }
    public uint SampleRate { get; set; }
    public uint Pts { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

public static class AudioFrameCodec
{
    public const int HeaderSize = 12;

    public static byte[] Pack(AudioFrameHeader h)
    {
        var outBuf = new byte[HeaderSize + h.Data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(0), (ushort)h.Codec);
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(2), h.Channels);
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(4), h.SampleRate);
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(8), h.Pts);
        h.Data.CopyTo(outBuf, HeaderSize);
        return outBuf;
    }

    public static AudioFrameHeader Unpack(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < HeaderSize) throw new InvalidOperationException("audio frame too short");
        return new AudioFrameHeader
        {
            Codec = (AudioCodec)BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(0, 2)),
            Channels = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(2, 2)),
            SampleRate = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4)),
            Pts = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(8, 4)),
            Data = buf[HeaderSize..].ToArray(),
        };
    }
}
