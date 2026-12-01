using System.Security.Cryptography;
using System.Text;

namespace UsbPcGpuBridge.Core;

/// <summary>
/// PII hygiene for logs: device ids / ADB serials are logged only as a short
/// salted hash, which is stable within an install (useful for debugging) but
/// not linkable to the physical device.
/// </summary>
public static class Redact
{
    private static readonly byte[] Salt = RandomNumberGenerator.GetBytes(16);

    public static string Id(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "-";
        var h = HMACSHA256.HashData(Salt, System.Text.Encoding.UTF8.GetBytes(value));
        return "dev-" + Convert.ToHexString(h, 0, 4).ToLowerInvariant();
    }
}
