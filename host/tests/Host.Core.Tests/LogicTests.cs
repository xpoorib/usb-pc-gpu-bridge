using System.Text.Json;
using UsbPcGpuBridge.Config;
using UsbPcGpuBridge.Core.Devices;
using UsbPcGpuBridge.Core.Games;
using UsbPcGpuBridge.Core.Security;
using UsbPcGpuBridge.Core.Session;
using UsbPcGpuBridge.Diagnostics;
using UsbPcGpuBridge.Input;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport.Adb;

namespace UsbPcGpuBridge.Core.Tests;

public class AdaptiveQualityTests
{
    private static Stats Sample(double e2e = 20, double loss = 0, double usb = 400_000, double temp = 30)
        => new() { E2eMs = e2e, PacketLossPct = loss, UsbThroughputKbps = usb, Battery = new BatteryInfo { TempC = temp } };

    private static Func<long> Clock(long step = 1500) { long t = 0; return () => t += step; }

    [Fact]
    public void ClampsToThroughputCeiling()
    {
        var c = new AdaptiveQualityController(QualityPresets.Get(QualityMode.Quality), now: Clock());
        var (cfg, changed, why) = c.Update(Sample(usb: 50_000));
        Assert.True(changed);
        Assert.Equal("throughput-clamp", why);
        Assert.Equal(30_000, cfg.BitrateKbps);
    }

    [Fact]
    public void ThermalCriticalDropsFpsAndResolution()
    {
        var c = new AdaptiveQualityController(QualityPresets.Get(QualityMode.Balanced), now: Clock());
        var (cfg, _, why) = c.Update(Sample(temp: 47));
        Assert.Equal("thermal-critical", why);
        Assert.Equal(30, cfg.Fps);
        Assert.Equal(1600, cfg.Width);
        Assert.Equal(21_000, cfg.BitrateKbps);
    }

    [Fact]
    public void SustainedBadLatencyStepsBitrateDown()
    {
        var c = new AdaptiveQualityController(QualityPresets.Get(QualityMode.Balanced), now: Clock());
        (StreamConfig cfg, bool changed, string? why) r = default;
        for (int i = 0; i < 5; i++) r = c.Update(Sample(e2e: 80));
        Assert.True(r.changed);
        Assert.Equal("latency-loss", r.why);
        Assert.Equal(26_000, r.cfg.BitrateKbps);
    }

    [Fact]
    public void HeadroomStepsBitrateUp()
    {
        var start = QualityPresets.Get(QualityMode.Performance);
        var c = new AdaptiveQualityController(start, now: Clock());
        (StreamConfig cfg, bool changed, string? why) r = default;
        for (int i = 0; i < 5; i++) r = c.Update(Sample(e2e: 10));
        Assert.Equal("headroom", r.why);
        Assert.Equal(14_000, r.cfg.BitrateKbps);
    }

    [Fact]
    public void DoesNotMutateCallersConfig()
    {
        var start = QualityPresets.Get(QualityMode.Quality);
        var c = new AdaptiveQualityController(start, now: Clock());
        c.Update(Sample(usb: 10_000));
        Assert.Equal(60_000, start.BitrateKbps);
    }
}

public class ReconnectTests
{
    [Fact]
    public void BackoffDoublesAndCaps()
    {
        var p = new ReconnectPolicy(jitter: () => 1.0);
        var delays = new List<int>();
        for (int i = 0; i < 8; i++) { p.OnAttempt(); delays.Add(p.NextDelay()!.Value); }
        Assert.Equal(new[] { 250, 500, 1000, 2000, 4000, 8000, 8000, 8000 }, delays);
    }

    [Fact]
    public void ExhaustsAfterMaxAttempts()
    {
        var p = new ReconnectPolicy(new ReconnectOptions { MaxAttempts = 3 }, () => 0.5);
        for (int i = 0; i < 3; i++) p.OnAttempt();
        Assert.Null(p.OnFailure(0));
        Assert.Equal(ReconnectPhase.Exhausted, p.Phase);
    }

    [Fact]
    public void SessionWarmWindow()
    {
        var p = new ReconnectPolicy();
        p.OnFailure(1000);
        Assert.True(p.IsSessionWarm(8000));
        Assert.False(p.IsSessionWarm(9001));
    }
}

public class ProfileTests
{
    [Fact]
    public void PresetProfileIsValid()
    {
        var p = ProfileFactory.Make(new ProfileSpec
        {
            Id = "cs2", Name = "Counter-Strike 2", QualityMode = QualityMode.Performance,
            Launch = new LaunchConfig { Type = LaunchType.Steam, Target = "730" },
        });
        Assert.Empty(ProfileValidation.Validate(p));
        Assert.Equal("h264", p.Config.Codec);
    }

