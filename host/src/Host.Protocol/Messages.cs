using System.Text.Json.Serialization;

namespace UsbPcGpuBridge.Protocol;

/// <summary>JSON control/telemetry message DTOs. camelCase on the wire.</summary>
public sealed class Hello
{
    public string DeviceId { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public int ProtocolVersion { get; set; }
    public bool Pairing { get; set; }
    public Capabilities Capabilities { get; set; } = new();
}

public sealed class Capabilities
{
    public bool UsbTether { get; set; }
    public bool Aoa { get; set; }
}

public sealed class Auth
{
    public string DeviceId { get; set; } = "";
    public string? Token { get; set; }
    public string? PinProof { get; set; }
    public string? Nonce { get; set; }
    public bool? Ok { get; set; }
    public string? DeviceToken { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
}

public enum AuthReason { Ok, BadPin, BadToken, Revoked }

public sealed class GameEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = ""; // steam | epic | emu | exe | custom
    public StreamConfig? DefaultProfile { get; set; }
}

public sealed class HostInfo
{
    public string HostName { get; set; } = "";
    public GpuInfo Gpu { get; set; } = new();
    public List<string> Encoders { get; set; } = new();
    public AudioInfo Audio { get; set; } = new();
    public int MaxBitrateKbps { get; set; }
    public List<GameEntry> Games { get; set; } = new();
    public UsbInfo Usb { get; set; } = new();
}

public sealed class GpuInfo
{
    public string Vendor { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Encoders { get; set; } = new();
}

public sealed class AudioInfo
{
    public List<int> SampleRates { get; set; } = new();
    public List<string> Codecs { get; set; } = new();
}

public sealed class UsbInfo
{
    public string Interface { get; set; } = "";
    public int ThroughputKbps { get; set; }
}

public sealed class ClientInfo
{
    public string Model { get; set; } = "";
    public int AndroidSdk { get; set; }
    public ScreenInfo Screen { get; set; } = new();
    public List<string> Decoders { get; set; } = new();
    public SensorInfo Sensors { get; set; } = new();
    public AudioInfo Audio { get; set; } = new();
    public FeatureInfo Features { get; set; } = new();
}

public sealed class ScreenInfo
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int RefreshHz { get; set; }
    public int Density { get; set; }
}

public sealed class SensorInfo
{
    public bool Gyro { get; set; }
    public bool Accel { get; set; }
    public bool Bluetooth { get; set; }
}

public sealed class FeatureInfo
{
    public bool VirtualGamepad { get; set; }
    public bool PeripheralGamepad { get; set; }
    public bool MicPassthrough { get; set; }
}

public sealed record StreamConfig
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public int BitrateKbps { get; set; }
    public string Codec { get; set; } = "hevc"; // h264 | hevc | av1
    public string AudioCodec { get; set; } = "opus"; // opus | aac | pcm
    public int AudioSampleRate { get; set; } = 48000;
    public int AudioChannels { get; set; } = 2;
    public bool MicPassthrough { get; set; }
    public string Orientation { get; set; } = "landscape"; // landscape | portrait
    public bool LowLatency { get; set; } = true;
    public bool TenBit { get; set; }
    public string ControllerLayoutId { get; set; } = "default-xbox";
}

public enum ControlAction { Start, Stop, Pause, Resume, Quality, PairPin, PairCancel, Launch }

public sealed class Control
{
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    public string? Pin { get; set; }
    public StreamConfig? Quality { get; set; }
    /// <summary>"launch" action: id of a game from HOST_INFO.games (spec §4.6 extension).</summary>
    public string? GameId { get; set; }
}

public enum InputKind { Touch, Mouse, Key, Gamepad, Gyro, Battery }

public sealed class InputEvent
{
    public string Id { get; set; } = "";
    public long Ts { get; set; }
    public int Seq { get; set; }
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    public System.Text.Json.JsonElement Data { get; set; }
}

public sealed class InputAck
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
}

public sealed class Ping
{
    public long T0 { get; set; }
    public int Seq { get; set; }
}

public sealed class Pong
{
    public long T0 { get; set; }
    public int Seq { get; set; }
}

public sealed class BatteryInfo
{
    public double Level { get; set; }
    public double TempC { get; set; }
    public bool Charging { get; set; }
}

public sealed class Stats
{
    [JsonPropertyName("side")] public string Side { get; set; } = "";
    public double Fps { get; set; }
    public double EncodeMs { get; set; }
    public double DecodeMs { get; set; }
    public double E2eMs { get; set; }
    public double BitrateKbps { get; set; }
    public double PacketLossPct { get; set; }
    public double UsbThroughputKbps { get; set; }
    public double RttMs { get; set; }
    public BatteryInfo Battery { get; set; } = new();
    public bool TempWarn { get; set; }
}

public sealed class ErrorMsg
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public bool Recoverable { get; set; } = true;
}

public sealed class Disconnect
{
    public string Reason { get; set; } = "";
    public bool Reconnect { get; set; }
}
