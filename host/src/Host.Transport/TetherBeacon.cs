using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace UsbPcGpuBridge.Transport;

/// <summary>
/// Announces the host on the USB-tethering (RNDIS) interface so the phone can
/// find it without ADB. Payload (UDP broadcast, port <see cref="Port"/>):
/// <c>{"magic":"BRG1","host":"PC","ip":"192.168.42.37","port":19090}</c>.
/// Bound to the RNDIS address, so it is never sent on Wi-Fi/Ethernet.
/// </summary>
public sealed class TetherBeacon : IDisposable
{
    public const int Port = 19091;
    private readonly IPAddress _ip;
    private readonly byte[] _payload;
    private readonly CancellationTokenSource _cts = new();
    private UdpClient? _udp;

    public TetherBeacon(IPAddress usbAddress, int bridgePort, string hostName)
    {
        _ip = usbAddress;
        _payload = BuildPayload(usbAddress.ToString(), bridgePort, hostName);
    }

    public static byte[] BuildPayload(string ip, int port, string host)
        => System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { magic = "BRG1", host, ip, port }));

    public void Start()
    {
        _udp = new UdpClient(new IPEndPoint(_ip, 0)) { EnableBroadcast = true };
        var target = new IPEndPoint(IPAddress.Broadcast, Port);
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try { await _udp.SendAsync(_payload, target, _cts.Token); } catch (OperationCanceledException) { break; } catch { }
                try { await Task.Delay(1000, _cts.Token); } catch { break; }
            }
        });
    }

    /// <summary>IPv4 address of the RNDIS / "Remote NDIS" USB network adapter, if up.</summary>
    public static IPAddress? FindUsbInterfaceAddress()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            var d = nic.Description;
            if (!(d.Contains("RNDIS", StringComparison.OrdinalIgnoreCase) || d.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase)))
                continue;
            var v4 = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 is not null) return v4.Address;
        }
        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp?.Dispose();
    }
}