    [Fact]
    public void ValidationCatchesBadValues()
    {
        var p = ProfileFactory.Make(new ProfileSpec
        {
            Id = "x", Name = "x", Launch = new LaunchConfig { Type = LaunchType.Exe, Target = "" },
            Overrides = c => c with { Fps = 500, Codec = "vp9", Width = 1281 },
        });
        var fields = ProfileValidation.Validate(p).Select(e => e.Field).ToList();
        Assert.Contains("config.fps", fields);
        Assert.Contains("config.codec", fields);
        Assert.Contains("config.size", fields);
        Assert.Contains("launch.target", fields);
    }

    [Fact]
    public void ProfileStoreRoundTrips()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var store = new ProfileStore(dir);
        var p = ProfileFactory.Make(new ProfileSpec { Id = "a", Name = "A", Launch = new LaunchConfig { Type = LaunchType.Steam, Target = "1" } });
        store.Upsert(p);
        var loaded = new ProfileStore(dir).Get("a");
        Assert.NotNull(loaded);
        Assert.Equal(p.Config, loaded!.Config);
        Assert.Equal(LaunchType.Steam, loaded.Launch.Type);
    }

    [Fact]
    public void HostSettingsHonourEnvironment()
    {
        var s = HostSettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
            new Dictionary<string, string?> { ["BRIDGE_PORT"] = "20000", ["BRIDGE_FFMPEG_PATH"] = @"C:\ff\ffmpeg.exe" });
        Assert.Equal(20000, s.Port);
        Assert.Equal(@"C:\ff\ffmpeg.exe", s.FfmpegPath);
    }

    [Fact]
    public void BundledToolsPreferredOnlyWhenNotUserConfigured()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var bundled = Path.Combine(dir, "adb.exe");
        File.WriteAllText(bundled, "");
        var custom = Path.Combine(dir, "my-adb.exe");
        File.WriteAllText(custom, "");

        Assert.Equal(bundled, HostSettings.ResolveTool("adb", bundled, "adb"));          // default → bundled
        Assert.Equal(custom, HostSettings.ResolveTool(custom, bundled, "adb"));          // user choice kept
        Assert.Equal(bundled, HostSettings.ResolveTool(Path.Combine(dir, "gone.exe"), bundled, "adb")); // stale path
        Assert.Equal("adb", HostSettings.ResolveTool("adb", Path.Combine(dir, "none.exe"), "adb"));     // fall back to PATH
    }
}

public class SecurityTests
{
    [Fact]
    public void PinProofMatchesTypeScriptReference()
    {
        // Exact output of tools/src/session.ts pinProof("123456", "abcd", "phone-1") — guarantees wire compatibility.
        Assert.Equal("35d5f1ee38fb41707817a98d3c7c2cae3ed0242b84e97cce665e6e5760242ebf", PairingCrypto.PinProof("123456", "abcd", "phone-1"));
        Assert.NotEqual(PairingCrypto.PinProof("123456", "abcd", "phone-1"), PairingCrypto.PinProof("123457", "abcd", "phone-1"));
    }

    [Fact]
    public void PinIsSixDigits()
    {
        for (int i = 0; i < 50; i++) Assert.Matches("^[0-9]{6}$", PairingCrypto.GeneratePin());
    }

    [Fact]
    public void FileTokenStoreNeverPersistsRawToken()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "devices.dat");
        var store = new FileTokenStore(path, new NoopProtector());
        var token = store.Issue("phone-1", "Pixel");
        Assert.DoesNotContain(token, File.ReadAllText(path));
        Assert.NotNull(new FileTokenStore(path, new NoopProtector()).Validate("phone-1", token));
        Assert.Null(store.Validate("phone-2", token)); // token is bound to its device
        Assert.True(store.Revoke("phone-1"));
        Assert.Null(store.Validate("phone-1", token));
    }

    [Fact]
    public void ThrottleLocksOutAfterRepeatedFailures()
    {
        var now = DateTimeOffset.UnixEpoch;
        var t = new PairingThrottle(3, TimeSpan.FromMinutes(10), () => now);
        for (int i = 0; i < 3; i++) { Assert.True(t.TryBegin("d")); t.Failed("d"); }
        Assert.False(t.TryBegin("d"));
        now += TimeSpan.FromMinutes(11);
        Assert.True(t.TryBegin("d"));
    }
}

