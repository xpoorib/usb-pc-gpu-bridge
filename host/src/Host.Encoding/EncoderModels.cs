using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>Hardware/software encoder back-ends, in default preference order.</summary>
public enum EncoderBackend { Nvenc, Amf, Qsv, Software }

public enum GpuVendor { Unknown, Nvidia, Amd, Intel }

/// <summary>A concrete encoder: back-end + codec, mapped to an ffmpeg encoder name.</summary>
public sealed record EncoderChoice(EncoderBackend Backend, VideoCodec Codec, string FfmpegName)
{
    public bool IsHardware => Backend != EncoderBackend.Software;
    public override string ToString() => $"{Backend}/{Codec} ({FfmpegName})";
}

/// <summary>One complete encoded access unit (a whole video frame).</summary>
public sealed class EncodedFrame
{
    public required uint Index { get; init; }
    public required byte[] Data { get; init; }
    public required bool KeyFrame { get; init; }
    public required VideoCodec Codec { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Capture timestamp (Stopwatch ms) used for encode-latency metrics.</summary>
    public required double CaptureMs { get; init; }
    public required double EncodedMs { get; init; }
    public double EncodeLatencyMs => Math.Max(0, EncodedMs - CaptureMs);
}

public sealed record EncoderSettings
{
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public int Fps { get; init; } = 60;
    public int BitrateKbps { get; init; } = 30000;
    public VideoCodec Codec { get; init; } = VideoCodec.Hevc;
    public bool LowLatency { get; init; } = true;
    public bool TenBit { get; init; }
    /// <summary>DXGI output index (monitor) to capture; 0 = primary.</summary>
    public int OutputIndex { get; init; }
    /// <summary>Keyframe interval in seconds. Short GOPs speed up recovery after loss.</summary>
    public double GopSeconds { get; init; } = 2.0;

    public static EncoderSettings From(StreamConfig c, int outputIndex = 0) => new()
    {
        Width = c.Width,
        Height = c.Height,
        Fps = c.Fps,
        BitrateKbps = c.BitrateKbps,
        Codec = CodecNames.Parse(c.Codec),
        LowLatency = c.LowLatency,
        TenBit = c.TenBit,
        OutputIndex = outputIndex,
    };
}

public static class CodecNames
{
    public static VideoCodec Parse(string s) => s.ToLowerInvariant() switch
    {
        "h264" or "avc" => VideoCodec.H264,
        "hevc" or "h265" => VideoCodec.Hevc,
        "av1" => VideoCodec.Av1,
        _ => throw new ArgumentException($"unknown codec '{s}'"),
    };

    public static string ToWire(VideoCodec c) => c switch
    {
        VideoCodec.H264 => "h264",
        VideoCodec.Hevc => "hevc",
        VideoCodec.Av1 => "av1",
        _ => "h264",
    };
}

/// <summary>Video encoder contract. Implementations must be restartable.</summary>
public interface IVideoEncoder : IAsyncDisposable
{
    EncoderChoice Choice { get; }
    EncoderSettings Settings { get; }
    event Action<EncodedFrame>? FrameEncoded;
    /// <summary>Raised when the encoder dies unexpectedly (driver reset, codec failure).</summary>
    event Action<Exception>? Faulted;
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
    /// <summary>Apply new settings (bitrate/resolution/fps). May restart the pipeline.</summary>
    Task ReconfigureAsync(EncoderSettings settings, CancellationToken ct = default);
    /// <summary>Ask for an IDR as soon as possible (e.g. after client reconnect or loss).</summary>
    void RequestKeyFrame();
}
