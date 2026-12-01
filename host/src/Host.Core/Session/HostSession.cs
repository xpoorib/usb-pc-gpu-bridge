using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Core.Security;
using UsbPcGpuBridge.Diagnostics;
using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Input;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Streaming;
using UsbPcGpuBridge.Transport;

namespace UsbPcGpuBridge.Core.Session;

public enum SessionState { Handshaking, AwaitingPin, Negotiating, Starting, Streaming, Paused, Ended }

/// <summary>Shows the pairing PIN on the PC (tray balloon / main window).</summary>
public interface IPairingPrompt
{
    void ShowPin(string deviceId, string pin);
    void Clear();
}

/// <summary>Creates a working encoder (with fallback) for a negotiated config.</summary>
public interface IVideoPipeline
{
    Task<IVideoEncoder> CreateAsync(EncoderSettings settings, ISet<VideoCodec> clientCodecs,
                                    Action<string> onFallback, CancellationToken ct);
}

public sealed class HostSessionOptions
{
    public required HostInfo HostInfo { get; init; }
    public string HostDeviceId { get; init; } = "host";
    public string AppVersion { get; init; } = "1.0.0";
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PairingTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan KeepaliveInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Spec §5.1: two consecutive unanswered pings ⇒ connection is dead.</summary>
    public int MaxMissedPings { get; init; } = 2;
    public TimeSpan StatsInterval { get; init; } = TimeSpan.FromSeconds(1);
    public bool AdaptiveQuality { get; init; } = true;
    public AdaptiveTuning Tuning { get; init; } = AdaptiveTuning.Default;
}

public sealed class HostSessionDeps
{
    public required ITokenStore Tokens { get; init; }
    public required IVideoPipeline Video { get; init; }
    public IPairingPrompt? Pairing { get; init; }
    public Func<IAudioSource?>? AudioSourceFactory { get; init; }
    public InputDispatcher? Input { get; init; }
    public Action<AudioFrameHeader>? MicSink { get; init; }
    public WarmEncoderPool? Warm { get; init; }
    public PairingThrottle Throttle { get; init; } = new();
    /// <summary>Launches a game advertised in HOST_INFO (phone-initiated one-click launch).</summary>
    public Func<string, Task<bool>>? LaunchGame { get; init; }
}

public sealed record LiveStats(
    double Fps, double EncodeMs, double DecodeMs, double E2eMs, double BitrateKbps,
    double PacketLossPct, double UsbThroughputKbps, double RttMs, BatteryInfo Battery,
    bool TempWarn, string Encoder, StreamConfig Config, long FramesDropped);

public sealed record SessionResult(string? DeviceId, bool PairedPreviously, string EndReason, bool Resumable);

/// <summary>
/// Host side of one client connection: handshake → pairing → negotiation →
/// streaming (video, audio, input, keepalive, adaptive quality) → teardown.
/// Transport-agnostic, so it runs identically over the USB TCP tunnel and the
/// in-memory <see cref="LoopbackTransport"/> used by integration tests.
/// </summary>
public sealed class HostSession
{
    private readonly ITransport _t;
    private readonly HostSessionOptions _o;
    private readonly HostSessionDeps _d;
    private readonly ILogger _log;
    private readonly MessageInbox _inbox;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IVideoEncoder? _encoder;
    private VideoStreamer? _video;
    private AudioStreamer? _audio;
    private AdaptiveQualityController? _adaptive;
    private Stats? _lastClientStats;
    private int _pingSeq;
    private int _pingsOutstanding;
    private double _rttMs;
    private volatile bool _reconfiguring;
    // Encoder restarts take 100-300 ms; they run off the receive loop (so input
    // is never delayed) but are serialized so pause/resume/quality can't race.
    private readonly SemaphoreSlim _encoderGate = new(1, 1);

    public SessionState State { get; private set; } = SessionState.Handshaking;
    public string? DeviceId { get; private set; }
    public StreamConfig? Config { get; private set; }
    public ClientInfo? Client { get; private set; }
    public event Action<SessionState>? StateChanged;
    public event Action<LiveStats>? StatsUpdated;

    public HostSession(ITransport transport, HostSessionOptions options, HostSessionDeps deps, ILogger? log = null)
    {
        _t = transport;
        _o = options;
        _d = deps;
        _log = log ?? NullLogger.Instance;
        _inbox = new MessageInbox(transport);
        _t.Closed += _ => _inbox.Complete();
    }