public class NegotiatorTests
{
    private static HostInfo Host(params string[] encoders) => new()
    {
        Encoders = encoders.ToList(), MaxBitrateKbps = 120_000,
        Audio = new AudioInfo { Codecs = new() { "opus" } }, Usb = new UsbInfo { ThroughputKbps = 100_000 },
    };

    private static ClientInfo Phone(int w = 2400, int h = 1080, int hz = 120, params string[] dec) => new()
    {
        Screen = new ScreenInfo { Width = w, Height = h, RefreshHz = hz }, Decoders = dec.ToList(),
    };

    [Fact]
    public void ClampsResolutionToPanelAndBitrateToUsb()
    {
        var cfg = StreamNegotiator.Decide(Phone(1600, 720, 60, "h264", "hevc"), QualityPresets.Get(QualityMode.Quality), Host("hevc_nvenc", "h264_nvenc"));
        Assert.True(cfg.Width <= 1600 && cfg.Height <= 720);
        Assert.Equal(0, cfg.Width % 2);
        Assert.Equal(60_000, cfg.BitrateKbps); // 60% of 100 Mbps
        Assert.Equal("hevc", cfg.Codec);
    }

    [Fact]
    public void FallsBackToCommonCodec()
    {
        var cfg = StreamNegotiator.Decide(Phone(dec: new[] { "h264" }), QualityPresets.Get(QualityMode.Quality) with { Codec = "av1" }, Host("av1_nvenc", "h264_nvenc"));
        Assert.Equal("h264", cfg.Codec);
        Assert.False(cfg.TenBit);
    }

    [Fact]
    public void PortraitSwapsAxes()
    {
        var cfg = StreamNegotiator.Decide(Phone(), QualityPresets.Get(QualityMode.Performance) with { Orientation = "portrait" }, Host("h264_nvenc"));
        Assert.True(cfg.Height > cfg.Width);
    }
}

public class InputTests
{
    private static InputEvent Ev(string kind, object data, int seq = 1)
        => new() { Id = Guid.NewGuid().ToString(), Kind = kind, Seq = seq, Data = JsonSerializer.SerializeToElement(data) };

    [Fact]
    public void RadialDeadZoneRescales()
    {
        Assert.Equal((0.0, 0.0), InputMath.RadialDeadZone(0.05, 0.05, 0.12));
        var (x, _) = InputMath.RadialDeadZone(1, 0, 0.12);
        Assert.Equal(1.0, x, 6);
        var (hx, _) = InputMath.RadialDeadZone(0.56, 0, 0.12);
        Assert.Equal(0.5, hx, 6);
    }

    [Fact]
    public void ParsesGamepadAndClampsAxes()
    {
        var g = Assert.IsType<GamepadInput>(InputParser.Parse(Ev("gamepad", new
        {
            deviceId = 0, axes = new { lx = 2.0, ly = -0.5, rx = 0, ry = 0, lt = 1.5, rt = 0 },
            buttons = new { a = true, start = true, b = false },
        })));
        Assert.Equal(1.0, g.Axes.Lx);
        Assert.Equal(1.0, g.Axes.Lt);
        Assert.Equal(GamepadButtons.A | GamepadButtons.Start, g.Buttons);
    }

    [Fact]
    public void MalformedInputIsIgnoredNotThrown()
    {
        Assert.Null(InputParser.Parse(Ev("touch", "not-an-object")));
        Assert.Null(InputParser.Parse(Ev("teleport", new { })));
    }

    [Fact]
    public void KeyMapCoversCommonKeys()
    {
        Assert.Equal((ushort)0x41, KeyMap.ToVirtualKey(29));  // A
        Assert.Equal((ushort)0x20, KeyMap.ToVirtualKey(62));  // space
        Assert.Equal((ushort)0x26, KeyMap.ToVirtualKey(19));  // up
        Assert.Equal((ushort)0x70, KeyMap.ToVirtualKey(131)); // F1
        Assert.Null(KeyMap.ToVirtualKey(9999));
    }

    private sealed class RecordingSinks : IGamepadSink, IPointerSink, IKeyboardSink
    {
        public List<string> Log { get; } = new();
        public bool Available => true;
        public void Submit(int id, GamepadAxes a, GamepadButtons b) => Log.Add(FormattableString.Invariant($"pad {a.Lx:0.00} {b}"));
        public void Release(int id) => Log.Add($"release {id}");
        public void MoveAbsolute(double x, double y) => Log.Add(FormattableString.Invariant($"abs {x:0.00},{y:0.00}"));
        public void MoveRelative(int dx, int dy) => Log.Add($"rel {dx},{dy}");
        public void Button(int b, bool d) => Log.Add($"btn {b} {d}");
        public void Wheel(double d) => Log.Add(FormattableString.Invariant($"wheel {d}"));
        public void Key(ushort vk, bool d) => Log.Add($"key {vk} {d}");
        public void Dispose() { }
    }

