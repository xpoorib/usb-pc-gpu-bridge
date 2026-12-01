using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Config;
using UsbPcGpuBridge.Core.Devices;
using UsbPcGpuBridge.Core.Games;
using UsbPcGpuBridge.Core.Security;
using UsbPcGpuBridge.Core.Session;
using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Input;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Streaming;
using UsbPcGpuBridge.Transport;
using UsbPcGpuBridge.Transport.Adb;

namespace UsbPcGpuBridge.Core;

/// <summary>IVideoPipeline backed by ffmpeg + the vendor-aware fallback chain.</summary>
public sealed class FfmpegVideoPipeline : IVideoPipeline
{
    private readonly EncoderFactory _factory;
    private readonly GpuVendor _vendor;
    public FfmpegVideoPipeline(EncoderFactory factory, GpuVendor vendor) { _factory = factory; _vendor = vendor; }

    public Task<IVideoEncoder> CreateAsync(EncoderSettings s, ISet<VideoCodec> clientCodecs, Action<string> onFallback, CancellationToken ct)
        => _factory.CreateAsync(s, _vendor, clientCodecs, (_, msg) => onFallback(msg), ct: ct);
}

public sealed record BridgeSnapshot(
    DeviceStatus Device, SessionState? Session, LiveStats? Stats, string? PendingPin, string? LastError);

/// <summary>
/// Top-level orchestrator used by the tray app: owns the TCP server, the ADB
/// device monitor, paired-device store, warm-encoder pool and the active
/// session. Exposes a single observable snapshot for the UI.
/// </summary>
public sealed class BridgeService : IAsyncDisposable, IPairingPrompt
{
    private readonly HostSettings _settings;
    private readonly ILoggerFactory _logs;
    private readonly ILogger _log;
    private readonly TcpBridgeServer _server;
    private readonly WarmEncoderPool _warm = new();
    private readonly EncoderFactory _encoders;
    private readonly CancellationTokenSource _cts = new();
    private HostSession? _session;
    private InputDispatcher? _input;
    private IGamepadSink? _gamepad;
    private HostInfo? _hostInfo;

    public DeviceMonitor Devices { get; }
    public ITokenStore Tokens { get; }
    public GameLauncher Launcher { get; }
    public ProfileStore Profiles { get; }
    public List<InstalledGame> Library { get; private set; } = new();
    public BridgeSnapshot Snapshot { get; private set; }
    public event Action<BridgeSnapshot>? Changed;
    public string? GamepadUnavailableReason { get; private set; }

    public BridgeService(HostSettings settings, ILoggerFactory? logs = null, ITokenStore? tokens = null)
    {
        _settings = settings;
        _logs = logs ?? NullLoggerFactory.Instance;
        _log = _logs.CreateLogger("Bridge");
        _server = new TcpBridgeServer(settings.Port);
        _encoders = new EncoderFactory(settings.FfmpegPath, _logs.CreateLogger("Encoder"));
        Tokens = tokens ?? FileTokenStore.CreateDefault();
        Launcher = new GameLauncher(_logs.CreateLogger("Launcher"));
        Profiles = new ProfileStore();
        Devices = new DeviceMonitor(new AdbClient(settings.AdbPath), new ProcessCommandRunner(), settings.Port, _logs.CreateLogger("Devices"))
        {
            ClientApkPath = Path.Combine(AppContext.BaseDirectory, "android", "usb-pc-gpu-bridge.apk"),
        };
        Snapshot = new BridgeSnapshot(Devices.Current, null, null, null, null);
    }