    private void SetState(SessionState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke(s);
    }

    private long NowMs => (long)_clock.Elapsed.TotalMilliseconds;

    public async Task<SessionResult> RunAsync(CancellationToken ct = default)
    {
        bool pairedPreviously = false;
        string reason = "ended";
        bool resumable = false;
        try
        {
            pairedPreviously = await HandshakeAsync(ct);
            await NegotiateAsync(ct);
            await StartStreamingAsync(ct);
            (reason, resumable) = await MainLoopAsync(ct);
        }
        catch (PeerDisconnectedException ex)
        {
            reason = ex.Info.Reason;
            resumable = ex.Info.Reconnect;
        }
        catch (TimeoutException ex)
        {
            reason = "timeout";
            _log.LogWarning("Session timeout: {Message}", ex.Message);
            TrySendError("timeout", ex.Message, recoverable: true);
        }
        catch (PairingException ex)
        {
            reason = ex.Code;
            _log.LogWarning("Pairing failed for {Device}: {Code}", Redact.Id(DeviceId), ex.Code);
        }
        catch (EncoderFailedException ex)
        {
            reason = "encoder-init-failed";
            TrySendError("encoder-init-failed", ex.Message, recoverable: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            reason = "host-shutdown";
            TrySend(MessageType.Disconnect, new Disconnect { Reason = "host-shutdown", Reconnect = false });
        }
        catch (Exception ex)
        {
            reason = "internal-error";
            _log.LogError(ex, "Session crashed");
            TrySendError("internal-error", "The host hit an unexpected error. Check the host log.", recoverable: true);
        }
        finally
        {
            _d.Pairing?.Clear();
            await TeardownAsync(resumable);
            SetState(SessionState.Ended);
        }
        _log.LogInformation("Session ended: {Reason} (resumable={Resumable})", reason, resumable);
        return new SessionResult(DeviceId, pairedPreviously, reason, resumable);
    }

    // ---------------------------------------------------------------- handshake

    private async Task<bool> HandshakeAsync(CancellationToken ct)
    {
        SetState(SessionState.Handshaking);
        var hello = ProtocolJson.Parse<Hello>(await _inbox.ExpectAsync(MessageType.Hello, _o.HandshakeTimeout, ct));
        if (hello.ProtocolVersion != ProtocolConstants.ProtocolVersion)
        {
            TrySendError("protocol-version", $"Host speaks protocol v{ProtocolConstants.ProtocolVersion}; please update the app.", false);
            throw new PeerDisconnectedException(new Disconnect { Reason = "protocol-version", Reconnect = false });
        }
        _t.SendJson(MessageType.Hello, new Hello
        {
            DeviceId = _o.HostDeviceId,
            AppVersion = _o.AppVersion,
            ProtocolVersion = ProtocolConstants.ProtocolVersion,
            Pairing = false,
            Capabilities = new Capabilities { UsbTether = true, Aoa = false },
        });

        var auth = ProtocolJson.Parse<Auth>(await _inbox.ExpectAsync(MessageType.Auth, _o.HandshakeTimeout, ct));
        if (string.IsNullOrWhiteSpace(auth.DeviceId) || auth.DeviceId.Length > 128)
            throw new PairingException("bad-device-id");
        DeviceId = auth.DeviceId;

        if (!string.IsNullOrEmpty(auth.Token) && _d.Tokens.Validate(auth.DeviceId, auth.Token) is not null)
        {
            // Known device. Echo the token (client contract: matched branch reads deviceToken).
            _t.SendJson(MessageType.Auth, new Auth { DeviceId = auth.DeviceId, Ok = true, Reason = "ok", DeviceToken = auth.Token });
            _t.SendJson(MessageType.HostInfo, _o.HostInfo);
            return true;
        }

        // Unknown device → interactive PIN pairing (PIN shown on the PC only, never sent).
        if (!_d.Throttle.TryBegin(auth.DeviceId))
        {
            _t.SendJson(MessageType.Auth, new Auth { DeviceId = auth.DeviceId, Ok = false, Reason = "rate-limited" });
            throw new PairingException("rate-limited");
        }
        SetState(SessionState.AwaitingPin);
        var pin = PairingCrypto.GeneratePin();
        var nonce = PairingCrypto.GenerateNonce();
        _d.Pairing?.ShowPin(auth.DeviceId, pin);
        _t.SendJson(MessageType.Auth, new Auth { DeviceId = auth.DeviceId, Nonce = nonce, Ok = false, Reason = "bad-token" });

        var auth2 = ProtocolJson.Parse<Auth>(await _inbox.ExpectAsync(MessageType.Auth, _o.PairingTimeout, ct));
        var expected = PairingCrypto.PinProof(pin, nonce, auth.DeviceId);
        _d.Pairing?.Clear();
        if (!PairingCrypto.FixedTimeEquals(auth2.PinProof, expected))
        {
            _d.Throttle.Failed(auth.DeviceId);
            _t.SendJson(MessageType.Auth, new Auth { DeviceId = auth.DeviceId, Ok = false, Reason = "bad-pin" });
            throw new PairingException("bad-pin");
        }
        _d.Throttle.Succeeded(auth.DeviceId);
        var token = _d.Tokens.Issue(auth.DeviceId, auth.DeviceId);
        _t.SendJson(MessageType.Auth, new Auth { DeviceId = auth.DeviceId, Ok = true, DeviceToken = token, Reason = "ok" });
        _t.SendJson(MessageType.HostInfo, _o.HostInfo);
        _log.LogInformation("Paired new device {Device}", Redact.Id(auth.DeviceId));
        return false;
    }

    // ------------------------------------------------------------- negotiation

    private async Task NegotiateAsync(CancellationToken ct)
    {
        SetState(SessionState.Negotiating);
        Client = ProtocolJson.Parse<ClientInfo>(await _inbox.ExpectAsync(MessageType.ClientInfo, _o.HandshakeTimeout, ct));
        var proposed = ProtocolJson.Parse<StreamConfig>(await _inbox.ExpectAsync(MessageType.StreamConfig, _o.HandshakeTimeout, ct));
        Config = StreamNegotiator.Decide(Client, proposed, _o.HostInfo);
        _t.SendJson(MessageType.StreamConfig, Config);
    }

    // --------------------------------------------------------------- streaming

    private async Task StartStreamingAsync(CancellationToken ct)
    {
        SetState(SessionState.Starting);
        var settings = EncoderSettings.From(Config!);
        _encoder = _d.Warm?.TryTake(DeviceId!, settings);
        if (_encoder is null)
        {
            _encoder = await _d.Video.CreateAsync(settings, StreamNegotiator.ClientCodecs(Client!),
                msg => TrySendError("encoder-fallback", msg, recoverable: true), ct);
        }
        else
        {
            _log.LogInformation("Resumed warm encoder for {Device}", Redact.Id(DeviceId));
        }

        // The encoder may have fallen back to another codec — tell the client the truth.
        var actualCodec = CodecNames.ToWire(_encoder.Choice.Codec);
        if (actualCodec != Config!.Codec)
        {
            Config = Config with { Codec = actualCodec, TenBit = actualCodec != "h264" && Config.TenBit };
            _t.SendJson(MessageType.StreamConfig, Config);
        }
        _encoder.Faulted += OnEncoderFaulted;

        _video = new VideoStreamer(_t, _log);
        _video.Attach(_encoder);
        _adaptive = _o.AdaptiveQuality ? new AdaptiveQualityController(Config, _o.Tuning, () => NowMs) : null;

        _t.SendJson(MessageType.Control, new Control { Action = "start" });
        await _encoder.StartAsync(ct);   // no-op if already running (warm)
        _encoder.RequestKeyFrame();

        if (_d.AudioSourceFactory?.Invoke() is { } src)
        {
            _audio = new AudioStreamer(_t, src, _log);
            _audio.Start();
        }
        SetState(SessionState.Streaming);
    }

    private void OnEncoderFaulted(Exception ex)
    {
        _log.LogWarning(ex, "Encoder faulted — restarting");
        TrySendError("encoder-restart", "Video encoder restarted (driver hiccup).", recoverable: true);
        _ = Task.Run(async () =>
        {
            try { if (_encoder is not null) await _encoder.ReconfigureAsync(_encoder.Settings); }
            catch (Exception e) { _log.LogError(e, "Encoder restart failed"); }
        });
    }

    private async Task<(string reason, bool resumable)> MainLoopAsync(CancellationToken ct)
    {
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var keepalive = Task.Run(() => KeepaliveLoop(loopCts.Token), loopCts.Token);
        try
        {
            await foreach (var f in _inbox.ReadAllAsync(loopCts.Token))
            {
                switch (f.Type)
                {
                    case MessageType.InputEvent:
                        var ev = ProtocolJson.Parse<InputEvent>(f);
                        var ok = _d.Input?.Dispatch(ev) ?? false;
                        if (ev.Kind is "gamepad" or "key")
                            TrySend(MessageType.InputAck, new InputAck { Id = ev.Id, Ok = ok });
                        break;
                    case MessageType.Ping:
                        var ping = ProtocolJson.Parse<Ping>(f);
                        TrySend(MessageType.Pong, new Pong { T0 = ping.T0, Seq = ping.Seq });
                        break;
                    case MessageType.Pong:
                        var pong = ProtocolJson.Parse<Pong>(f);
                        _rttMs = Math.Max(0, NowMs - pong.T0);
                        Interlocked.Exchange(ref _pingsOutstanding, 0);
                        break;
                    case MessageType.Stats:
                        OnClientStats(ProtocolJson.Parse<Stats>(f), ct);
                        break;
                    case MessageType.Control:
                        var c = ProtocolJson.Parse<Control>(f);
                        if (c.Action == "stop") return ("client-stop", false);
                        OnControl(c, ct);
                        break;
                    case MessageType.AudioFrame:
                        if (Config?.MicPassthrough == true) _d.MicSink?.Invoke(AudioFrameCodec.Unpack(f.Payload));
                        break;
                    case MessageType.Disconnect:
                        var dc = ProtocolJson.Parse<Disconnect>(f);
                        return (dc.Reason, dc.Reconnect);
                    case MessageType.Error:
                        var err = ProtocolJson.Parse<ErrorMsg>(f);
                        _log.LogWarning("Client error {Code}: {Message}", err.Code, err.Message);
                        if (err.Code is "decoder-failed" or "decoder-reset") _encoder?.RequestKeyFrame();
                        break;
                }
            }
            return ("transport-closed", true); // cable pulled / socket dropped → allow seamless resume
        }
        finally
        {
            loopCts.Cancel();
            try { await keepalive; } catch { }
        }
    }

    private async Task KeepaliveLoop(CancellationToken ct)
    {
        var lastStats = NowMs;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(_o.KeepaliveInterval, ct);
            if (Interlocked.Increment(ref _pingsOutstanding) > _o.MaxMissedPings)
            {
                _log.LogWarning("No PONG for {N} pings — declaring link dead", _o.MaxMissedPings);
                _t.Dispose(); // completes the inbox → main loop ends as transport-closed
                return;
            }
            TrySend(MessageType.Ping, new Ping { T0 = NowMs, Seq = ++_pingSeq });

            if (NowMs - lastStats >= _o.StatsInterval.TotalMilliseconds)
            {
                lastStats = NowMs;
                PublishStats();
            }
        }
    }

