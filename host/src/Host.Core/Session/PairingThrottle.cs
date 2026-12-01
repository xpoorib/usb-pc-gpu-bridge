namespace UsbPcGpuBridge.Core.Session;

/// <summary>
/// Brute-force protection for 6-digit PINs: after <c>maxFailures</c> failed
/// attempts a device is locked out of pairing for <c>lockout</c>.
/// </summary>
public sealed class PairingThrottle
{
    private readonly int _maxFailures;
    private readonly TimeSpan _lockout;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, (int Failures, DateTimeOffset LockedUntil)> _state = new();

    public PairingThrottle(int maxFailures = 5, TimeSpan? lockout = null, Func<DateTimeOffset>? now = null)
    {
        _maxFailures = maxFailures;
        _lockout = lockout ?? TimeSpan.FromMinutes(10);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public bool TryBegin(string deviceId)
    {
        lock (_state)
            return !_state.TryGetValue(deviceId, out var s) || s.LockedUntil <= _now();
    }

    public void Failed(string deviceId)
    {
        lock (_state)
        {
            var s = _state.GetValueOrDefault(deviceId);
            var failures = s.Failures + 1;
            _state[deviceId] = failures >= _maxFailures ? (0, _now() + _lockout) : (failures, DateTimeOffset.MinValue);
        }
    }

    public void Succeeded(string deviceId) { lock (_state) _state.Remove(deviceId); }
}
