using UsbPcGpuBridge.Encoding;

namespace UsbPcGpuBridge.Core.Session;

/// <summary>
/// Keeps a disconnected client's encoder running for a grace period (spec
/// §5.1 resumeGraceMs) so a quick cable wiggle resumes in well under a second
/// instead of re-initialising the GPU encoder.
/// </summary>
public sealed class WarmEncoderPool : IAsyncDisposable
{
    private readonly TimeSpan _grace;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, (IVideoEncoder Encoder, DateTimeOffset Expires)> _parked = new();
    private readonly object _gate = new();

    public WarmEncoderPool(TimeSpan? grace = null, Func<DateTimeOffset>? now = null)
    {
        _grace = grace ?? TimeSpan.FromMilliseconds(8000);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public int Count { get { lock (_gate) return _parked.Count; } }

    public void Park(string deviceId, IVideoEncoder encoder)
    {
        IVideoEncoder? evicted = null;
        lock (_gate)
        {
            if (_parked.TryGetValue(deviceId, out var old) && !ReferenceEquals(old.Encoder, encoder)) evicted = old.Encoder;
            _parked[deviceId] = (encoder, _now() + _grace);
        }
        if (evicted is not null) _ = evicted.DisposeAsync().AsTask();
        _ = ExpireLater(deviceId, encoder);
    }

    /// <summary>Returns the parked encoder if still warm and compatible; otherwise disposes it.</summary>
    public IVideoEncoder? TryTake(string deviceId, EncoderSettings wanted)
    {
        (IVideoEncoder Encoder, DateTimeOffset Expires) entry;
        lock (_gate)
        {
            if (!_parked.Remove(deviceId, out entry)) return null;
        }
        bool fresh = entry.Expires >= _now();
        bool compatible = entry.Encoder.Settings with { OutputIndex = wanted.OutputIndex } == wanted with { Codec = entry.Encoder.Choice.Codec };
        if (fresh && compatible) return entry.Encoder;
        _ = entry.Encoder.DisposeAsync().AsTask();
        return null;
    }

    private async Task ExpireLater(string deviceId, IVideoEncoder encoder)
    {
        await Task.Delay(_grace + TimeSpan.FromMilliseconds(50));
        bool remove;
        lock (_gate)
        {
            remove = _parked.TryGetValue(deviceId, out var e) && ReferenceEquals(e.Encoder, encoder);
            if (remove) _parked.Remove(deviceId);
        }
        if (remove) await encoder.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        List<IVideoEncoder> all;
        lock (_gate) { all = _parked.Values.Select(v => v.Encoder).ToList(); _parked.Clear(); }
        foreach (var e in all) await e.DisposeAsync();
    }
}
