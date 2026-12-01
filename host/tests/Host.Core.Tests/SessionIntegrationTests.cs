using System.Text.Json;
using UsbPcGpuBridge.Core.Security;
using UsbPcGpuBridge.Core.Session;
using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Input;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport;

namespace UsbPcGpuBridge.Core.Tests;

/// <summary>Deterministic stand-in for the GPU encoder: emits an IDR then inter frames on a timer.</summary>
internal sealed class FakeEncoder : IVideoEncoder
{
    private CancellationTokenSource? _cts;
    private uint _i;
    private volatile bool _forceKey = true;
    public EncoderChoice Choice { get; }
    public EncoderSettings Settings { get; private set; }
    public int Starts, Reconfigures;
    public bool Disposed;
    public event Action<EncodedFrame>? FrameEncoded;
    public event Action<Exception>? Faulted { add { } remove { } }

    public FakeEncoder(EncoderSettings s) { Settings = s; Choice = new EncoderChoice(EncoderBackend.Nvenc, s.Codec, "fake_nvenc"); }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_cts is not null) return Task.CompletedTask;
        Starts++;
        _forceKey = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                var key = _forceKey || _i % 60 == 0;
                _forceKey = false;
                FrameEncoded?.Invoke(new EncodedFrame
                {
                    Index = _i++, Data = new byte[] { 0, 0, 0, 1, (byte)(key ? 0x65 : 0x41), 1, 2, 3 }, KeyFrame = key,
                    Codec = Settings.Codec, Width = Settings.Width, Height = Settings.Height, CaptureMs = 0, EncodedMs = 2,
                });
                try { await Task.Delay(5, token); } catch { }
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync() { _cts?.Cancel(); _cts = null; return Task.CompletedTask; }
    public async Task ReconfigureAsync(EncoderSettings s, CancellationToken ct = default) { Reconfigures++; await StopAsync(); Settings = s; await StartAsync(ct); }
    public void RequestKeyFrame() => _forceKey = true;
    public ValueTask DisposeAsync() { Disposed = true; _cts?.Cancel(); return ValueTask.CompletedTask; }
}

internal sealed class FakePipeline : IVideoPipeline
{
    public List<FakeEncoder> Created { get; } = new();
    public Task<IVideoEncoder> CreateAsync(EncoderSettings s, ISet<VideoCodec> c, Action<string> f, CancellationToken ct)
    {
        var e = new FakeEncoder(s);
        Created.Add(e);
        return Task.FromResult<IVideoEncoder>(e);
    }
}

internal sealed class CapturingPrompt : IPairingPrompt
{
    public TaskCompletionSource<string> Pin { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Shown;
    public void ShowPin(string deviceId, string pin) { Shown++; Pin.TrySetResult(pin); }
    public void Clear() { }
}

/// <summary>Minimal protocol client mirroring the Android app's state machine.</summary>
internal sealed class TestClient
{
    public readonly ITransport T;
    public readonly MessageInbox Inbox;
    public TestClient(ITransport t) { T = t; Inbox = new MessageInbox(t); }
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    public async Task<(string Token, bool Paired)> HandshakeAsync(string deviceId, string? token, Func<Task<string>> pin)
    {
        T.SendJson(MessageType.Hello, new Hello { DeviceId = deviceId, AppVersion = "test", ProtocolVersion = 1, Pairing = token is null });
        await Inbox.ExpectAsync(MessageType.Hello, Wait);
        T.SendJson(MessageType.Auth, new Auth { DeviceId = deviceId, Token = token });
        var auth = ProtocolJson.Parse<Auth>(await Inbox.ExpectAsync(MessageType.Auth, Wait));
        if (auth.Ok == true && (auth.DeviceToken ?? auth.Token) is { } t)
        {
            await Inbox.ExpectAsync(MessageType.HostInfo, Wait);
            return (t, true);
        }
        Assert.NotNull(auth.Nonce);
        T.SendJson(MessageType.Auth, new Auth { DeviceId = deviceId, PinProof = PairingCrypto.PinProof(await pin(), auth.Nonce!, deviceId) });
        var final = ProtocolJson.Parse<Auth>(await Inbox.ExpectAsync(MessageType.Auth, Wait));
        if (final.Ok != true) throw new PairingException(final.Reason ?? "unknown");
        await Inbox.ExpectAsync(MessageType.HostInfo, Wait);
        return (final.DeviceToken!, false);
    }

