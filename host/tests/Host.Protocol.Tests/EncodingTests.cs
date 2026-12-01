using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Streaming;

namespace UsbPcGpuBridge.Protocol.Tests;

public class EncodingTests
{
    private const string FfmpegEncoders = """
        Encoders:
         V..... = Video
         ------
         V....D libx264              libx264 H.264 / AVC / MPEG-4 AVC (codec h264)
         V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)
         V....D hevc_nvenc           NVIDIA NVENC hevc encoder (codec hevc)
         V....D h264_qsv             H.264 (Intel Quick Sync Video acceleration) (codec h264)
         V....D hevc_amf             AMD AMF HEVC encoder (codec hevc)
         A....D libopus              libopus Opus (codec opus)
        """;

    [Fact]
    public void Probe_ParsesVideoEncodersOnly()
    {
        var set = EncoderProbe.ParseFfmpegEncoders(FfmpegEncoders);
        Assert.Contains("h264_nvenc", set);
        Assert.Contains("hevc_amf", set);
        Assert.DoesNotContain("libopus", set);
        Assert.DoesNotContain("=", set);
    }

    [Fact]
    public void Probe_PrefersVendorNativeThenFallsBack()
    {
        var set = EncoderProbe.ParseFfmpegEncoders(FfmpegEncoders);
        var c = EncoderProbe.Candidates(set, VideoCodec.Hevc, GpuVendor.Amd);
        Assert.Equal("hevc_amf", c[0].FfmpegName);
        Assert.Equal("hevc_nvenc", c[1].FfmpegName);
        Assert.Contains(c, x => x.FfmpegName == "libx264"); // software is always last-resort
        Assert.Equal(EncoderBackend.Software, c[^1].Backend);
    }

    [Fact]
    public void Probe_FallsBackFromAv1ToCodecTheClientCanDecode()
    {
        var set = EncoderProbe.ParseFfmpegEncoders(FfmpegEncoders);
        var best = EncoderProbe.Best(set, VideoCodec.Av1, GpuVendor.Nvidia, new HashSet<VideoCodec> { VideoCodec.H264 });
        Assert.Equal("h264_nvenc", best!.FfmpegName);
    }

    [Fact]
    public void Probe_DetectsVendor()
    {
        Assert.Equal(GpuVendor.Nvidia, EncoderProbe.VendorFromName("NVIDIA GeForce RTX 4070"));
        Assert.Equal(GpuVendor.Amd, EncoderProbe.VendorFromName("AMD Radeon RX 7800 XT"));
        Assert.Equal(GpuVendor.Intel, EncoderProbe.VendorFromName("Intel(R) Arc(TM) A770"));
    }

    [Fact]
    public void FfmpegArgs_NvencIsLowLatencyCbrWithAud()
    {
        var args = FfmpegArgs.Build(new EncoderChoice(EncoderBackend.Nvenc, VideoCodec.H264, "h264_nvenc"),
            new EncoderSettings { Width = 1280, Height = 720, Fps = 60, BitrateKbps = 12000, Codec = VideoCodec.H264 });
        var joined = string.Join(' ', args);
        Assert.Contains("ddagrab", joined);
        Assert.Contains("-tune ull", joined);
        Assert.Contains("-bf 0", joined);
        Assert.Contains("-g 120", joined);
        Assert.Contains("h264_metadata=aud=insert", joined);
        Assert.Contains("-b:v 12000k", joined);
        Assert.Equal("pipe:1", args[^1]);
    }

    [Fact]
    public void FfmpegArgs_Av1UsesIvf()
    {
        var args = FfmpegArgs.Build(new EncoderChoice(EncoderBackend.Nvenc, VideoCodec.Av1, "av1_nvenc"), new EncoderSettings { Codec = VideoCodec.Av1 });
        Assert.Contains("ivf", args);
    }

    private static byte[] Nal(params byte[] body) => new byte[] { 0, 0, 0, 1 }.Concat(body).ToArray();

