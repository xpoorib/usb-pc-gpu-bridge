using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Streaming;

/// <summary>
/// Splits encoded frames larger than <see cref="FragmentMax"/> into multiple
/// VIDEO_FRAME payloads sharing a frameIndex (protocol/spec.md §2.1).
/// </summary>
public static class VideoFragmenter
{
    public const int FragmentMax = 1024 * 1024;

    public static IEnumerable<byte[]> Fragment(VideoFrameHeader frame, int fragmentMax = FragmentMax)
    {
        var data = frame.Data;
        if (data.Length <= fragmentMax)
        {
            yield return VideoFrameCodec.Pack(frame);
            yield break;
        }
        for (int off = 0; off < data.Length; off += fragmentMax)
        {
            var len = Math.Min(fragmentMax, data.Length - off);
            var last = off + len >= data.Length;
            var part = new byte[len];
            Buffer.BlockCopy(data, off, part, 0, len);
            yield return VideoFrameCodec.Pack(new VideoFrameHeader
            {
                FrameIndex = frame.FrameIndex,
                Width = frame.Width,
                Height = frame.Height,
                Codec = frame.Codec,
                FrameType = frame.FrameType,
                Pts = frame.Pts,
                Dts = frame.Dts,
                DurationMs = frame.DurationMs,
                Flags = last ? VideoFlags.LastFragment : VideoFlags.Fragmented,
                Data = part,
            });
        }
    }
}

/// <summary>Receiver-side reassembly of fragmented VIDEO_FRAME messages.</summary>
public sealed class FrameReassembler
{
    private uint? _index;
    private readonly List<byte[]> _parts = new();
    private VideoFrameHeader? _first;

    /// <summary>Returns a complete frame, or null while fragments are outstanding.</summary>
    public VideoFrameHeader? Push(VideoFrameHeader frag)
    {
        bool fragmented = (frag.Flags & VideoFlags.Fragmented) != 0;
        bool last = (frag.Flags & VideoFlags.LastFragment) != 0;

        if (!fragmented && !last) { Reset(); return frag; } // unfragmented frame

        if (_index != frag.FrameIndex)
        {
            // New frame started; any partial previous frame is lost.
            Reset();
            _index = frag.FrameIndex;
            _first = frag;
        }
        _parts.Add(frag.Data);
        if (!last) return null;

        var total = _parts.Sum(p => p.Length);
        var data = new byte[total];
        var off = 0;
        foreach (var p in _parts) { Buffer.BlockCopy(p, 0, data, off, p.Length); off += p.Length; }
        var f = _first!;
        Reset();
        return new VideoFrameHeader
        {
            FrameIndex = f.FrameIndex, Width = f.Width, Height = f.Height, Codec = f.Codec,
            FrameType = f.FrameType, Pts = f.Pts, Dts = f.Dts, DurationMs = f.DurationMs,
            Flags = VideoFlags.None, Data = data,
        };
    }

    private void Reset() { _index = null; _parts.Clear(); _first = null; }
}