    public async Task StartAsync()
    {
        Library = await Task.Run(DiscoverLibrary);
        _hostInfo = await HostInfoProvider.BuildAsync(_encoders,
            Library.Select(ToEntry),
            usbThroughputKbps: 280_000); // conservative USB 2.0 HS effective rate; refined by client stats

        if (OperatingSystem.IsWindows())
        {
            var vigem = new ViGEmGamepadSink();
            _gamepad = vigem;
            GamepadUnavailableReason = vigem.UnavailableReason;
            var send = new SendInputSink();
            _input = new InputDispatcher(vigem, send, send, _logs.CreateLogger("Input"));
            _input.Options.StickDeadZone = _settings.StickDeadZone;
            _input.Options.TouchAsMouse = _settings.TouchAsMouse;
            _input.Options.GyroAim = _settings.GyroAim;
        }

        Devices.Changed += s =>
        {
            Update(Snapshot with { Device = s });
            if (s.Tunnel == TunnelMode.UsbTether) StartTetherListener();
        };
        Devices.Start();
        _server.OnClientConnected += t => _ = HandleClientAsync(t);
        _server.Start();
        _log.LogInformation("Bridge listening on 127.0.0.1:{Port}", _settings.Port);
    }

    private async Task HandleClientAsync(ITransport transport)
    {
        if (_session is { State: not SessionState.Ended })
        {
            // One streaming client at a time. After a cable pull the old session can linger until its
            // ping timeout (~3 s) while the phone is already reconnecting, so this is reconnect:true —
            // the client backs off and retries, and gets in as soon as the stale session ends.
            transport.SendJson(MessageType.Error, new ErrorMsg { Code = "busy", Message = "Another device is already streaming.", Recoverable = true });
            transport.SendJson(MessageType.Disconnect, new Disconnect { Reason = "busy", Reconnect = true });
            transport.Dispose();
            return;
        }
        var vendor = EncoderProbe.VendorFromName(_hostInfo!.Gpu.Name);
        var session = new HostSession(transport,
            new HostSessionOptions { HostInfo = _hostInfo, AdaptiveQuality = _settings.AdaptiveQuality },
            new HostSessionDeps
            {
                Tokens = Tokens,
                Pairing = this,
                Video = new FfmpegVideoPipeline(_encoders, vendor),
                Input = _input,
                Warm = _warm,
                AudioSourceFactory = _settings.StreamAudio && OperatingSystem.IsWindows() ? () => new WasapiLoopbackSource() : null,
                MicSink = CreateMicSink(),
                LaunchGame = async id =>
                {
                    var game = Library.FirstOrDefault(g => g.Id == id);
                    if (game is null) return false;
                    var profile = Profiles.LoadAll().FirstOrDefault(p => p.GameId == id);
                    return await LaunchAsync(game, profile);
                },
            },
            _logs.CreateLogger("Session"));
        _session = session;
        session.StateChanged += st => Update(Snapshot with { Session = st, PendingPin = st == SessionState.AwaitingPin ? Snapshot.PendingPin : null });
        session.StatsUpdated += st => Update(Snapshot with { Stats = st });
        var result = await session.RunAsync(_cts.Token);
        Update(Snapshot with
        {
            Session = SessionState.Ended, Stats = null, PendingPin = null,
            LastError = result.EndReason is "client-stop" or "host-shutdown" or "transport-closed" ? null : Explain(result.EndReason),
        });
        if (!result.Resumable) Launcher.OnStreamStopped();
    }

    private TcpBridgeServer? _tetherServer;
    private TetherBeacon? _beacon;

    /// <summary>
    /// RNDIS fallback: the phone is the DHCP server so it can't know our IP.
    /// Listen on the USB interface only and announce ourselves with a UDP
    /// beacon on that interface (never on Wi-Fi/LAN).
    /// </summary>
    private void StartTetherListener()
    {
        if (_tetherServer is not null) return;
        var ip = TetherBeacon.FindUsbInterfaceAddress();
        if (ip is null) { _log.LogWarning("USB tethering active but no RNDIS interface address found"); return; }
        _tetherServer = new TcpBridgeServer(_settings.Port, ip);
        _tetherServer.OnClientConnected += t => _ = HandleClientAsync(t);
        _tetherServer.Start();
        _beacon = new TetherBeacon(ip, _settings.Port, Environment.MachineName);
        _beacon.Start();
        _log.LogInformation("Tether listener + beacon active on USB interface");
    }

