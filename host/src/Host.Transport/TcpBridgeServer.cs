using System.Net;
using System.Net.Sockets;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Transport;

/// <summary>
/// Host-side TCP server. The bridge listens on a single port; the Android client
/// connects through the USB tunnel. Each accepted connection becomes an
/// <see cref="ITransport"/> driving the session state machine.
/// </summary>
public sealed class TcpBridgeServer : IDisposable
{
    private readonly TcpListener _listener;
    private CancellationTokenSource? _cts;

    public int Port { get; }

    /// <param name="port">TCP port (must match the adb reverse mapping).</param>
    /// <param name="bindAddress">
    /// Loopback for the adb-reverse tunnel (default, never exposed to the LAN);
    /// pass the RNDIS interface address when using USB tethering.
    /// </param>
    public TcpBridgeServer(int port = 19090, IPAddress? bindAddress = null)
    {
        Port = port;
        _listener = new TcpListener(bindAddress ?? IPAddress.Loopback, port);
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _listener.Start();
        _ = AcceptLoop(_cts.Token);
    }

    public event Action<ITransport>? OnClientConnected;

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                var transport = new SocketTransport(client);
                OnClientConnected?.Invoke(transport);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { /* swallow transient accept errors */ }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
