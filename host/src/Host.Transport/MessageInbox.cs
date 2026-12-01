using System.Threading.Channels;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Transport;

/// <summary>
/// Buffers incoming frames so request/response code can be written
/// sequentially (<c>await inbox.ExpectAsync(MessageType.Auth)</c>) without
/// racing the transport's delivery thread.
/// </summary>
public sealed class MessageInbox
{
    private readonly Channel<Frame> _ch = Channel.CreateUnbounded<Frame>(new() { SingleReader = true });

    public MessageInbox(ITransport transport)
    {
        transport.OnMessage(f => _ch.Writer.TryWrite(f));
    }

    public void Complete() => _ch.Writer.TryComplete();

    public ValueTask<Frame> NextAsync(CancellationToken ct) => _ch.Reader.ReadAsync(ct);

    public IAsyncEnumerable<Frame> ReadAllAsync(CancellationToken ct) => _ch.Reader.ReadAllAsync(ct);

    /// <summary>
    /// Wait for the next frame of <paramref name="type"/>. Frames of other types
    /// received meanwhile are passed to <paramref name="other"/> (or dropped).
    /// An ERROR or DISCONNECT from the peer aborts the wait.
    /// </summary>
    public async Task<Frame> ExpectAsync(MessageType type, TimeSpan timeout, CancellationToken ct = default, Action<Frame>? other = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var f = await _ch.Reader.ReadAsync(cts.Token);
                if (f.Type == type) return f;
                if (f.Type == MessageType.Disconnect)
                    throw new PeerDisconnectedException(ProtocolJson.Parse<Disconnect>(f));
                if (f.Type == MessageType.Error)
                {
                    var err = ProtocolJson.Parse<ErrorMsg>(f);
                    if (!err.Recoverable) throw new ProtocolException($"{err.Code}: {err.Message}");
                }
                other?.Invoke(f);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"timed out waiting for {type}");
        }
        catch (ChannelClosedException)
        {
            throw new PeerDisconnectedException(new Disconnect { Reason = "transport-closed", Reconnect = true });
        }
    }
}

public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}

public sealed class PeerDisconnectedException : Exception
{
    public Disconnect Info { get; }
    public PeerDisconnectedException(Disconnect info) : base($"peer disconnected: {info.Reason}") { Info = info; }
}