    public async Task<StreamConfig> NegotiateAsync(StreamConfig? proposal = null)
    {
        T.SendJson(MessageType.ClientInfo, new ClientInfo
        {
            Model = "Pixel 8", AndroidSdk = 34, Decoders = new() { "h264", "hevc" },
            Screen = new ScreenInfo { Width = 2400, Height = 1080, RefreshHz = 120 },
            Features = new FeatureInfo { VirtualGamepad = true, MicPassthrough = true },
        });
        T.SendJson(MessageType.StreamConfig, proposal ?? Config.QualityPresets.Get(Config.QualityMode.Balanced));
        var cfg = ProtocolJson.Parse<StreamConfig>(await Inbox.ExpectAsync(MessageType.StreamConfig, Wait));
        var ctl = ProtocolJson.Parse<Control>(await Inbox.ExpectAsync(MessageType.Control, Wait));
        Assert.Equal("start", ctl.Action);
        return cfg;
    }

    /// <summary>Answers pings like the real client, collects frames of interest.</summary>
    public async Task<Frame> PumpUntilAsync(Func<Frame, bool> match, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? Wait);
        while (true)
        {
            var f = await Inbox.NextAsync(cts.Token);
            if (f.Type == MessageType.Ping)
            {
                var p = ProtocolJson.Parse<Ping>(f);
                T.SendJson(MessageType.Pong, new Pong { T0 = p.T0, Seq = p.Seq });
            }
            if (match(f)) return f;
        }
    }
}

public class SessionIntegrationTests
{
    private static HostInfo SampleHost() => new()
    {
        HostName = "TEST-PC", Encoders = new() { "h264_nvenc", "hevc_nvenc" }, MaxBitrateKbps = 120_000,
        Audio = new AudioInfo { SampleRates = new() { 48000 }, Codecs = new() { "opus" } },
        Usb = new UsbInfo { Interface = "loopback", ThroughputKbps = 400_000 },
    };

    private sealed record Rig(HostSession Host, TestClient Client, Task<SessionResult> Run, FakePipeline Video, CapturingPrompt Prompt, LoopbackTransport HostSide);

    private static Rig Start(ITokenStore tokens, WarmEncoderPool? warm = null, FakePipeline? video = null,
                             TimeSpan? keepalive = null, InputDispatcher? input = null, bool adaptive = true)
    {
        var (h, c) = LoopbackTransport.CreatePair();
        video ??= new FakePipeline();
        var prompt = new CapturingPrompt();
        var host = new HostSession(h,
            new HostSessionOptions { HostInfo = SampleHost(), KeepaliveInterval = keepalive ?? TimeSpan.FromSeconds(1), AdaptiveQuality = adaptive },
            new HostSessionDeps { Tokens = tokens, Video = video, Pairing = prompt, Warm = warm, Input = input });
        return new Rig(host, new TestClient(c), host.RunAsync(), video, prompt, h);
    }

