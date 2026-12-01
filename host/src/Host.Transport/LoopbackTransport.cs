using System.Threading.Channels;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Transport;

/// <summary>
/// In-process transport pair for tests and the offline demo. Every frame is
/// round-tripped through the real wire encoder/decoder so tests exercise the
/// exact byte format. Delivery is asynchronous and ordered (like the TS
/// reference's setImmediate delivery) so receivers never miss a reply that
/// arrives before they subscribe to it.
/// </summary>
public sealed class LoopbackTransport : ITransport
{
    private readonly List<Action<Frame>> _handlers = new();
    private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
    private readonly FrameDecoder _decoder;
    private LoopbackTransport? _peer;
    private volatile bool _closed;
    public string Tag { get; }

    private LoopbackTransport(string tag)
    {
        Tag = tag;
        _decoder = new FrameDecoder(f => { Action<Frame>[] hs; lock (_handlers) hs = _handlers.ToArray(); foreach (var h in hs) h(f); });
        _ = Task.Run(Pump);
    }

    public static (LoopbackTransport A, LoopbackTransport B) CreatePair()
    {
        var a = new LoopbackTransport("A");
        var b = new LoopbackTransport("B");
        a._peer = b; b._peer = a;
        return (a, b);
    }

    public bool Connected => !_closed && _peer is { _closed: false };

    public void Send(Frame frame)
    {
        if (!Connected) throw new InvalidOperationException("loopback closed");
        _peer!._inbound.Writer.TryWrite(frame.Encode());
    }

    public void SendJson<T>(MessageType type, T obj, bool encrypted = false) => Send(Frame.EncodeJson(type, obj, encrypted));
    public void SendJson(MessageType type, string json, bool encrypted = false) => Send(Frame.EncodeJson(type, json, encrypted));

    public void OnMessage(Action<Frame> handler) { lock (_handlers) _handlers.Add(handler); }

    public event Action<Exception?>? Closed;

    private async Task Pump()
    {
        await foreach (var bytes in _inbound.Reader.ReadAllAsync())
        {
            try { _decoder.Feed(bytes); } catch { /* handler errors are the receiver's problem */ }
        }
    }

    /// <summary>Simulate a cable pull: both ends observe the disconnect.</summary>
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _inbound.Writer.TryComplete();
        Closed?.Invoke(null);
        _peer?.Dispose();
    }
}
