# Architecture

This page is for contributors. For the byte-level wire format see [protocol/spec.md](../protocol/spec.md).

## Design goals

1. **Latency over everything.** Every stage is push-based with no intermediate buffering.
   When something falls behind, we drop to the next keyframe instead of queueing.
2. **Honest scope.** The PC renders; the phone displays and sends input. No GPU/RAM "sharing".
3. **Zero-config.** USB-debugging authorization is the only manual step. Tunnel, encoder,
   codec, resolution and bitrate are all chosen automatically.
4. **Recover, don't crash.** Cable pulls, app backgrounding, codec failures and permission changes
   are normal events with defined behaviour.

## Process model

```mermaid
flowchart LR
    subgraph Host["UsbPcGpuBridge.exe (one process)"]
        UI["Avalonia UI thread<br/>MainViewModel"]
        BS["BridgeService"]
        DM["DeviceMonitor loop<br/>(2 s adb poll)"]
        SRV["TcpBridgeServer accept loop"]
        HS["HostSession<br/>receive loop + send lock"]
        VS["VideoStreamer task"]
        AS["Audio task (WASAPI → Opus)"]
        UI <--> BS
        BS --> DM & SRV
        SRV --> HS
        HS --> VS & AS
    end
    FF["ffmpeg.exe child process<br/>ddagrab → h264/hevc/av1_nvenc|amf|qsv"]
    ADB["adb.exe child processes"]
    VS -->|"stdout: Annex-B"| VS
    VS --- FF
    DM --- ADB
```

- **One session at a time.** A new authenticated client replaces the old one. That is the usual
  case after a reconnect, when the old socket hasn't timed out yet.
- **FFmpeg as a child process.** It gives zero-copy `ddagrab` (D3D11) capture into vendor encoders
  with mature, well-tested low-latency presets, without maintaining three native SDK bindings.
  The cost is that reconfiguration means a process restart (~150–400 ms). The `WarmEncoderPool` and
  async restarts hide most of that, and the client keeps showing the last frame.
- **Encoder output** is parsed as an Annex-B elementary stream: split on start codes, grouped into
  access units by AUD, and keyframes detected from NAL types. SPS/PPS/VPS are repeated in-band on
  every IDR (`dump_extra`), so a client can start decoding from any keyframe.

## Host modules (`host/src`)

| Project | Responsibility | Key types |
|---|---|---|
| Host.Protocol | Framing, message records, binary video/audio headers, JSON options | `Frame`, `FrameDecoder`, `VideoFrameCodec`, `ProtocolJson` |
| Host.Transport | TCP server (loopback or USB-interface bind), adb wrapper, tether beacon, in-memory loopback for tests | `TcpBridgeServer`, `AdbClient`, `TetherBeacon`, `LoopbackTransport` |
| Host.Config | Settings (+ env overrides + bundled tool resolution), quality presets, per-game profiles | `HostSettings`, `QualityPresets`, `ProfileStore` |
| Host.Diagnostics | Adaptive-quality controller, reconnect policy | `AdaptiveQualityController` |
| Host.Encoding | Encoder probe (`ffmpeg -encoders`), vendor/codec fallback, ffmpeg arguments, bitstream parsers | `EncoderFactory`, `FfmpegArgs`, `BitstreamParsers` |
| Host.Streaming | Frame fragmentation (>1 MiB), video send loop, WASAPI loopback + Opus, mic sink | `VideoStreamer`, `VideoFragmenter` |
| Host.Input | Input parsing, dead zones/curves, stale-drop, ViGEm and SendInput sinks | `InputDispatcher`, `InputMath`, `KeyMap` |
| Host.Core | Orchestration: device monitor, session state machine, negotiation, pairing/tokens, games, logging | `BridgeService`, `HostSession`, `StreamNegotiator`, `TokenStore` |
| Host.UI | Tray icon, onboarding, library, devices, settings | `MainViewModel` |

Dependencies point downward only (UI → Core → the rest → Protocol). Everything below Host.UI is
free of Avalonia, and everything except the ViGEm/SendInput/WASAPI sinks runs on any OS, which is
why the test suite builds on Linux CI agents too.

## Android modules (`android/app/src/main/java/io/github/usbpcgpubridge`)

| Package | Responsibility |
|---|---|
| `protocol/` | Frame codec, `@Serializable` messages, video/audio headers, `PairingCrypto` (HMAC) |
| `transport/` | Socket connection, host locator (loopback first, then tether beacon on USB interfaces) |
| `session/` | `ClientSession` (one connection: handshake, negotiate, stream), `SessionController` (reconnect loop, pause/resume), `StatsTracker`, `ReconnectPolicy` |
| `media/` | `VideoDecoder` (MediaCodec async, low-latency, immediate render), `AudioPlayer` (Opus/PCM → AudioTrack, ≤80 ms buffer), `MicCapture` |
| `input/` | `InputEncoder`, virtual pad model + layout, physical gamepads, gyro/battery sensors |
| `data/` | Room (`GameProfile`, layouts), DataStore (`AppSettings`), `SecureStore` (Keystore-backed) |
| `ui/` | Compose screens, theme, overlay, `BridgeViewModel` |

