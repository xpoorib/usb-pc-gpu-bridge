using System.Text;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport.Adb;

namespace UsbPcGpuBridge.Protocol.Tests;

public class FramingTests
{
    [Fact]
    public void Encode_ProducesSpecHeader()
    {
        var bytes = new Frame(MessageType.Ping, new byte[] { 1, 2, 3 }).Encode();
        Assert.Equal(new byte[] { 0x42, 0x52, 0x47, 0x31, 1, 0, 11, 0, 0, 0, 3, 1, 2, 3 }, bytes);
    }

    [Fact]
    public void Decoder_ReassemblesByteByByte()
    {
        var a = Frame.EncodeJson(MessageType.Hello, new Hello { DeviceId = "phone" }).Encode();
        var b = new Frame(MessageType.VideoFrame, new byte[5000]).Encode();
        var all = a.Concat(b).ToArray();
        var got = new List<Frame>();
        var dec = new FrameDecoder(got.Add);
        foreach (var by in all) dec.Feed(new[] { by });
        Assert.Equal(2, got.Count);
        Assert.Equal(MessageType.Hello, got[0].Type);
        Assert.Equal(5000, got[1].Payload.Length);
    }

    [Fact]
    public void Decoder_RejectsBadMagic()
    {
        var dec = new FrameDecoder(_ => { });
        Assert.Throws<InvalidOperationException>(() => dec.Feed(System.Text.Encoding.ASCII.GetBytes("XXXX\x01\x00\x01\x00\x00\x00\x00")));
    }

    [Fact]
    public void Decoder_RejectsOversizedPayload()
    {
        var hdr = new byte[] { 0x42, 0x52, 0x47, 0x31, 1, 0, 7, 0x7F, 0xFF, 0xFF, 0xFF };
        Assert.Throws<InvalidOperationException>(() => new FrameDecoder(_ => { }).Feed(hdr));
    }

    [Fact]
    public void Json_IsCamelCaseAndOmitsNulls()
    {
        var json = System.Text.Encoding.UTF8.GetString(Frame.EncodeJson(MessageType.Auth, new Auth { DeviceId = "d", Ok = true, DeviceToken = "t" }).Payload);
        Assert.Contains("\"deviceId\":\"d\"", json);
        Assert.Contains("\"deviceToken\":\"t\"", json);
        Assert.DoesNotContain("pinProof", json);
    }

    [Fact]
    public void Json_ParsesTypeScriptReferencePayload()
    {
        // Exact payload shape produced by tools/src/mockClient.ts
        var f = Frame.EncodeJson(MessageType.StreamConfig,
            "{\"width\":1920,\"height\":1080,\"fps\":60,\"bitrateKbps\":30000,\"codec\":\"hevc\",\"audioCodec\":\"opus\"," +
            "\"audioSampleRate\":48000,\"audioChannels\":2,\"micPassthrough\":false,\"orientation\":\"landscape\"," +
            "\"lowLatency\":true,\"tenBit\":false,\"controllerLayoutId\":\"default-xbox\"}");
        var cfg = ProtocolJson.Parse<StreamConfig>(f);
        Assert.Equal(1920, cfg.Width);
        Assert.Equal("hevc", cfg.Codec);
        Assert.True(cfg.LowLatency);
    }

    [Fact]
    public void VideoFrame_RoundTrips()
    {
        var h = new VideoFrameHeader
        {
            FrameIndex = 42, Width = 1920, Height = 1080, Codec = VideoCodec.Hevc, FrameType = 1,
            Pts = 123456, Dts = 123456, DurationMs = 16, Flags = VideoFlags.LastFragment, Data = new byte[] { 9, 8, 7 },
        };
        var packed = VideoFrameCodec.Pack(h);
        Assert.Equal(VideoFrameCodec.HeaderSize + 3, packed.Length);
        var u = VideoFrameCodec.Unpack(packed);
        Assert.Equal(42u, u.FrameIndex);
        Assert.Equal(VideoCodec.Hevc, u.Codec);
        Assert.Equal(VideoFlags.LastFragment, u.Flags);
        Assert.Equal(new byte[] { 9, 8, 7 }, u.Data);
    }

    [Fact]
    public void AudioFrame_RoundTrips()
    {
        var packed = AudioFrameCodec.Pack(new AudioFrameHeader { Codec = AudioCodec.Opus, Channels = 2, SampleRate = 48000, Pts = 960, Data = new byte[] { 1 } });
        var u = AudioFrameCodec.Unpack(packed);
        Assert.Equal(AudioCodec.Opus, u.Codec);
        Assert.Equal(48000u, u.SampleRate);
        Assert.Equal(960u, u.Pts);
    }

    [Fact]
    public void Adb_ParsesDevicesAndSkipsHeader()
    {
        const string output = "List of devices attached\n" +
                              "R58M12ABCDE\tdevice usb:1-1 product:beyond1 model:SM_G973F device:beyond1 transport_id:3\n" +
                              "emulator-5554\tunauthorized\n" +
                              "192.168.1.5:5555\toffline\n";
        var devices = AdbClient.ParseDevices(output);
        Assert.Equal(3, devices.Count);
        Assert.Equal("SM_G973F", devices[0].Model);
        Assert.Equal(AdbState.Device, devices[0].State);
        Assert.Equal(AdbState.Unauthorized, devices[1].State);
        Assert.False(devices[2].Usb);
    }
}