    [Fact]
    public async Task FullFlow_PairNegotiateStreamInputStatsDisconnect()
    {
        var sinks = new NullSinks();
        var rig = Start(new InMemoryTokenStore(), input: new InputDispatcher(sinks, sinks, sinks));

        var (token, paired) = await rig.Client.HandshakeAsync("phone-1", null, () => rig.Prompt.Pin.Task);
        Assert.False(paired);
        Assert.Equal(64, token.Length);

        var cfg = await rig.Client.NegotiateAsync();
        Assert.Equal("hevc", cfg.Codec);
        Assert.True(cfg.Width <= 2400 && cfg.Height <= 1080);

        // First video frame delivered must be a keyframe (decoder can start immediately).
        var vf = VideoFrameCodec.Unpack((await rig.Client.PumpUntilAsync(f => f.Type == MessageType.VideoFrame)).Payload);
        Assert.Equal(1, vf.FrameType);
        Assert.Equal(VideoCodec.Hevc, vf.Codec);

        // Gamepad input is applied and acknowledged.
        rig.Client.T.SendJson(MessageType.InputEvent, new InputEvent
        {
            Id = "in-1", Seq = 1, Kind = "gamepad",
            Data = JsonSerializer.SerializeToElement(new { deviceId = 0, axes = new { lx = 0.8 }, buttons = new { a = true } }),
        });
        var ack = ProtocolJson.Parse<InputAck>(await rig.Client.PumpUntilAsync(f => f.Type == MessageType.InputAck));
        Assert.Equal("in-1", ack.Id);
        Assert.True(ack.Ok);
        Assert.Equal(1, sinks.PadSubmits);

        // Host publishes its own stats.
        await rig.Client.PumpUntilAsync(f => f.Type == MessageType.Stats);

        rig.Client.T.SendJson(MessageType.Disconnect, new Disconnect { Reason = "user", Reconnect = false });
        var result = await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("user", result.EndReason);
        Assert.False(result.Resumable);
        Assert.True(rig.Video.Created[0].Disposed);
        Assert.Equal(1, sinks.Releases); // input released on teardown
    }

