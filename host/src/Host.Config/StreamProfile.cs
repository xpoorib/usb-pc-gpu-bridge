using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Config;

public enum QualityMode { Performance, Balanced, Quality }

public enum LaunchType { Steam, Epic, Emu, Exe, Custom }

public sealed class LaunchConfig
{
    public LaunchType Type { get; set; }
    public string Target { get; set; } = "";     // steam/app id, exe path, or emulator id
    public string? Cwd { get; set; }
    public List<string> Args { get; set; } = new();
    public Dictionary<string, string> Env { get; set; } = new();
    public List<string> PreLaunch { get; set; } = new();
    public bool CloseOnStop { get; set; } = true;
}

public sealed class ControllerButton
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public double X { get; set; }      // normalized [0,1] within safe area
    public double Y { get; set; }
    public double Radius { get; set; }
    public string MapsTo { get; set; } = "";
}

public sealed class ControllerStick
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Radius { get; set; }
    public double DeadZone { get; set; }
    public string MapsTo { get; set; } = "left"; // left | right
}

public sealed class ControllerLayout
{
    public string Id { get; set; } = "default-xbox";
    public string Name { get; set; } = "Xbox-style";
    public double Opacity { get; set; } = 0.6;
    public List<ControllerButton> Buttons { get; set; } = new();
    public List<ControllerStick> Sticks { get; set; } = new();
}

public sealed class AudioSettings
{
    public bool MicPassthrough { get; set; }
    public string? MicDevice { get; set; }
    public double Volume { get; set; } = 1.0;
}

public sealed class StreamProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? GameId { get; set; }
    public QualityMode QualityMode { get; set; } = QualityMode.Balanced;
    public StreamConfig Config { get; set; } = new();
    public LaunchConfig Launch { get; set; } = new();
    public ControllerLayout ControllerLayout { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

/// <summary>Quality presets. Mirrors tools/src/adaptiveQuality.ts QUALITY_PRESETS.</summary>
public static class QualityPresets
{
    public static IReadOnlyDictionary<QualityMode, StreamConfig> All { get; } =
        new Dictionary<QualityMode, StreamConfig>
        {
            [QualityMode.Performance] = new()
            {
                Width = 1280, Height = 720, Fps = 60, BitrateKbps = 12000, Codec = "h264",
                AudioCodec = "opus", AudioSampleRate = 48000, AudioChannels = 2,
                MicPassthrough = false, Orientation = "landscape", LowLatency = true, TenBit = false,
                ControllerLayoutId = "default-xbox",
            },
            [QualityMode.Balanced] = new()
            {
                Width = 1920, Height = 1080, Fps = 60, BitrateKbps = 30000, Codec = "hevc",
                AudioCodec = "opus", AudioSampleRate = 48000, AudioChannels = 2,
                MicPassthrough = false, Orientation = "landscape", LowLatency = true, TenBit = false,
                ControllerLayoutId = "default-xbox",
            },
            [QualityMode.Quality] = new()
            {
                Width = 2560, Height = 1440, Fps = 60, BitrateKbps = 60000, Codec = "hevc",
                AudioCodec = "opus", AudioSampleRate = 48000, AudioChannels = 2,
                MicPassthrough = false, Orientation = "landscape", LowLatency = false, TenBit = true,
                ControllerLayoutId = "default-xbox",
            },
        };

    /// <summary>Returns a fresh copy so callers can mutate it safely.</summary>
    public static StreamConfig Get(QualityMode mode) => All[mode] with { };
}
