using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Diagnostics;

/// <summary>
/// Port of tools/src/adaptiveQuality.ts. Continuously adjusts resolution / fps /
/// bitrate / codec based on USB throughput, decode & end-to-end latency, packet
/// loss, and device thermal state. Deterministic and unit-testable.
/// </summary>
public sealed class AdaptiveQualityController
{
    private readonly AdaptiveTuning _t;
    private readonly Func<long> _now;
    private StreamConfig _cfg;
    private int _goodSamples;
    private int _badSamples;
    private long _lastChange;

    public AdaptiveQualityController(StreamConfig initial, AdaptiveTuning? tuning = null, Func<long>? now = null)
    {
        _cfg = initial with { };
        _t = tuning ?? AdaptiveTuning.Default;
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public StreamConfig Config => _cfg;

    public void SetConfig(StreamConfig next) => _cfg = next with { };

    public (StreamConfig config, bool changed, string? reason) Update(Stats sample)
    {
        var prev = JsonOf(_cfg);
        var ts = _now();

        // Thermal management — highest priority, always acts.
        if (sample.Battery.TempC >= _t.TempCriticalC)
        {
            _cfg.Fps = Math.Min(_cfg.Fps, 30);
            _cfg = DownResolution(_cfg);
            _cfg.BitrateKbps = Math.Max(_t.MinBitrateKbps, (int)Math.Round(_cfg.BitrateKbps * 0.7, MidpointRounding.AwayFromZero));
            _lastChange = ts;
            return Commit(prev, "thermal-critical");
        }
        if (sample.Battery.TempC >= _t.TempWarnC && _cfg.Fps > 30)
        {
            _cfg.Fps = 30;
            _lastChange = ts;
            return Commit(prev, "thermal-warn");
        }

        var safeKbps = (int)Math.Round(sample.UsbThroughputKbps * _t.ThroughputSafety, MidpointRounding.AwayFromZero);
        var ceiling = Math.Min(_t.MaxBitrateKbps, safeKbps == 0 ? _t.MaxBitrateKbps : safeKbps);

        // Always honor the throughput ceiling.
        if (_cfg.BitrateKbps > ceiling)
        {
            _cfg.BitrateKbps = ceiling;
            _lastChange = ts;
            return Commit(prev, "throughput-clamp");
        }

        var cooldownMs = 1000;
        var canChange = ts - _lastChange >= cooldownMs;

        var latencyBad = sample.E2eMs > _t.TargetE2eMs || sample.PacketLossPct > _t.LossCeilingPct;
        if (latencyBad)
        {
            _badSamples++;
            _goodSamples = 0;
        }
        else if (sample.E2eMs < _t.UpgradeE2eMs && sample.PacketLossPct <= _t.LossCeilingPct * 0.5)
        {
            _goodSamples++;
            _badSamples = 0;
        }
        else
        {
            _goodSamples = 0;
            _badSamples = 0;
        }

        if (_badSamples >= _t.RequiredStableSamples && canChange)
        {
            _cfg.BitrateKbps = Math.Max(_t.MinBitrateKbps, _cfg.BitrateKbps - _t.BitrateDownStepKbps);
            if (_cfg.BitrateKbps <= _t.MinBitrateKbps)
            {
                var before = JsonOf(_cfg);
                _cfg = DownResolution(_cfg);
                if (before != JsonOf(_cfg))
                    _cfg.BitrateKbps = Math.Min(ceiling, _cfg.BitrateKbps + _t.BitrateUpStepKbps);
            }
            _badSamples = 0;
            _lastChange = ts;
            return Commit(prev, "latency-loss");
        }

        if (_goodSamples >= _t.RequiredStableSamples && canChange && _cfg.BitrateKbps < ceiling)
        {
            _cfg.BitrateKbps = Math.Min(ceiling, _cfg.BitrateKbps + _t.BitrateUpStepKbps);
            _goodSamples = 0;
            _lastChange = ts;
            return Commit(prev, "headroom");
        }

        return (_cfg, false, null);
    }

    private static readonly (int w, int h)[] Ladder =
    {
        (854, 480), (1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160),
    };

    private static StreamConfig DownResolution(StreamConfig cfg)
    {
        var idx = Array.FindIndex(Ladder, r => r.w == cfg.Width && r.h == cfg.Height);
        if (idx > 0)
        {
            var r = Ladder[idx - 1];
            return cfg with { Width = r.w, Height = r.h };
        }
        return cfg;
    }

    private static string JsonOf(StreamConfig c) => System.Text.Json.JsonSerializer.Serialize(c);

    private (StreamConfig, bool, string?) Commit(string prev, string reason)
        => (_cfg, JsonOf(_cfg) != prev, reason);
}

public sealed class AdaptiveTuning
{
    public double TargetE2eMs { get; init; } = 40;
    public double UpgradeE2eMs { get; init; } = 22;
    public double LossCeilingPct { get; init; } = 1.5;
    public double TempWarnC { get; init; } = 40;
    public double TempCriticalC { get; init; } = 46;
    public double ThroughputSafety { get; init; } = 0.6;
    public int BitrateUpStepKbps { get; init; } = 2000;
    public int BitrateDownStepKbps { get; init; } = 4000;
    public int MinBitrateKbps { get; init; } = 4000;
    public int MaxBitrateKbps { get; init; } = 120000;
    public int RequiredStableSamples { get; init; } = 5;

    public static readonly AdaptiveTuning Default = new();
}
