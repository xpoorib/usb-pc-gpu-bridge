namespace UsbPcGpuBridge.Transport;

/// <summary>How the phone reaches the host's TCP server over the USB cable.</summary>
public enum TunnelMode
{
    /// <summary><c>adb reverse tcp:P tcp:P</c>: phone connects to 127.0.0.1:P (preferred).</summary>
    AdbReverse,
    /// <summary>USB tethering (RNDIS): phone connects to the PC's address on the USB interface, found via <see cref="TetherBeacon"/>.</summary>
    UsbTether,
}