    [Fact]
    public void AnnexB_SplitsOnAudAndFlagsIdr()
    {
        // AU1: AUD, SPS, PPS, IDR ; AU2: AUD, non-IDR slice ; AU3: AUD (start of next)
        var stream = Nal(0x09, 0xF0).Concat(Nal(0x67, 1, 2)).Concat(Nal(0x68, 3)).Concat(Nal(0x65, 0xAA, 0xBB))
            .Concat(Nal(0x09, 0xF0)).Concat(Nal(0x41, 0xCC))
            .Concat(Nal(0x09, 0xF0)).Concat(Nal(0x41, 0xDD)).ToArray();

        // Feed in awkward chunk sizes to exercise the incremental path.
        var splitter = new AnnexBAccessUnitSplitter(VideoCodec.H264);
        var units = new List<(byte[] Data, bool KeyFrame)>();
        for (int i = 0; i < stream.Length; i += 3)
            units.AddRange(splitter.Feed(stream.AsSpan(i, Math.Min(3, stream.Length - i))));

        Assert.Equal(2, units.Count);
        Assert.True(units[0].KeyFrame);
        Assert.False(units[1].KeyFrame);
        Assert.Equal(Nal(0x09, 0xF0).Concat(Nal(0x41, 0xCC)).ToArray(), units[1].Data);
        var tail = splitter.Flush();
        Assert.NotNull(tail);
        Assert.False(tail!.Value.KeyFrame);
    }

    [Fact]
    public void AnnexB_DetectsHevcIrap()
    {
        // HEVC NAL header: type in bits 1..6 of the first byte. IDR_W_RADL = 19 → 0x26.
        Assert.True(AnnexBAccessUnitSplitter.IsKeyFrame(VideoCodec.Hevc, Nal(0x46, 0x01).Concat(Nal(0x26, 0x01)).ToArray()));
        Assert.False(AnnexBAccessUnitSplitter.IsKeyFrame(VideoCodec.Hevc, Nal(0x46, 0x01).Concat(Nal(0x02, 0x01)).ToArray()));
    }

    [Fact]
    public void Ivf_ReadsFramesAndDetectsSequenceHeader()
    {
        var header = new byte[32];
        "DKIF"u8.CopyTo(header);
        header[6] = 32;
        byte[] Frame(byte[] data)
        {
            var f = new byte[12 + data.Length];
            BitConverter.GetBytes(data.Length).CopyTo(f, 0);
            data.CopyTo(f, 12);
            return f;
        }
        var key = new byte[] { 0x0A, 0x01, 0x00 };   // OBU_SEQUENCE_HEADER (type 1), has_size, size 1
        var inter = new byte[] { 0x32, 0x01, 0x00 }; // OBU_FRAME (type 6)
        var bytes = header.Concat(Frame(key)).Concat(Frame(inter)).ToArray();

        var r = new IvfReader();
        var got = r.Feed(bytes.AsSpan(0, 40));
        got.AddRange(r.Feed(bytes.AsSpan(40)));
        Assert.Equal(2, got.Count);
        Assert.True(got[0].KeyFrame);
        Assert.False(got[1].KeyFrame);
    }

    [Fact]
    public void Fragmenter_SplitsAndReassembler_Restores()
    {
        var data = Enumerable.Range(0, 2500).Select(i => (byte)i).ToArray();
        var frame = new VideoFrameHeader { FrameIndex = 7, Width = 1280, Height = 720, Codec = VideoCodec.H264, FrameType = 1, Data = data };
        var parts = VideoFragmenter.Fragment(frame, fragmentMax: 1000).ToList();
        Assert.Equal(3, parts.Count);

        var r = new FrameReassembler();
        VideoFrameHeader? done = null;
        foreach (var p in parts) done = r.Push(VideoFrameCodec.Unpack(p)) ?? done;
        Assert.NotNull(done);
        Assert.Equal(data, done!.Data);
        Assert.Equal(7u, done.FrameIndex);
    }

    [Fact]
    public void Reassembler_DropsIncompleteFrameWhenNextStarts()
    {
        var r = new FrameReassembler();
        Assert.Null(r.Push(new VideoFrameHeader { FrameIndex = 1, Flags = VideoFlags.Fragmented, Data = new byte[] { 1 } }));
        var whole = r.Push(new VideoFrameHeader { FrameIndex = 2, Flags = VideoFlags.None, Data = new byte[] { 2 } });
        Assert.Equal(new byte[] { 2 }, whole!.Data);
    }

    [Fact]
    public void Opus_Emits10msPackets()
    {
        var opus = new OpusPacketizer();
        var pcm = new short[OpusPacketizer.FrameSamplesPerChannel * OpusPacketizer.Channels * 3 + 10];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Sin(i * 0.05) * 8000);
        var packets = opus.Push(pcm);
        Assert.Equal(3, packets.Count);
        Assert.All(packets, p => Assert.InRange(p.Length, 1, 1500));
    }
}