    [Fact]
    public async Task Reconnect_WithStoredToken_SkipsPin()
    {
        var tokens = new InMemoryTokenStore();
        var first = Start(tokens);
        var (token, _) = await first.Client.HandshakeAsync("phone-1", null, () => first.Prompt.Pin.Task);
        await first.Client.NegotiateAsync();
        first.Client.T.SendJson(MessageType.Disconnect, new Disconnect { Reason = "user" });
        await first.Run.WaitAsync(TimeSpan.FromSeconds(5));

        var second = Start(tokens);
        var (token2, paired) = await second.Client.HandshakeAsync("phone-1", token, () => throw new Xunit.Sdk.XunitException("PIN must not be requested"));
        Assert.True(paired);
        Assert.Equal(token, token2);
        Assert.Equal(0, second.Prompt.Shown);
        second.Client.T.Dispose();
        await second.Run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WrongPin_IsRejected()
    {
        var tokens = new InMemoryTokenStore();
        var rig = Start(tokens);
        var ex = await Assert.ThrowsAsync<PairingException>(() => rig.Client.HandshakeAsync("phone-1", null, async () =>
        {
            var real = await rig.Prompt.Pin.Task;
            return real == "000000" ? "111111" : "000000";
        }));
        Assert.Equal("bad-pin", ex.Code);
        var result = await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("bad-pin", result.EndReason);
        Assert.Empty(tokens.List());
    }

    [Fact]
    public async Task StolenTokenFromAnotherDevice_IsRejected()
    {
        var tokens = new InMemoryTokenStore();
        var token = tokens.Issue("phone-1", "Pixel");
        var rig = Start(tokens);
        rig.Client.T.SendJson(MessageType.Hello, new Hello { DeviceId = "evil", ProtocolVersion = 1 });
        await rig.Client.Inbox.ExpectAsync(MessageType.Hello, TimeSpan.FromSeconds(5));
        rig.Client.T.SendJson(MessageType.Auth, new Auth { DeviceId = "evil", Token = token });
        var auth = ProtocolJson.Parse<Auth>(await rig.Client.Inbox.ExpectAsync(MessageType.Auth, TimeSpan.FromSeconds(5)));
        Assert.NotEqual(true, auth.Ok);
        Assert.NotNull(auth.Nonce); // falls back to PIN pairing
        rig.Client.T.Dispose();
        await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CablePull_ParksEncoder_AndQuickReconnectReusesIt()
    {
        var tokens = new InMemoryTokenStore();
        var warm = new WarmEncoderPool(TimeSpan.FromSeconds(5));
        var video = new FakePipeline();

        var first = Start(tokens, warm, video);
        var (token, _) = await first.Client.HandshakeAsync("phone-1", null, () => first.Prompt.Pin.Task);
        await first.Client.NegotiateAsync();
        await first.Client.PumpUntilAsync(f => f.Type == MessageType.VideoFrame);

        first.Client.T.Dispose(); // yank the cable
        var r1 = await first.Run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r1.Resumable);
        Assert.Equal(1, warm.Count);
        Assert.False(video.Created[0].Disposed);

        var second = Start(tokens, warm, video);
        await second.Client.HandshakeAsync("phone-1", token, () => throw new Xunit.Sdk.XunitException("no PIN"));
        await second.Client.NegotiateAsync();
        var vf = VideoFrameCodec.Unpack((await second.Client.PumpUntilAsync(f => f.Type == MessageType.VideoFrame)).Payload);
        Assert.Equal(1, vf.FrameType);           // resumes on a fresh keyframe
        Assert.Single(video.Created);            // no new encoder was initialised
        second.Client.T.Dispose();
        await second.Run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task UnansweredPings_DeclareLinkDead()
    {
        var rig = Start(new InMemoryTokenStore(), keepalive: TimeSpan.FromMilliseconds(100));
        await rig.Client.HandshakeAsync("phone-1", null, () => rig.Prompt.Pin.Task);
        await rig.Client.NegotiateAsync();
        // Client goes silent (frozen app): never answer PINGs.
        var result = await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("transport-closed", result.EndReason);
        Assert.True(result.Resumable);
    }

    [Fact]
    public async Task BadClientStats_TriggerAdaptiveQualityChange()
    {
        var rig = Start(new InMemoryTokenStore());
        await rig.Client.HandshakeAsync("phone-1", null, () => rig.Prompt.Pin.Task);
        var cfg = await rig.Client.NegotiateAsync();

        // Throughput well below the current bitrate forces an immediate clamp.
        rig.Client.T.SendJson(MessageType.Stats, new Stats
        {
            Side = "client", Fps = 60, E2eMs = 25, UsbThroughputKbps = 20_000, Battery = new BatteryInfo { TempC = 30 },
        });
        var ctl = ProtocolJson.Parse<Control>(await rig.Client.PumpUntilAsync(f =>
            f.Type == MessageType.Control && ProtocolJson.Parse<Control>(f).Action == "quality"));
        Assert.Equal(12_000, ctl.Quality!.BitrateKbps);
        Assert.True(ctl.Quality.BitrateKbps < cfg.BitrateKbps);

        for (int i = 0; i < 50 && rig.Video.Created[0].Reconfigures == 0; i++) await Task.Delay(20);
        Assert.Equal(1, rig.Video.Created[0].Reconfigures);
        rig.Client.T.Dispose();
        await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PauseResume_StopsAndRestartsEncoder()
    {
        var rig = Start(new InMemoryTokenStore());
        await rig.Client.HandshakeAsync("phone-1", null, () => rig.Prompt.Pin.Task);
        await rig.Client.NegotiateAsync();
        await rig.Client.PumpUntilAsync(f => f.Type == MessageType.VideoFrame);

        rig.Client.T.SendJson(MessageType.Control, new Control { Action = "pause" });
        for (int i = 0; i < 50 && rig.Host.State != SessionState.Paused; i++) await Task.Delay(20);
        Assert.Equal(SessionState.Paused, rig.Host.State);

        rig.Client.T.SendJson(MessageType.Control, new Control { Action = "resume" });
        for (int i = 0; i < 50 && rig.Host.State != SessionState.Streaming; i++) await Task.Delay(20);
        Assert.Equal(SessionState.Streaming, rig.Host.State);
        Assert.Equal(2, rig.Video.Created[0].Starts);
        rig.Client.T.Dispose();
        await rig.Run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class NullSinks : IGamepadSink, IPointerSink, IKeyboardSink
    {
        public int PadSubmits, Releases;
        public bool Available => true;
        public void Submit(int id, GamepadAxes a, GamepadButtons b) => PadSubmits++;
        public void Release(int id) => Releases++;
        public void MoveAbsolute(double x, double y) { }
        public void MoveRelative(int dx, int dy) { }
        public void Button(int b, bool d) { }
        public void Wheel(double d) { }
        public void Key(ushort vk, bool d) { }
        public void Dispose() { }
    }
}