    private sealed class PadIdSink : IGamepadSink
    {
        public List<(int Id, double Lx, double Rx)> Submits { get; } = new();
        public List<int> Released { get; } = new();
        public bool Available => true;
        public void Submit(int id, GamepadAxes a, GamepadButtons b) => Submits.Add((id, a.Lx, a.Rx));
        public void Release(int id) => Released.Add(id);
        public void Dispose() { }
    }

    private static object Pad(int id, double lx) => new
    {
        deviceId = id, axes = new { lx, ly = 0, rx = 0, ry = 0, lt = 0, rt = 0 }, buttons = new { a = false },
    };

    [Fact]
    public void GamepadsKeepSeparateStateAndGyroFollowsActivePad()
    {
        var pads = new PadIdSink();
        var d = new InputDispatcher(pads, null, null);
        d.Options.GyroAim = true;
        d.Dispatch(Ev("gamepad", Pad(0, 0.9), 1));   // on-screen pad
        d.Dispatch(Ev("gamepad", Pad(1, -0.9), 2));  // physical pad becomes active
        d.Dispatch(Ev("gyro", new { ax = 0, ay = 0, az = 0, gx = 0, gy = -1.0, gz = 0 }, 3));

        var gyro = pads.Submits[^1];
        Assert.Equal(1, gyro.Id);                    // mixed into the active pad, no phantom pad 0 write
        Assert.Equal(pads.Submits[1].Lx, gyro.Lx);  // pad 1's own stick, not pad 0's
        Assert.True(gyro.Lx < 0);
        Assert.True(gyro.Rx > 0);

        d.ReleaseAll();
        Assert.Equal(new[] { 0, 1 }, pads.Released.OrderBy(x => x));
    }

    [Fact]
    public void AtMostFourVirtualPads()
    {
        var pads = new PadIdSink();
        var d = new InputDispatcher(pads, null, null);
        for (int i = 0; i < 5; i++) d.Dispatch(Ev("gamepad", Pad(i, 0.5), i + 1));
        Assert.Equal(InputDispatcher.MaxPads, pads.Submits.Select(s => s.Id).Distinct().Count());
        Assert.DoesNotContain(pads.Submits, s => s.Id == 4);
    }

    [Fact]
    public void TouchTapBecomesClickAndStaleMovesAreDropped()
    {
        var s = new RecordingSinks();
        var d = new InputDispatcher(s, s, s);
        d.Dispatch(Ev("touch", new { pointerId = 0, x = 0.5, y = 0.5, action = "down", pressure = 1 }, 1));
        d.Dispatch(Ev("touch", new { pointerId = 0, x = 0.6, y = 0.5, action = "move" }, 3));
        Assert.False(d.Dispatch(Ev("touch", new { pointerId = 0, x = 0.55, y = 0.5, action = "move" }, 2))); // stale
        d.Dispatch(Ev("touch", new { pointerId = 0, x = 0.6, y = 0.5, action = "up" }, 4));
        Assert.Equal(new[] { "abs 0.50,0.50", "btn 0 True", "abs 0.60,0.50", "abs 0.60,0.50", "btn 0 False" }, s.Log);
        Assert.Equal(1, d.DroppedStale);
    }

    [Fact]
    public void ReleaseAllUnsticksKeysAndPads()
    {
        var s = new RecordingSinks();
        var d = new InputDispatcher(s, s, s);
        d.Dispatch(Ev("key", new { keyCode = 29, down = true }));
        d.Dispatch(Ev("gamepad", new { deviceId = 3, axes = new { lx = 0.0 }, buttons = new { a = true } }));
        s.Log.Clear();
        d.ReleaseAll();
        Assert.Contains("release 3", s.Log);
        Assert.Contains("key 65 False", s.Log);
    }
}

