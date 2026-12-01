using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Transport;

/// <summary>Single logical, full-duplex connection to the peer.</summary>
public interface ITransport : IDisposable
{
    void Send(Frame frame);
    void SendJson<T>(MessageType type, T obj, bool encrypted = false);
    void SendJson(MessageType type, string json, bool encrypted = false);
    void OnMessage(Action<Frame> handler);
    bool Connected { get; }
    /// <summary>Raised once when the link drops (null = clean close).</summary>
    event Action<Exception?>? Closed;
}

/// <summary>Wraps a TCP socket as an <see cref="ITransport"/>.</summary>
public sealed class SocketTransport : ITransport
{
    private readonly System.Net.Sockets.TcpClient _client;
    private readonly System.Net.Sockets.NetworkStream _stream;
    private readonly FrameDecoder _decoder;
    private readonly List<Action<Frame>> _handlers = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _readBuf = new byte[64 * 1024];
    private readonly object _writeLock = new();

    /// <summary>Raised once when the peer closes or the socket faults.</summary>
    public event Action<Exception?>? Closed;

    public SocketTransport(System.Net.Sockets.TcpClient client)
    {
        _client = client;
        _client.NoDelay = true; // disable Nagle: latency matters more than packet count
        _stream = client.GetStream();
        _decoder = new FrameDecoder(f => Emit(f));
        _ = ReadLoop(_cts.Token);
    }

    public bool Connected => _client.Connected && _stream.CanWrite;

    public void Send(Frame frame)
    {
        if (!Connected) throw new InvalidOperationException("transport not connected");
        var bytes = frame.Encode();
        // Video, audio and control frames are produced on different threads;
        // serialize writes so frames are never interleaved on the wire.
        lock (_writeLock) _stream.Write(bytes, 0, bytes.Length);
    }

    public void SendJson<T>(MessageType type, T obj, bool encrypted = false)
        => Send(Frame.EncodeJson(type, System.Text.Json.JsonSerializer.Serialize(obj, ProtocolJson.Options), encrypted));

    public void SendJson(MessageType type, string json, bool encrypted = false)
        => Send(Frame.EncodeJson(type, json, encrypted));

    public void OnMessage(Action<Frame> handler) { lock (_handlers) _handlers.Add(handler); }

    private void Emit(Frame f)
    {
        Action<Frame>[] hs;
        lock (_handlers) hs = _handlers.ToArray();
        foreach (var h in hs) h(f);
    }

    private async Task ReadLoop(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var read = await _stream.ReadAsync(_readBuf, 0, _readBuf.Length, token);
                if (read == 0) break;
                _decoder.Feed(_readBuf.AsSpan(0, read));
            }
            Closed?.Invoke(null);
        }
        catch (OperationCanceledException) { Closed?.Invoke(null); }
        catch (Exception ex) { Closed?.Invoke(ex); /* host layer handles reconnect */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _stream.Dispose(); } catch { }
        try { _client.Dispose(); } catch { }
    }
}