    private Action<AudioFrameHeader>? CreateMicSink()
    {
        if (!OperatingSystem.IsWindows()) return null;
        MicPassthroughSink? sink = null;
        return frame =>
        {
            try { (sink ??= new MicPassthroughSink(_settings.MicOutputDevice)).Push(frame); }
            catch (Exception ex) { _log.LogDebug(ex, "mic sink unavailable"); }
        };
    }

    public static string Explain(string reason) => reason switch
    {
        "bad-pin" => "Pairing failed: the PIN didn't match. Try again and enter the code shown on the PC.",
        "rate-limited" => "Too many wrong PINs. Pairing is locked for 10 minutes.",
        "encoder-init-failed" => "No video encoder could start. Update your GPU driver, or pick H.264 in the profile.",
        "timeout" => "The phone stopped responding during setup. Reopen the app on your phone.",
        "protocol-version" => "The phone app and PC host are different versions. Update both.",
        _ => $"Session ended ({reason}).",
    };

    // IPairingPrompt
    public void ShowPin(string deviceId, string pin) => Update(Snapshot with { PendingPin = pin });
    public void Clear() => Update(Snapshot with { PendingPin = null });

    private List<InstalledGame> DiscoverLibrary()
    {
        var games = new List<InstalledGame>();
        if (OperatingSystem.IsWindows()) games.AddRange(SteamLibrary.Discover(SteamLibrary.SteamPath()));
        games.AddRange(EmulatorCatalog.Discover());
        games.AddRange(CustomGames.FromProfiles(Profiles.LoadAll(), games));
        return games;
    }

    private static GameEntry ToEntry(InstalledGame g) => new() { Id = g.Id, Name = g.Name, Type = g.Type };

    /// <summary>Re-scans Steam/emulators/custom titles. New sessions see the updated list in HOST_INFO.</summary>
    public async Task ReloadLibraryAsync()
    {
        var games = await Task.Run(DiscoverLibrary);
        Library = games;
        // Swap the list reference (never mutate it): live sessions may be serialising HOST_INFO.
        if (_hostInfo is not null) _hostInfo.Games = games.Select(ToEntry).ToList();
        Update(Snapshot);
    }

    /// <summary>Adds (or updates) a custom .exe title and returns its library entry.</summary>
    public async Task<InstalledGame> AddCustomGameAsync(string exePath, string? displayName = null)
    {
        if (!File.Exists(exePath)) throw new FileNotFoundException("Executable not found", exePath);
        var profile = CustomGames.CreateProfile(exePath, displayName, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var existing = Profiles.Get(profile.Id);
        if (existing is not null) { profile.CreatedAt = existing.CreatedAt; profile.Config = existing.Config; profile.QualityMode = existing.QualityMode; }
        Profiles.Upsert(profile);
        await ReloadLibraryAsync();
        return Library.First(g => g.Id == profile.GameId);
    }

    public async Task RemoveCustomGameAsync(string gameId)
    {
        if (!gameId.StartsWith(CustomGames.Prefix, StringComparison.Ordinal)) return;
        Profiles.Delete(gameId);
        await ReloadLibraryAsync();
    }

    /// <summary>Launches a library title. Returns false (and surfaces the error in the UI) on failure.</summary>
    public async Task<bool> LaunchAsync(InstalledGame game, StreamProfile? profile = null)
    {
        var cfg = profile?.Launch ?? new LaunchConfig
        {
            Type = game.Type switch { "steam" => LaunchType.Steam, "emu" => LaunchType.Emu, "epic" => LaunchType.Epic, _ => LaunchType.Exe },
            Target = game.Target,
        };
        try
        {
            await Launcher.LaunchAsync(cfg);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Launch failed");
            Update(Snapshot with { LastError = $"Couldn't launch {game.Name}: {ex.Message}" });
            return false;
        }
    }

    private void Update(BridgeSnapshot s)
    {
        Snapshot = s;
        Changed?.Invoke(s);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _server.Dispose();
        _tetherServer?.Dispose();
        _beacon?.Dispose();
        await Devices.DisposeAsync();
        await _warm.DisposeAsync();
        _gamepad?.Dispose();
    }
}
