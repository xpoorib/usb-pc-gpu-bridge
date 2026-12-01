using System.Globalization;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>
/// Builds the ffmpeg command line for zero-copy GPU capture + hardware encode.
///
/// Capture uses <c>ddagrab</c> (DXGI Desktop Duplication) which keeps frames in
/// GPU memory as D3D11 textures, so NVENC/AMF/QSV can encode without a round
/// trip through system RAM. Output is a raw elementary stream on stdout:
/// Annex-B with AUD delimiters for H.264/HEVC and IVF for AV1.
/// </summary>
public static class FfmpegArgs
{
    public static List<string> Build(EncoderChoice enc, EncoderSettings s)
    {
        var inv = CultureInfo.InvariantCulture;
        var gop = Math.Max(1, (int)Math.Round(s.Fps * s.GopSeconds));
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-nostdin",
            "-fflags", "nobuffer", "-flags", "low_delay",
            "-f", "lavfi",
            "-i", $"ddagrab=output_idx={s.OutputIndex}:framerate={s.Fps}:draw_mouse=1",
        };

        // Scale on the GPU when possible; fall back to CPU scale for software encoders.
        var pixFmt = s.TenBit ? "p010" : "nv12";
        string vf = enc.Backend switch
        {
            EncoderBackend.Qsv => $"hwmap=derive_device=qsv,format=qsv,scale_qsv=w={s.Width}:h={s.Height}",
            EncoderBackend.Software => $"hwdownload,format=bgra,scale={s.Width}:{s.Height}:flags=fast_bilinear,format={(s.TenBit ? "yuv420p10le" : "yuv420p")}",
            _ => $"scale_d3d11=width={s.Width}:height={s.Height}:format={pixFmt}",
        };
        args.AddRange(new[] { "-vf", vf });

        args.AddRange(new[] { "-c:v", enc.FfmpegName });
        var kbps = s.BitrateKbps.ToString(inv);
        // CBR with a ~1-frame VBV keeps per-frame size bounded => smooth pacing over USB.
        var vbv = Math.Max(1, s.BitrateKbps / Math.Max(1, s.Fps)).ToString(inv);
        args.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{vbv}k" });
        args.AddRange(new[] { "-g", gop.ToString(inv), "-bf", "0" });

        switch (enc.Backend)
        {
            case EncoderBackend.Nvenc:
                args.AddRange(new[] { "-preset", s.LowLatency ? "p1" : "p4", "-tune", s.LowLatency ? "ull" : "ll",
                                      "-rc", "cbr", "-zerolatency", "1", "-delay", "0", "-forced-idr", "1" });
                if (s.TenBit && enc.Codec != VideoCodec.H264) args.AddRange(new[] { "-profile:v", "main10" });
                break;
            case EncoderBackend.Amf:
                args.AddRange(new[] { "-usage", s.LowLatency ? "ultralowlatency" : "lowlatency",
                                      "-quality", s.LowLatency ? "speed" : "balanced", "-rc", "cbr" });
                if (enc.Codec == VideoCodec.H264) args.AddRange(new[] { "-header_insertion_mode", "idr" });
                break;
            case EncoderBackend.Qsv:
                args.AddRange(new[] { "-preset", s.LowLatency ? "veryfast" : "medium", "-low_power", "1",
                                      "-async_depth", "1", "-look_ahead", "0" });
                break;
            case EncoderBackend.Software:
                if (enc.Codec == VideoCodec.Av1)
                    args.AddRange(new[] { "-preset", "12", "-svtav1-params", "rc=2:pred-struct=1:lookahead=0" });
                else
                    args.AddRange(new[] { "-preset", "ultrafast", "-tune", "zerolatency" });
                break;
        }

        switch (enc.Codec)
        {
            // dump_extra repeats SPS/PPS(/VPS) on every IDR so a client that (re)joins a
            // warm encoder can start decoding at the next keyframe; AUDs delimit frames.
            case VideoCodec.H264:
                args.AddRange(new[] { "-bsf:v", "dump_extra=freq=keyframe,h264_metadata=aud=insert", "-f", "h264" });
                break;
            case VideoCodec.Hevc:
                args.AddRange(new[] { "-bsf:v", "dump_extra=freq=keyframe,hevc_metadata=aud=insert", "-f", "hevc" });
                break;
            case VideoCodec.Av1:
                args.AddRange(new[] { "-f", "ivf" });
                break;
        }
        args.Add("pipe:1");
        return args;
    }
}