    private void PublishStats()
    {
        if (_video is null || Config is null) return;
        var c = _lastClientStats;
        var hostStats = new Stats
        {
            Side = "host",
            Fps = _video.Fps,
            EncodeMs = _video.EncodeMs,
            BitrateKbps = _video.BitrateKbps,
            RttMs = _rttMs,
            UsbThroughputKbps = _o.HostInfo.Usb.ThroughputKbps,
        };
        TrySend(MessageType.Stats, hostStats);
        StatsUpdated?.Invoke(new LiveStats(
            Fps: c?.Fps > 0 ? c.Fps : _video.Fps,
            EncodeMs: _video.EncodeMs,
            DecodeMs: c?.DecodeMs ?? 0,
            E2eMs: c?.E2eMs > 0 ? c.E2eMs : _video.EncodeMs + (c?.DecodeMs ?? 0) + _rttMs / 2,
            BitrateKbps: _video.BitrateKbps,
            PacketLossPct: c?.PacketLossPct ?? 0,
            UsbThroughputKbps: c?.UsbThroughputKbps > 0 ? c.UsbThroughputKbps : _o.HostInfo.Usb.ThroughputKbps,
            RttMs: _rttMs,
            Battery: c?.Battery ?? new BatteryInfo(),
            TempWarn: c?.TempWarn ?? false,
            Encoder: _encoder?.Choice.ToString() ?? "-",
            Config: Config,
            FramesDropped: _video.FramesDropped));
    }