`BridgeApp` holds a hand-written `AppContainer` (no DI framework), which also acts as the
`SessionEnvironment`. It supplies the session with sinks (decoder, audio), identity and settings.
The session layer has no Android UI dependencies and is unit-tested on the plain JVM.

## Session state machines

```mermaid
stateDiagram-v2
    direction LR
    state "Host: HostSession" as H {
        [*] --> Handshake
        Handshake --> AwaitingPin: unknown device
        AwaitingPin --> Handshake: pinProof ok
        Handshake --> Negotiating: token ok
        Negotiating --> Streaming: CONTROL start
        Streaming --> Paused: pause
        Paused --> Streaming: resume (IDR)
        Streaming --> Ended: DISCONNECT / timeout
        Paused --> Ended
    }
```

```mermaid
stateDiagram-v2
    direction LR
    state "Phone: SessionController" as C {
        [*] --> Idle
        Idle --> Connecting: Connect
        Connecting --> Pairing: AUTH ok=false
        Pairing --> Negotiating: PIN accepted
        Connecting --> Negotiating: token accepted
        Negotiating --> Streaming
        Streaming --> Paused: app backgrounded
        Paused --> Streaming: foreground
        Streaming --> Reconnecting: SessionEnd.Lost
        Reconnecting --> Connecting: backoff elapsed
        Reconnecting --> Failed: 20 attempts
        Connecting --> Failed: Rejected (bad-pin, protocol-version…)
    }
```

`SessionEnd` is a sealed result:
- `Clean`: the user disconnected, so stop.
- `Lost(reason)`: retry with backoff.
- `Rejected(reason)`: stop and show `failureText(reason)`.

## Data flow details

### Video path
```
ffmpeg stdout ─► AnnexB splitter ─► access units ─► VideoFragmenter (≤1 MiB parts)
   ─► send lock ─► socket ─► FrameDecoder ─► reassembly (drop incomplete on index jump)
   ─► MediaCodec input buffer (BUFFER_FLAG_KEY_FRAME on IDR) ─► releaseOutputBuffer(render=true)
```
- If the socket write queue is congested, the streamer drops frames until the next IDR and asks the
  encoder for one. This avoids a "slow-motion catch-up" after a USB hiccup.
- The client never waits on PTS: `render = true` as soon as a buffer is decoded.
- If the decoder throws or stalls for more than 500 ms, the client flushes or rebuilds it and sends
  `ERROR{decoder-reset}`, which makes the host force an IDR.

### Input path
- Touch, mouse and gyro *moves* are **continuous**. They carry a sequence number, and anything
  older than the newest one already applied is dropped (`DroppedStale` metric).
- Presses, releases, button edges and gamepad states are **discrete** and never dropped. Gamepad and
  key events are acknowledged with `INPUT_ACK` so the client can measure input RTT.
- Pads: `deviceId 0` is the on-screen controller and 1–4 are physical controllers. Each maps to its
  own virtual Xbox 360 pad, at most 4. Gyro aim is added to the right stick of the pad that was
  used most recently.
- On disconnect the host calls `ReleaseAll()`: mouse buttons, keys and all virtual pads.

### Adaptive quality

The host-side `AdaptiveQualityController` consumes client `STATS` (1 Hz) and works from the safest
action to the most aggressive:

1. **Thermal.** If battery temperature is ≥ 46 °C, drop to 30 fps and step resolution down. Recover
   once it falls below 40 °C.
2. **Link cap.** Keep the bitrate at or below 60 % of measured USB throughput.
3. **Congestion.** If e2e latency is above 40 ms or loss above 1.5 % for 5 consecutive samples,
   cut 4 Mb/s; at the floor, step resolution down.
4. **Headroom.** If e2e is under 22 ms with no loss for 5 samples, add 2 Mb/s; at the preset's cap,
   step resolution up.

There is a 1 s cooldown between changes. Bitrate stays within 4–120 Mb/s, and resolution moves along
a 480p → 2160p ladder, never above the preset or the phone panel. Changes are pushed as a new
`STREAM_CONFIG`. The same algorithm lives in `tools/src/adaptiveQuality.ts` with identical test
expectations.

## Testing strategy

| Layer | Where | What |
|---|---|---|
| Reference | `tools/test` (node:test) | Framing, fragmentation, pairing vector, negotiation, adaptive controller, reconnect, adb parsing, end-to-end loopback session |
| Host unit | `host/tests/Host.Protocol.Tests` | Frame codec edge cases (partial reads, max size, bad magic), video/audio headers, Annex-B splitting |
| Host integration | `host/tests/Host.Core.Tests` | Full `HostSession` over `LoopbackTransport` with fake encoder: pairing, token reuse, throttling, negotiation, pause/resume IDR, decoder-reset, launch validation, input release on disconnect |
| Android unit | `android/app/src/test` (JUnit, JVM) | Wire format vs spec, HMAC vector, fragment reassembly, stats/loss math, reconnect policy, `SessionController` against a fake host, virtual pad geometry/dead zones |
| Manual | [development.md](development.md#manual-test-matrix) | Real GPU × phone matrix |

The pairing vector `pinProof("123456","abcd","phone-1")` is asserted in all three implementations.
