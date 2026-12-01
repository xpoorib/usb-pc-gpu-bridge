using System.Security.Cryptography;
using System.Text;

namespace UsbPcGpuBridge.Core.Security;

/// <summary>
/// Pairing primitives. Must stay byte-compatible with tools/src/session.ts and
/// the Kotlin client: proof = hex(HMAC-SHA256(key = deviceId, msg = pin + nonce)).
/// </summary>
public static class PairingCrypto
{
    public static string GeneratePin() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static string GenerateNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static string GenerateDeviceToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string PinProof(string pin, string nonce, string deviceId)
    {
        using var h = new HMACSHA256(System.Text.Encoding.UTF8.GetBytes(deviceId));
        return Convert.ToHexString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(pin + nonce))).ToLowerInvariant();
    }

    /// <summary>Constant-time comparison to avoid leaking proof prefixes via timing.</summary>
    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    /// <summary>Tokens are stored only as SHA-256 hashes — a leaked store can't be replayed.</summary>
    public static string HashToken(string token)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
