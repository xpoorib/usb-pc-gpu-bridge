using System.Buffers.Binary;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>
/// Splits a continuous Annex-B H.264/HEVC byte stream into access units using
/// Access Unit Delimiter NALs (which the encoder pipeline is told to insert).
/// Incremental: feed arbitrary chunks, receive whole frames.
/// </summary>
public sealed class AnnexBAccessUnitSplitter
{
    private readonly VideoCodec _codec;
    private readonly List<byte> _buf = new(1 << 20);
    private int _scanFrom;
    private int _auStart = -1;
    private const int MaxUnsyncedBytes = 8 * 1024 * 1024;

    public AnnexBAccessUnitSplitter(VideoCodec codec)
    {
        if (codec == VideoCodec.Av1) throw new ArgumentException("use IvfReader for AV1");
        _codec = codec;
    }

    /// <summary>Feed bytes; returns completed access units (each including its AUD).</summary>
    public List<(byte[] Data, bool KeyFrame)> Feed(ReadOnlySpan<byte> chunk)
    {
        _buf.AddRange(chunk);
        var output = new List<(byte[], bool)>();
        if (_auStart < 0 && _buf.Count > MaxUnsyncedBytes)
        {
            // Never saw an AUD (misconfigured pipeline): don't grow without bound.
            _buf.Clear(); _scanFrom = 0;
            return output;
        }
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);

        int i = Math.Max(0, _scanFrom);
        while (i + 4 < span.Length)
        {
            int scLen = StartCodeAt(span, i);
            if (scLen == 0) { i++; continue; }
            int nalHeader = i + scLen;
            if (nalHeader >= span.Length) break;
            if (IsAud(span[nalHeader]))
            {
                if (_auStart >= 0 && i > _auStart)
                {
                    var au = span[_auStart..i].ToArray();
                    output.Add((au, ContainsKeyFrame(au)));
                }
                _auStart = i;
            }
            i = nalHeader + 1;
        }

        // Compact: drop bytes before the current AU start.
        if (_auStart > 0)
        {
            _buf.RemoveRange(0, _auStart);
            i -= _auStart;
            _auStart = 0;
        }
        // Everything before i has been scanned; resume exactly there next time
        // (rescanning could re-detect the tail of a 4-byte start code as a new AUD).
        _scanFrom = i;
        return output;
    }

    /// <summary>Flush the trailing (possibly incomplete) access unit at end of stream.</summary>
    public (byte[] Data, bool KeyFrame)? Flush()
    {
        if (_auStart < 0 || _buf.Count <= _auStart) return null;
        var au = _buf.GetRange(_auStart, _buf.Count - _auStart).ToArray();
        _buf.Clear(); _auStart = -1; _scanFrom = 0;
        return (au, ContainsKeyFrame(au));
    }

    private static int StartCodeAt(ReadOnlySpan<byte> s, int i)
    {
        if (s[i] != 0 || s[i + 1] != 0) return 0;
        if (s[i + 2] == 1) return 3;
        if (s[i + 2] == 0 && i + 3 < s.Length && s[i + 3] == 1) return 4;
        return 0;
    }

    private bool IsAud(byte header) => _codec == VideoCodec.H264
        ? (header & 0x1F) == 9
        : ((header >> 1) & 0x3F) == 35;

    private bool IsKeyNal(byte header) => _codec == VideoCodec.H264
        ? (header & 0x1F) == 5
        : ((header >> 1) & 0x3F) is >= 16 and <= 21;

    private bool ContainsKeyFrame(byte[] au)
    {
        for (int i = 0; i + 3 < au.Length; i++)
        {
            int sc = StartCodeAt(au, i);
            if (sc == 0) continue;
            if (i + sc < au.Length && IsKeyNal(au[i + sc])) return true;
            i += sc - 1;
        }
        return false;
    }

    /// <summary>Exposed for tests.</summary>
    public static bool IsKeyFrame(VideoCodec codec, byte[] au) => new AnnexBAccessUnitSplitter(codec).ContainsKeyFrame(au);
}

/// <summary>
/// Minimal IVF container reader for AV1 elementary streams (32-byte file header,
/// then 12-byte frame headers: uint32 LE size + uint64 LE pts).
/// </summary>
public sealed class IvfReader
{
    private readonly List<byte> _buf = new();
    private bool _headerDone;

    public List<(byte[] Data, bool KeyFrame)> Feed(ReadOnlySpan<byte> chunk)
    {
        _buf.AddRange(chunk);
        var output = new List<(byte[], bool)>();
        var consumed = 0;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);

        if (!_headerDone)
        {
            if (span.Length < 32) return output;
            if (span[0] != (byte)'D' || span[1] != (byte)'K' || span[2] != (byte)'I' || span[3] != (byte)'F')
                throw new InvalidDataException("not an IVF stream");
            var hdrLen = BinaryPrimitives.ReadUInt16LittleEndian(span[6..8]);
            consumed = hdrLen;
            _headerDone = true;
        }

        while (span.Length - consumed >= 12)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[consumed..(consumed + 4)]);
            if (span.Length - consumed - 12 < size) break;
            var data = span[(consumed + 12)..(consumed + 12 + size)].ToArray();
            output.Add((data, IsAv1KeyFrame(data)));
            consumed += 12 + size;
        }
        _buf.RemoveRange(0, consumed);
        return output;
    }

    /// <summary>A temporal unit is a key frame if it contains a sequence header OBU (type 1).</summary>
    public static bool IsAv1KeyFrame(byte[] tu)
    {
        int i = 0;
        while (i < tu.Length)
        {
            byte h = tu[i];
            int type = (h >> 3) & 0xF;
            bool ext = (h & 0x4) != 0;
            bool hasSize = (h & 0x2) != 0;
            if (type == 1) return true;
            i += 1 + (ext ? 1 : 0);
            if (!hasSize) return false;
            ulong size = 0; int shift = 0;
            while (i < tu.Length)
            {
                byte b = tu[i++];
                size |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            i += (int)size;
        }
        return false;
    }
}
