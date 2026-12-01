using System.Buffers;
using System.Buffers.Binary;

namespace UsbPcGpuBridge.Protocol;

/// <summary>
/// Incremental, allocation-friendly frame decoder for TCP streams where bytes
/// arrive in arbitrary chunks. Feed it every chunk; it invokes
/// <see cref="OnFrame"/> for each complete frame.
/// </summary>
public sealed class FrameDecoder
{
    private readonly Action<Frame> _onFrame;
    private byte[] _buf = Array.Empty<byte>();

    public FrameDecoder(Action<Frame> onFrame)
    {
        _onFrame = onFrame ?? throw new ArgumentNullException(nameof(onFrame));
    }

    public void Feed(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length == 0) return;
        var next = new byte[_buf.Length + chunk.Length];
        if (_buf.Length > 0) Buffer.BlockCopy(_buf, 0, next, 0, _buf.Length);
        chunk.CopyTo(next.AsSpan(_buf.Length));
        _buf = next;

        for (;;)
        {
            if (_buf.Length < ProtocolConstants.HeaderSize) return;

            for (int i = 0; i < 4; i++)
            {
                if (_buf[i] != ProtocolConstants.Magic[i])
                    throw new InvalidOperationException("bad magic — stream desynchronized");
            }

            byte version = _buf[4];
            if (version != ProtocolConstants.ProtocolVersion)
                throw new InvalidOperationException($"unsupported protocol version {version}");

            bool encrypted = _buf[5] == 1;
            var type = (MessageType)_buf[6];
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(_buf.AsSpan(7));

            if (len > ProtocolConstants.MaxPayload)
                throw new InvalidOperationException($"payload {len} exceeds max");

            if (_buf.Length < ProtocolConstants.HeaderSize + len) return; // wait for full payload

            var payload = new byte[len];
            Buffer.BlockCopy(_buf, ProtocolConstants.HeaderSize, payload, 0, len);
            _buf = _buf.AsSpan(ProtocolConstants.HeaderSize + len).ToArray();

            _onFrame(new Frame(type, payload, encrypted));
        }
    }
}