public class DiscoveryTests
{
    [Fact]
    public void CustomGamesRoundTripThroughProfiles()
    {
        var exe = Path.Combine(Path.GetTempPath(), "My Game", "game.exe");
        var p = CustomGames.CreateProfile(exe, null, 1000);
        Assert.StartsWith(CustomGames.Prefix, p.GameId);
        Assert.Equal(p.GameId, CustomGames.IdFor(exe));                // stable → re-adding updates in place
        Assert.Equal("game", p.Name);
        Assert.Equal(LaunchType.Exe, p.Launch.Type);

        var steam = new InstalledGame("steam:730", "CS2", "steam", "730", null);
        var notCustom = new StreamProfile { Id = "x", GameId = "steam:730", Launch = new LaunchConfig { Type = LaunchType.Exe, Target = "c:\\x.exe" } };
        var lib = CustomGames.FromProfiles(new[] { p, notCustom, p }, new[] { steam }).ToList();
        var g = Assert.Single(lib);                                    // dupes and non-custom ids skipped
        Assert.True(g.IsCustom);
        Assert.Equal(Path.GetFullPath(exe), g.Target);

        Assert.Throws<ArgumentException>(() => CustomGames.CreateProfile("notes.txt", null, 0));
    }

    [Fact]
    public void LogcatCollectsOnlyClientTags()
    {
        var cmd = new AdbClient("adb").LogcatCommand("SER1", 50);
        Assert.Equal(new[] { "adb", "-s", "SER1", "logcat", "-d", "-t", "50", "-s" }, cmd.Take(8));
        Assert.Contains("VideoDecoder:V", cmd);
        Assert.Equal(AdbClient.ClientLogTags.Length, cmd.Length - 8);
    }

    [Fact]
    public void SteamManifestParsing()
    {
        const string vdf = "\"libraryfolders\"\n{\n \"0\"\n {\n  \"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n }\n \"1\"\n {\n  \"path\"\t\t\"D:\\\\SteamLibrary\"\n }\n}";
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, SteamLibrary.LibraryPaths(vdf));

        const string acf = "\"AppState\"\n{\n \"appid\"\t\t\"730\"\n \"name\"\t\t\"Counter-Strike 2\"\n \"installdir\"\t\t\"Counter-Strike Global Offensive\"\n}";
        var g = SteamLibrary.ParseManifest(acf, @"D:\SteamLibrary");
        Assert.Equal("steam:730", g!.Id);
        Assert.Equal("Counter-Strike 2", g.Name);
        Assert.Null(SteamLibrary.ParseManifest("\"appid\" \"228980\" \"name\" \"Steamworks Common Redistributables\"", "x"));
    }

    [Fact]
    public void SteamLaunchUsesUriAndRejectsInjection()
    {
        var psi = GameLauncher.BuildStartInfo(new LaunchConfig { Type = LaunchType.Steam, Target = "730" });
        Assert.Equal("steam://rungameid/730", psi.FileName);
        Assert.Throws<ArgumentException>(() => GameLauncher.BuildStartInfo(new LaunchConfig { Type = LaunchType.Steam, Target = "730 & calc" }));
    }

    private sealed class FakeRunner : ICommandRunner
    {
        public Queue<(int, string)> Devices { get; } = new();
        public int ReverseExit { get; set; }
        public int TetherExit { get; set; } = 1;
        public List<string> Calls { get; } = new();
        public Task<(int ExitCode, string Output)> RunAsync(string[] c, CancellationToken ct)
        {
            Calls.Add(string.Join(' ', c.Skip(1)));
            if (c.Contains("devices")) return Task.FromResult(Devices.Count > 1 ? Devices.Dequeue() : Devices.Peek());
            if (c.Contains("reverse")) return Task.FromResult((ReverseExit, ""));
            if (c.Contains("svc")) return Task.FromResult((TetherExit, ""));
            return Task.FromResult((0, ""));
        }
    }

    [Fact]
    public async Task MonitorWalksSetupStagesAndFallsBackToTether()
    {
        var run = new FakeRunner { ReverseExit = 1, TetherExit = 0 };
        run.Devices.Enqueue((0, "List of devices attached\n"));
        run.Devices.Enqueue((0, "List of devices attached\nABC123\tunauthorized usb:1-1\n"));
        run.Devices.Enqueue((0, "List of devices attached\nABC123\tdevice usb:1-1 model:Pixel_8\n"));
        var m = new DeviceMonitor(new AdbClient("adb"), run, 19090);
        var stages = new List<DeviceSetupStage>();
        m.Changed += s => stages.Add(s.Stage);

        await m.PollOnceAsync(); // no device (initial state, no event)
        await m.PollOnceAsync(); // unauthorized
        await m.PollOnceAsync(); // authorized → reverse fails → tether ok

        Assert.Equal(new[] { DeviceSetupStage.Unauthorized, DeviceSetupStage.Connecting, DeviceSetupStage.Ready }, stages);
        Assert.Equal(Transport.TunnelMode.UsbTether, m.Current.Tunnel);
        Assert.Contains(run.Calls, c => c.Contains("reverse tcp:19090 tcp:19090"));
    }
}
