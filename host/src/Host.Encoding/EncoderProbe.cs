using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>
/// Discovers which encoders are usable and picks the best one with an automatic
/// fallback chain: vendor-native HW encoder → any other HW encoder → software.
/// Parsing and selection are pure functions so they are fully unit-testable.
/// </summary>
public static class EncoderProbe
{
    private static readonly Dictionary<(EncoderBackend, VideoCodec), string> Names = new()
    {
        [(EncoderBackend.Nvenc, VideoCodec.H264)] = "h264_nvenc",
        [(EncoderBackend.Nvenc, VideoCodec.Hevc)] = "hevc_nvenc",
        [(EncoderBackend.Nvenc, VideoCodec.Av1)] = "av1_nvenc",
        [(EncoderBackend.Amf, VideoCodec.H264)] = "h264_amf",
        [(EncoderBackend.Amf, VideoCodec.Hevc)] = "hevc_amf",
        [(EncoderBackend.Amf, VideoCodec.Av1)] = "av1_amf",
        [(EncoderBackend.Qsv, VideoCodec.H264)] = "h264_qsv",
        [(EncoderBackend.Qsv, VideoCodec.Hevc)] = "hevc_qsv",
        [(EncoderBackend.Qsv, VideoCodec.Av1)] = "av1_qsv",
        [(EncoderBackend.Software, VideoCodec.H264)] = "libx264",
        [(EncoderBackend.Software, VideoCodec.Hevc)] = "libx265",
        [(EncoderBackend.Software, VideoCodec.Av1)] = "libsvtav1",
    };

    public static string FfmpegName(EncoderBackend b, VideoCodec c) => Names[(b, c)];

    /// <summary>Parse <c>ffmpeg -hide_banner -encoders</c> output into the set of encoder names.</summary>
    public static HashSet<string> ParseFfmpegEncoders(string output)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            // Lines look like: " V....D h264_nvenc   NVIDIA NVENC H.264 encoder (codec h264)"
            var line = raw.TrimStart();
            if (line.Length < 8 || line[0] != 'V' || line[6] != ' ') continue;
            var rest = line[7..].TrimStart();
            var end = rest.IndexOf(' ');
            var name = end < 0 ? rest : rest[..end];
            if (name.Length > 0 && name != "=") set.Add(name);
        }
        return set;
    }

    public static GpuVendor VendorFromName(string adapterName)
    {
        var n = adapterName.ToLowerInvariant();
        if (n.Contains("nvidia") || n.Contains("geforce") || n.Contains("rtx") || n.Contains("quadro")) return GpuVendor.Nvidia;
        if (n.Contains("amd") || n.Contains("radeon")) return GpuVendor.Amd;
        if (n.Contains("intel") || n.Contains("arc") || n.Contains("iris") || n.Contains("uhd")) return GpuVendor.Intel;
        return GpuVendor.Unknown;
    }

    public static EncoderBackend? NativeBackend(GpuVendor v) => v switch
    {
        GpuVendor.Nvidia => EncoderBackend.Nvenc,
        GpuVendor.Amd => EncoderBackend.Amf,
        GpuVendor.Intel => EncoderBackend.Qsv,
        _ => null,
    };

    /// <summary>
    /// Ordered list of candidate encoders for the requested codec. Codec fallback
    /// (AV1 → HEVC → H.264) is appended after all back-ends for the requested
    /// codec are exhausted, because every Android device can decode H.264.
    /// </summary>
    public static List<EncoderChoice> Candidates(
        ISet<string> available, VideoCodec requested, GpuVendor vendor, ISet<VideoCodec>? clientDecoders = null)
    {
        var backends = new List<EncoderBackend>();
        if (NativeBackend(vendor) is { } native) backends.Add(native);
        foreach (var b in new[] { EncoderBackend.Nvenc, EncoderBackend.Amf, EncoderBackend.Qsv })
            if (!backends.Contains(b)) backends.Add(b);
        backends.Add(EncoderBackend.Software);

        var codecs = new List<VideoCodec> { requested };
        foreach (var c in new[] { VideoCodec.Hevc, VideoCodec.H264 })
            if (!codecs.Contains(c)) codecs.Add(c);
        if (clientDecoders is { Count: > 0 }) codecs.RemoveAll(c => !clientDecoders.Contains(c));

        var result = new List<EncoderChoice>();
        foreach (var codec in codecs)
            foreach (var b in backends)
            {
                var name = FfmpegName(b, codec);
                if (available.Contains(name)) result.Add(new EncoderChoice(b, codec, name));
            }
        return result;
    }

    public static EncoderChoice? Best(ISet<string> available, VideoCodec requested, GpuVendor vendor, ISet<VideoCodec>? clientDecoders = null)
        => Candidates(available, requested, vendor, clientDecoders).FirstOrDefault();
}