    private void RunEncoderOp(Func<Task> op, CancellationToken ct) => _ = Task.Run(async () =>
    {
        try
        {
            await _encoderGate.WaitAsync(ct);
            try { await op(); }
            finally { _encoderGate.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.LogWarning(ex, "Encoder operation failed"); }
    }, CancellationToken.None);

    private void OnClientStats(Stats s, CancellationToken ct)
    {
        _lastClientStats = s;
        if (_adaptive is null || _encoder is null || _reconfiguring || State != SessionState.Streaming) return;
        if (s.UsbThroughputKbps <= 0) s.UsbThroughputKbps = _o.HostInfo.Usb.ThroughputKbps;
        var (cfg, changed, why) = _adaptive.Update(s);
        if (!changed) return;
        _reconfiguring = true;
        var snapshot = cfg with { };
        RunEncoderOp(() => ApplyConfigAsync(snapshot, why ?? "adaptive", ct), ct);
    }

    private async Task ApplyConfigAsync(StreamConfig cfg, string why, CancellationToken ct)
    {
        _reconfiguring = true;
        try
        {
            _log.LogInformation("Quality change ({Why}): {W}x{H}@{Fps} {Kbps}kbps", why, cfg.Width, cfg.Height, cfg.Fps, cfg.BitrateKbps);
            Config = cfg with { };
            _adaptive?.SetConfig(Config);
            TrySend(MessageType.Control, new Control { Action = "quality", Quality = Config });
            await _encoder!.ReconfigureAsync(EncoderSettings.From(Config), ct);
        }
        finally { _reconfiguring = false; }
    }

    private void OnControl(Control c, CancellationToken ct)
    {
        switch (c.Action)
        {
            case "pause": // app backgrounded / screen locked: stop encoding to save GPU + phone battery
                if (State != SessionState.Streaming) return;
                _video!.Paused = true;
                if (_audio is not null) _audio.Muted = true;
                SetState(SessionState.Paused);
                RunEncoderOp(() => _encoder!.StopAsync(), ct);
                break;
            case "resume":
                if (State != SessionState.Paused) return;
                RunEncoderOp(async () =>
                {
                    await _encoder!.StartAsync(ct);
                    _video!.Attach(_encoder); // re-arm "wait for IDR"
                    _video.Paused = false;
                    if (_audio is not null) _audio.Muted = false;
                    SetState(SessionState.Streaming);
                }, ct);
                break;
            case "launch" when !string.IsNullOrEmpty(c.GameId) && _d.LaunchGame is not null:
                var gameId = c.GameId;
                // Only titles we advertised can be launched — the phone can't run arbitrary commands.
                if (!_o.HostInfo.Games.Any(g => g.Id == gameId))
                {
                    TrySendError("unknown-game", "That game isn't in the PC's library.", recoverable: true);
                    return;
                }
                _ = Task.Run(async () =>
                {
                    if (!await _d.LaunchGame(gameId))
                        TrySendError("launch-failed", "The PC couldn't start that game.", recoverable: true);
                });
                break;
            case "quality" when c.Quality is not null:
                // User picked a preset on the phone: re-run negotiation rules for safety.
                _reconfiguring = true;
                var decided = StreamNegotiator.Decide(Client!, c.Quality, _o.HostInfo);
                RunEncoderOp(() => ApplyConfigAsync(decided, "user", ct), ct);
                break;
        }
    }

    // ---------------------------------------------------------------- teardown

    private async Task TeardownAsync(bool resumable)
    {
        try { await _encoderGate.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        _d.Input?.ReleaseAll();
        if (_audio is not null) { try { _audio.Stop(); _audio.Dispose(); } catch { } }
        if (_video is not null) await _video.DisposeAsync();
        if (_encoder is not null)
        {
            _encoder.Faulted -= OnEncoderFaulted;
            if (resumable && _d.Warm is not null && DeviceId is not null)
                _d.Warm.Park(DeviceId, _encoder);
            else
                await _encoder.DisposeAsync();
        }
        try { _t.Dispose(); } catch { }
    }

    private void TrySend<T>(MessageType type, T msg)
    {
        try { if (_t.Connected) _t.SendJson(type, msg); }
        catch (Exception ex) { _log.LogDebug(ex, "send {Type} failed", type); }
    }

    private void TrySendError(string code, string message, bool recoverable)
        => TrySend(MessageType.Error, new ErrorMsg { Code = code, Message = message, Recoverable = recoverable });
}

public sealed class PairingException : Exception
{
    public string Code { get; }
    public PairingException(string code) : base($"pairing failed: {code}") { Code = code; }
}
