using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Core.Session;

/// <summary>
/// Decides the final stream config from the client's proposal, its
/// capabilities, the host's encoders and the measured USB throughput.
/// Pure function — exhaustively unit-tested.
/// </summary>
public static class StreamNegotiator
{
    public static StreamConfig Decide(ClientInfo client, StreamConfig proposed, HostInfo host)
    {
        var cfg = proposed with { };

        // Codec: client-requested if both sides support it, else best common.
        var hostCodecs = HostCodecs(host);
        var clientCodecs = client.Decoders.Select(d => d.ToLowerInvariant()).ToHashSet();
        string[] order = { cfg.Codec, "hevc", "h264", "av1" };
        cfg.Codec = order.FirstOrDefault(c => hostCodecs.Contains(c) && (clientCodecs.Count == 0 || clientCodecs.Contains(c))) ?? "h264";
        if (cfg.Codec == "h264") cfg.TenBit = false;

        // Resolution: never exceed the client's native panel (in landscape terms).
        if (client.Screen.Width > 0 && client.Screen.Height > 0)
        {
            int panelLong = Math.Max(client.Screen.Width, client.Screen.Height);
            int panelShort = Math.Min(client.Screen.Width, client.Screen.Height);
            int reqLong = Math.Max(cfg.Width, cfg.Height), reqShort = Math.Min(cfg.Width, cfg.Height);
            double scale = Math.Min(1.0, Math.Min((double)panelLong / reqLong, (double)panelShort / reqShort));
            reqLong = Even((int)(reqLong * scale)); reqShort = Even((int)(reqShort * scale));
            bool portrait = cfg.Orientation == "portrait";
            cfg.Width = portrait ? reqShort : reqLong;
            cfg.Height = portrait ? reqLong : reqShort;
        }

        // Frame rate: cap at the panel refresh rate.
        if (client.Screen.RefreshHz > 0) cfg.Fps = Math.Min(cfg.Fps, client.Screen.RefreshHz);
        cfg.Fps = Math.Clamp(cfg.Fps, 15, 240);

        // Bitrate: host max and 60% of measured USB throughput.
        var ceiling = host.MaxBitrateKbps > 0 ? host.MaxBitrateKbps : 120_000;
        if (host.Usb.ThroughputKbps > 0) ceiling = Math.Min(ceiling, (int)(host.Usb.ThroughputKbps * 0.6));
        cfg.BitrateKbps = Math.Clamp(cfg.BitrateKbps, 1000, Math.Max(1000, ceiling));

        if (!client.Features.MicPassthrough) cfg.MicPassthrough = false;
        if (!host.Audio.Codecs.Contains(cfg.AudioCodec)) cfg.AudioCodec = "opus";
        return cfg;
    }

    public static HashSet<string> HostCodecs(HostInfo host)
    {
        var set = new HashSet<string>();
        foreach (var e in host.Encoders.Concat(host.Gpu.Encoders))
        {
            var n = e.ToLowerInvariant();
            if (n.StartsWith("h264") || n == "h264") set.Add("h264");
            if (n.StartsWith("hevc") || n == "hevc") set.Add("hevc");
            if (n.StartsWith("av1") || n == "av1") set.Add("av1");
        }
        if (set.Count == 0) set.Add("h264");
        return set;
    }

    public static HashSet<VideoCodec> ClientCodecs(ClientInfo c)
        => c.Decoders.Select(d => { try { return (VideoCodec?)CodecNames.Parse(d); } catch { return null; } })
                     .Where(v => v.HasValue).Select(v => v!.Value).ToHashSet();

    private static int Even(int v) => Math.Max(2, v & ~1);
}
