using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace UsbPcGpuBridge.Core.Security;

public sealed record PairedDevice(string DeviceId, string Name, string TokenHash, DateTimeOffset PairedAt, DateTimeOffset LastSeen);

/// <summary>Persists paired devices. Implementations never store raw tokens.</summary>
public interface ITokenStore
{
    /// <summary>Returns the device if <paramref name="token"/> is valid for <paramref name="deviceId"/>.</summary>
    PairedDevice? Validate(string deviceId, string token);
    /// <summary>Issue (and persist) a new token. Returns the raw token — send it once, never log it.</summary>
    string Issue(string deviceId, string name);
    bool Revoke(string deviceId);
    IReadOnlyList<PairedDevice> List();
}

/// <summary>Encrypts bytes at rest.</summary>
public interface IDataProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

/// <summary>Windows DPAPI (CurrentUser scope): only this Windows account can decrypt.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : IDataProtector
{
    private static readonly byte[] Entropy = "UsbPcGpuBridge.v1"u8.ToArray();
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>Test-only protector.</summary>
public sealed class NoopProtector : IDataProtector
{
    public byte[] Protect(byte[] data) => data;
    public byte[] Unprotect(byte[] data) => data;
}

public sealed class FileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly object _gate = new();
    private List<PairedDevice> _devices;

    public FileTokenStore(string path, IDataProtector protector)
    {
        _path = path;
        _protector = protector;
        _devices = Load();
    }

    public static FileTokenStore CreateDefault()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsbPcGpuBridge");
        Directory.CreateDirectory(dir);
        IDataProtector protector = OperatingSystem.IsWindows() ? new DpapiProtector() : new NoopProtector();
        return new FileTokenStore(Path.Combine(dir, "devices.dat"), protector);
    }

    private List<PairedDevice> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            var json = _protector.Unprotect(File.ReadAllBytes(_path));
            return JsonSerializer.Deserialize<List<PairedDevice>>(json) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            // Unreadable (other user / corrupted) → behave as "no paired devices".
            return new();
        }
    }

    private void Save()
    {
        var bytes = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(_devices));
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, _path, overwrite: true); // atomic replace
    }

    public PairedDevice? Validate(string deviceId, string token)
    {
        var hash = PairingCrypto.HashToken(token);
        lock (_gate)
        {
            var idx = _devices.FindIndex(d => d.DeviceId == deviceId && PairingCrypto.FixedTimeEquals(d.TokenHash, hash));
            if (idx < 0) return null;
            _devices[idx] = _devices[idx] with { LastSeen = DateTimeOffset.UtcNow };
            try { Save(); } catch (IOException) { /* lastSeen is cosmetic */ }
            return _devices[idx];
        }
    }

    public string Issue(string deviceId, string name)
    {
        var token = PairingCrypto.GenerateDeviceToken();
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _devices.RemoveAll(d => d.DeviceId == deviceId);
            _devices.Add(new PairedDevice(deviceId, name, PairingCrypto.HashToken(token), now, now));
            Save();
        }
        return token;
    }

    public bool Revoke(string deviceId)
    {
        lock (_gate)
        {
            var removed = _devices.RemoveAll(d => d.DeviceId == deviceId) > 0;
            if (removed) Save();
            return removed;
        }
    }

    public IReadOnlyList<PairedDevice> List() { lock (_gate) return _devices.ToList(); }
}

public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly Dictionary<string, PairedDevice> _d = new();
    public PairedDevice? Validate(string deviceId, string token)
        => _d.TryGetValue(deviceId, out var p) && PairingCrypto.FixedTimeEquals(p.TokenHash, PairingCrypto.HashToken(token)) ? p : null;
    public string Issue(string deviceId, string name)
    {
        var t = PairingCrypto.GenerateDeviceToken();
        _d[deviceId] = new PairedDevice(deviceId, name, PairingCrypto.HashToken(t), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        return t;
    }
    public bool Revoke(string deviceId) => _d.Remove(deviceId);
    public IReadOnlyList<PairedDevice> List() => _d.Values.ToList();
}
