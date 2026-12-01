using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Config;

public sealed record ValidationError(string Field, string Message);

public sealed class ProfileSpec
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? GameId { get; init; }
    public QualityMode QualityMode { get; init; } = QualityMode.Balanced;
    public LaunchConfig Launch { get; init; } = new();
    /// <summary>Optional strongly typed tweak applied on top of the preset, e.g. <c>c =&gt; c with { Fps = 120 }</c>.</summary>
    public Func<StreamConfig, StreamConfig>? Overrides { get; init; }
}

public static class ProfileFactory
{
    public static ControllerLayout DefaultControllerLayout() => new()
    {
        Id = "default-xbox",
        Name = "Xbox-style",
        Opacity = 0.6,
        Sticks =
        {
            new() { Id = "ls", X = 0.16, Y = 0.70, Radius = 0.10, DeadZone = 0.12, MapsTo = "left" },
            new() { Id = "rs", X = 0.72, Y = 0.78, Radius = 0.09, DeadZone = 0.12, MapsTo = "right" },
        },
        Buttons =
        {
            new() { Id = "a", Label = "A", X = 0.88, Y = 0.70, Radius = 0.045, MapsTo = "a" },
            new() { Id = "b", Label = "B", X = 0.94, Y = 0.58, Radius = 0.045, MapsTo = "b" },
            new() { Id = "x", Label = "X", X = 0.82, Y = 0.58, Radius = 0.045, MapsTo = "x" },
            new() { Id = "y", Label = "Y", X = 0.88, Y = 0.46, Radius = 0.045, MapsTo = "y" },
            new() { Id = "lb", Label = "LB", X = 0.08, Y = 0.30, Radius = 0.05, MapsTo = "lb" },
            new() { Id = "rb", Label = "RB", X = 0.92, Y = 0.30, Radius = 0.05, MapsTo = "rb" },
            new() { Id = "lt", Label = "LT", X = 0.08, Y = 0.15, Radius = 0.05, MapsTo = "lt" },
            new() { Id = "rt", Label = "RT", X = 0.92, Y = 0.15, Radius = 0.05, MapsTo = "rt" },
            new() { Id = "select", Label = "View", X = 0.42, Y = 0.12, Radius = 0.035, MapsTo = "select" },
            new() { Id = "start", Label = "Menu", X = 0.58, Y = 0.12, Radius = 0.035, MapsTo = "start" },
            new() { Id = "up", Label = "▲", X = 0.30, Y = 0.68, Radius = 0.035, MapsTo = "up" },
            new() { Id = "down", Label = "▼", X = 0.30, Y = 0.88, Radius = 0.035, MapsTo = "down" },
            new() { Id = "left", Label = "◀", X = 0.25, Y = 0.78, Radius = 0.035, MapsTo = "left" },
            new() { Id = "right", Label = "▶", X = 0.35, Y = 0.78, Radius = 0.035, MapsTo = "right" },
        },
    };

    public static StreamProfile Make(ProfileSpec spec)
    {
        var cfg = QualityPresets.Get(spec.QualityMode);
        if (spec.Overrides is not null) cfg = spec.Overrides(cfg);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new StreamProfile
        {
            Id = spec.Id,
            Name = spec.Name,
            GameId = spec.GameId,
            QualityMode = spec.QualityMode,
            Config = cfg,
            Launch = spec.Launch,
            ControllerLayout = DefaultControllerLayout(),
            Audio = new AudioSettings { MicPassthrough = false, Volume = 1.0 },
            CreatedAt = now,
            UpdatedAt = now,
        };
    }
}

public static class ProfileValidation
{
    private static readonly string[] Codecs = { "h264", "hevc", "av1" };
    private static readonly string[] AudioCodecs = { "opus", "aac", "pcm" };
    private static readonly string[] Orientations = { "landscape", "portrait" };

    public static List<ValidationError> Validate(StreamProfile p)
    {
        var e = new List<ValidationError>();
        var c = p.Config;
        if (string.IsNullOrWhiteSpace(p.Id)) e.Add(new("id", "id required"));
        if (string.IsNullOrWhiteSpace(p.Name)) e.Add(new("name", "name required"));
        if (c.Width < 320 || c.Width > 7680) e.Add(new("config.width", "width out of range"));
        if (c.Height < 240 || c.Height > 4320) e.Add(new("config.height", "height out of range"));
        if (c.Width % 2 != 0 || c.Height % 2 != 0) e.Add(new("config.size", "dimensions must be even for 4:2:0 encoding"));
        if (c.Fps < 15 || c.Fps > 240) e.Add(new("config.fps", "fps out of range"));
        if (c.BitrateKbps < 500 || c.BitrateKbps > 200000) e.Add(new("config.bitrateKbps", "bitrate out of range"));
        if (!Codecs.Contains(c.Codec)) e.Add(new("config.codec", "unknown codec"));
        if (!AudioCodecs.Contains(c.AudioCodec)) e.Add(new("config.audioCodec", "unknown audio codec"));
        if (c.AudioSampleRate < 8000 || c.AudioSampleRate > 192000) e.Add(new("config.audioSampleRate", "sample rate out of range"));
        if (c.AudioChannels < 1 || c.AudioChannels > 8) e.Add(new("config.audioChannels", "channels out of range"));
        if (!Orientations.Contains(c.Orientation)) e.Add(new("config.orientation", "bad orientation"));
        if (c.TenBit && c.Codec == "h264") e.Add(new("config.tenBit", "10-bit requires HEVC or AV1"));

        if (!Enum.IsDefined(p.Launch.Type)) e.Add(new("launch.type", "unknown launch type"));
        if (string.IsNullOrWhiteSpace(p.Launch.Target)) e.Add(new("launch.target", "target required"));

        if (p.ControllerLayout.Opacity < 0 || p.ControllerLayout.Opacity > 1)
            e.Add(new("controller.opacity", "opacity out of [0,1]"));
        foreach (var b in p.ControllerLayout.Buttons)
            if (b.X < 0 || b.X > 1 || b.Y < 0 || b.Y > 1)
                e.Add(new($"controller.{b.Id}", "button position out of [0,1]"));
        foreach (var s in p.ControllerLayout.Sticks)
            if (s.DeadZone < 0 || s.DeadZone >= 1)
                e.Add(new($"stick.{s.Id}", "deadZone out of [0,1)"));
        if (p.Audio.Volume < 0 || p.Audio.Volume > 1) e.Add(new("audio.volume", "volume out of [0,1]"));
        return e;
    }

    public static StreamProfile WithQuality(StreamProfile p, QualityMode mode, Func<StreamConfig, StreamConfig>? overrides = null)
    {
        var cfg = QualityPresets.Get(mode);
        if (overrides is not null) cfg = overrides(cfg);
        p.QualityMode = mode;
        p.Config = cfg;
        p.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return p;
    }
}
