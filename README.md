# USB PC GPU Bridge

**Play your PC games on your Android phone over a USB cable.** The PC runs the game and its GPU
renders and hardware-encodes the picture (NVENC / AMD AMF / Intel Quick Sync). The video and audio
stream over the cable to the phone, which decodes them in hardware and sends touch, controller,
keyboard, mouse and gyro input back. Typical end-to-end latency is 15–30 ms at 1080p60.

> **What this is not:** it does **not** give an Android emulator on your phone access to your PC's GPU
> or RAM. That isn't possible over USB. This project does *remote rendering*, the same model as
> Steam Link, Moonlight or Sunshine. It is wired, needs no Wi-Fi, and is set up automatically over ADB.

[![CI](https://github.com/xpoorib/usb-pc-gpu-bridge/actions/workflows/ci.yml/badge.svg)](https://github.com/xpoorib/usb-pc-gpu-bridge/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

---

## Contents
- [Features](#features)
- [How it works](#how-it-works)
- [Quick start](#quick-start)
- [Architecture](#architecture)
- [Repository layout](#repository-layout)
- [Building from source](#building-from-source)
- [Configuration](#configuration)
- [Security & privacy](#security--privacy)
- [Troubleshooting](#troubleshooting)
- [Status & roadmap](#status--roadmap)
- [Contributing](#contributing) · [License](#license)

## Features

| | Windows host (tray app) | Android client |
|---|---|---|
| **Connection** | ADB device discovery, guided USB-debugging setup, automatic `adb reverse` tunnel, USB-tethering (RNDIS) fallback with interface-scoped beacon | Finds the PC over the cable automatically; auto-reconnect with exponential backoff |
| **Video** | Zero-copy desktop capture (`ddagrab`/D3D11) → NVENC / AMF / QSV, software fallback; H.264, HEVC, AV1 | Hardware MediaCodec in low-latency mode, straight to a `SurfaceView` |
| **Quality** | Adaptive resolution / fps / bitrate / codec driven by client latency, loss, USB throughput and phone temperature | Performance / Balanced / Quality presets; matches the phone's resolution |
| **Audio** | WASAPI loopback → Opus 48 kHz, 10 ms frames; mic passthrough to a virtual audio cable | Low-latency `AudioTrack`; mic capture with echo cancellation |
| **Input** | Virtual Xbox 360 pads (ViGEmBus), `SendInput` mouse/keyboard; stale-event dropping | Customisable on-screen controller with dead zones, physical Bluetooth/USB gamepads, keyboard, touch or trackpad mouse, gyro aiming |
| **Games** | Steam + emulator library discovery, custom `.exe` titles, per-game launch profiles | One-tap launch from the phone, per-game profiles (quality, controller, gyro, dead zone) |
| **Monitoring** | Live stats, health, readable error explanations, diagnostics export | Overlay showing FPS, encode/decode time, bitrate, loss, USB throughput, battery temperature and e2e latency; troubleshooting checks |
| **UX** | Avalonia system-tray app, onboarding, dark UI | Material 3 Compose, dark-first, phone/tablet/foldable layouts, TalkBack labels |

## How it works

```mermaid
flowchart LR
    subgraph PC["Windows PC"]
        G["Game / emulator"] --> DXGI["Desktop Duplication<br/>(ddagrab, D3D11)"]
        DXGI --> ENC["GPU encoder<br/>NVENC · AMF · QSV"]
        WAS["WASAPI loopback"] --> OPUS["Opus encoder"]
        ENC --> SRV["Bridge server<br/>BRG1 framing"]
        OPUS --> SRV
        SRV --> INJ["Input injection<br/>ViGEm · SendInput"]
    end
    subgraph USB["USB cable"]
        T["adb reverse tunnel<br/>or RNDIS tether"]
    end
    subgraph Phone["Android phone"]
        CS["Client session"] --> DEC["MediaCodec<br/>HW decoder"] --> SV["SurfaceView"]
        CS --> AT["AudioTrack"]
        IN["Touch · gamepad · gyro · keys"] --> CS
    end
    SRV <-->|"video/audio ⟶<br/>⟵ input/stats"| T <--> CS
```

1. **Tunnel.** When a phone with USB debugging is plugged in, the PC app runs
   `adb reverse tcp:19090 tcp:19090`. The phone then reaches the PC at `127.0.0.1:19090`. Nothing
   listens on Wi-Fi or LAN. If ADB isn't available but USB tethering is on, the PC listens only on the
   USB network interface and announces itself with a UDP beacon on that interface. The phone accepts
   the beacon only from a USB interface on the same subnet.
2. **Pair once.** On first connect the PC shows a 6-digit PIN and you type it on the phone. The phone
   proves it knows the PIN with an HMAC challenge. The PIN never crosses the wire. The phone then
   receives a device token, stored in the Android Keystore; the PC stores its copy with DPAPI.
3. **Negotiate.** The phone reports its screen, refresh rate and hardware decoders. The PC picks a
   codec and encoder it can run (vendor-native HW → other HW → software; AV1 → HEVC → H.264) and
   caps the bitrate to the link.
4. **Stream.** Each frame is a self-describing binary message. The first frame is always an IDR, and
   SPS/PPS are repeated on every IDR so the phone can recover instantly. Input flows back on the same
   socket.
5. **Adapt.** Once a second the phone reports fps, decode time, loss, RTT, USB throughput and battery
   temperature. The PC steps quality down quickly and back up slowly.

The full wire format is in **[protocol/spec.md](protocol/spec.md)**.

## Quick start

**You need:** Windows 10/11 (64-bit) with a GPU from roughly 2014 or later, an Android 8.0+ phone,
and a USB data cable (USB 3 recommended for 1440p).

1. **PC:** download `UsbPcGpuBridge-<version>-win-x64.zip` from
   [Releases](https://github.com/xpoorib/usb-pc-gpu-bridge/releases), extract it and run
   `UsbPcGpuBridge.exe`. FFmpeg and adb are bundled.
   - For controller support, install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases).
   - For mic passthrough, install a virtual cable such as [VB-CABLE](https://vb-audio.com/Cable/).
2. **Phone:** enable *Developer options* (tap *Build number* 7×) and turn on *USB debugging*.
3. Plug in the cable and accept *Allow USB debugging* on the phone.
4. In the PC app's *Setup* tab click **Install / update phone app**, or install the APK from Releases yourself.
5. Open **USB PC GPU Bridge** on the phone, tap **Connect over USB**, and enter the PIN shown on the PC.
6. Pick a game from the library, or **PC Desktop**, and play. Add other programs with **Add game…** in the PC app's Library tab.

A step-by-step guide, including the tethering fallback for phones without USB debugging, is in [docs/setup.md](docs/setup.md).

## Architecture

### Components

```mermaid
flowchart TB
    subgraph host["host/ — C# .NET 8"]
        UI["Host.UI<br/>Avalonia tray app, MVVM"] --> Core
        subgraph Core["Host.Core"]
            BS["BridgeService<br/>orchestrator"] --> HS["HostSession<br/>handshake · negotiate · stream"]
            BS --> DM["DeviceMonitor<br/>ADB + tunnel setup"]
            BS --> GL["Games<br/>Steam/emulator discovery, launcher"]
            HS --> SEC["Security<br/>PIN HMAC, DPAPI tokens, throttle"]
            HS --> NEG["StreamNegotiator · WarmEncoderPool"]
        end
        Core --> TR["Host.Transport<br/>TCP server, adb client, tether beacon"]
        Core --> EN["Host.Encoding<br/>encoder probe, ffmpeg args, Annex-B parser"]
        Core --> ST["Host.Streaming<br/>fragmenter, video sender, WASAPI/Opus, mic sink"]
        Core --> IN["Host.Input<br/>parser, dead zones, ViGEm, SendInput"]
        Core --> DG["Host.Diagnostics<br/>adaptive quality, reconnect policy"]
        Core --> CF["Host.Config<br/>settings, per-game profiles"]
        TR & EN & ST & IN & DG & CF --> PR["Host.Protocol<br/>frames, messages, codecs"]
    end
    subgraph android["android/ — Kotlin + Compose"]
        AUI["ui/<br/>screens, theme, controller overlay"] --> VM["BridgeViewModel"]
        VM --> SC["session/SessionController<br/>reconnect loop"]
        SC --> CSN["session/ClientSession"]
        CSN --> ATR["transport/<br/>socket, host locator"]
        CSN --> MED["media/<br/>MediaCodec video, Opus audio, mic"]
        VM --> INP["input/<br/>virtual pad, physical pads, gyro"]
        VM --> DAT["data/<br/>Room profiles, DataStore, Keystore"]
        CSN & ATR --> APR["protocol/<br/>wire, messages, pairing crypto"]
    end
    subgraph tools["tools/ — TypeScript"]
        REF["Reference implementation + tests<br/>(protocol, negotiation, adaptive, reconnect)"]
    end
    PR -. "same wire format, shared test vectors" .- APR
    APR -. .- REF
```

### Session lifecycle

```mermaid
sequenceDiagram
    autonumber
    participant P as Phone
    participant H as PC host
    P->>H: HELLO
    H->>P: HELLO
    P->>H: AUTH {deviceId, token?}
    alt known device
        H->>P: AUTH {ok, deviceToken}
    else first pairing
        H->>P: AUTH {ok:false, nonce}  (PIN shown on PC only)
        P->>H: AUTH {pinProof = HMAC(deviceId, pin‖nonce)}
        H->>P: AUTH {ok, deviceToken}
    end
    H->>P: HOST_INFO {gpu, encoders, games}
    P->>H: CLIENT_INFO {screen, decoders, sensors}
    P->>H: STREAM_CONFIG (proposal)
    H->>P: STREAM_CONFIG (decided)
    H->>P: CONTROL start
    loop every frame
        H-->>P: VIDEO_FRAME (IDR first) / AUDIO_FRAME
    end
    loop continuous
        P-->>H: INPUT_EVENT
        P->>H: STATS (1 Hz)
        H->>P: STREAM_CONFIG (adaptive change)
    end
    Note over P,H: Cable pulled → phone retries 250 ms → 8 s,<br/>host keeps the encoder warm for 8 s
```

### Adaptive quality

```mermaid
flowchart LR
    S["Client STATS<br/>e2e, loss, USB kbps, temp"] --> C{Controller}
    C -->|"temp ≥ 46 °C"| T["30 fps, step down resolution"]
    C -->|"bitrate > 60% of USB throughput"| B["Clamp bitrate"]
    C -->|"e2e > 40 ms or loss > 1.5%<br/>for 5 samples"| D["−4 Mb/s, then lower resolution"]
    C -->|"e2e < 22 ms, no loss<br/>for 5 samples"| U["+2 Mb/s, then raise resolution"]
    T & B & D & U --> R["Re-encode (1 s cooldown)<br/>→ STREAM_CONFIG to phone"]
```

### Latency budget (1080p60, USB 3, mid-range GPU and phone)

| Stage | Typical |
|---|---|
| Capture (ddagrab, zero-copy) | 1–2 ms |
| Encode (NVENC p1 / AMF ultra-low-latency / QSV low-power) | 2–5 ms |
| USB transfer (30 Mb/s on a 280+ Mb/s link) | < 1 ms |
| Decode (MediaCodec low-latency) | 4–10 ms |
| Display (half a refresh on average) | ~8 ms |
| **Total** | **~15–25 ms** |

Design choices that keep latency down:
- CBR with roughly one frame of VBV and no B-frames.
- A capture → encode → send pipeline with no buffering; a congested queue is flushed and resynced at
  the next IDR rather than drained.
- Every decoded frame is rendered immediately instead of being scheduled by PTS.
- Encoder restarts run off the receive loop.

More detail is in [docs/architecture.md](docs/architecture.md).

### Resilience

| Event | Behaviour |
|---|---|
| Cable unplugged / adb restarts | Phone shows *Reconnecting* and backs off 250 ms → 8 s. The host keeps the encoder warm for 8 s, so a replug resumes in under a second. |
| App backgrounded / screen locked | Phone sends `pause`, so the host stops encoding. On return it sends `resume` and the host sends an immediate IDR. Gyro and mic are released. |
| Decoder error / falling behind | Phone flushes, rebuilds MediaCodec if needed, and asks for an IDR (`decoder-reset`). |
| Encoder fails / unsupported codec | Host walks the fallback chain (HW → other HW → software, AV1 → HEVC → H.264) and re-sends `STREAM_CONFIG`. |
| Mic permission revoked | Mic capture stops cleanly and the toggle switches off. |
| Pairing revoked on PC | Phone is asked for a new PIN. |
| Disconnect | Host releases every held key, button and virtual pad so nothing stays stuck. |

## Repository layout

```
protocol/spec.md        Wire protocol v1 (authoritative)
tools/                  TypeScript reference implementation + tests (runs anywhere with Node 22)
host/                   Windows host — C# / .NET 8 / Avalonia
  src/Host.*            Protocol, Transport, Config, Diagnostics, Encoding, Streaming, Input, Core, UI
  tests/                xUnit: framing, codecs, loopback sessions, negotiation, adaptive, input, security
android/                Android client — Kotlin / Jetpack Compose / Material 3
  app/src/main/java/io/github/usbpcgpubridge/
    protocol/ transport/ session/ media/ input/ data/ ui/
  app/src/test/         JUnit: wire format, HMAC vector, reassembly, reconnect, stats, virtual pad
docs/                   Setup, architecture, troubleshooting, development guides
.github/workflows/      CI (lint/build/test on all three) and tag-driven releases
```

## Building from source

| Part | Requirements | Commands |
|---|---|---|
| Protocol reference | Node 22 | `cd tools && npm ci && npm test` |
| Windows host | .NET 8 SDK (Windows for capture/encode; the libraries and tests also build on Linux/macOS) | `dotnet test host/UsbPcGpuBridge.sln`<br/>`dotnet run --project host/src/Host.UI` |
| Android client | JDK 17, Android SDK 34, Gradle 8.9 | `cd android && gradle ktlintCheck lintDebug testDebugUnitTest assembleDebug` |

Notes:
- **Android:** no Gradle wrapper JAR is committed. Open `android/` in Android Studio (Koala or newer),
  or run `gradle wrapper --gradle-version 8.9` once to generate `./gradlew`. CI pins Gradle 8.9.
- **Host at runtime:** the host needs `ffmpeg` and `adb` on `PATH`, or bundled next to the exe as the
  release zip does. See [docs/development.md](docs/development.md) for release signing, versioning
  and the protocol-change checklist.

## Configuration

Host settings live in `%LOCALAPPDATA%\UsbPcGpuBridge\settings.json` and are editable in the app.
Per-game profiles are stored in `profiles.json` alongside it. Environment variables override the file:

| Variable | Purpose | Default |
|---|---|---|
| `BRIDGE_PORT` | TCP port (on loopback / the USB interface only) | `19090` |
| `BRIDGE_ADB_PATH` | adb executable | bundled → `PATH` |
| `BRIDGE_FFMPEG_PATH` | ffmpeg executable | bundled → `PATH` |
| `BRIDGE_MIC_DEVICE` | Output device for phone-mic passthrough | `CABLE Input` |
| `BRIDGE_CRASH_ENDPOINT` | Opt-in crash-report endpoint | unset, so nothing is uploaded |

Android settings (quality preset, adaptive mode, codec, orientation, overlay, touch mode, haptics,
mic, theme) are in the app's **Settings** tab. Long-press a game in the library to open its profile.

## Security & privacy

- **No accounts and no credentials.** Pairing is a 6-digit PIN shown on the PC, proven with
  HMAC-SHA256 and never transmitted. Five wrong PINs lock pairing for 10 minutes.
- **Secrets at rest.** On the PC, device tokens are stored with Windows DPAPI (current user) and
  only hashes are compared. On the phone, the token and device id live in
  EncryptedSharedPreferences backed by an Android Keystore AES-256 key, and are excluded from cloud
  backup and device transfer.
- **Network exposure.** The server binds to `127.0.0.1` (for the ADB tunnel) or to the USB
  tethering interface. It never binds to Wi-Fi or LAN.
- **Launching games.** The phone can only launch titles the PC advertised. Launch targets are
  validated against command injection.
- **Logs.** Logs are structured and redact device ids and tokens. Device ids are salted hashes.
  No PII is logged by default, and nothing is uploaded unless you opt in.

Please report vulnerabilities privately; see [SECURITY.md](SECURITY.md).

## Troubleshooting

| Symptom | Fix |
|---|---|
| Phone shows *unauthorized* | Unlock the phone and accept *Allow USB debugging*. Tick *Always allow*. |
| *Couldn't find the PC* | Use a data cable, not a charge-only one, and a rear USB port. Check that the PC app's Home tab says *USB tunnel ready*. |
| Black screen, audio works | Switch codec to H.264 in Settings, update the GPU driver, and turn off HDR on the PC display. |
| Stutter / high latency | Choose the Performance preset, keep Adaptive on, avoid USB hubs, and use USB 3. |
| Controller doesn't work in games | Install ViGEmBus and restart the PC app. |
| Phone gets hot | Lower the preset. Above 46 °C the stream drops to 30 fps automatically. |

Both apps include built-in checks. The phone has a **Help** tab with **Copy diagnostics**, and the PC app has **Export
diagnostics**. More in [docs/troubleshooting.md](docs/troubleshooting.md).

## Status & roadmap

v1 covers everything in the feature table. Planned:
- AOA2 (Android Open Accessory) transport for phones where both ADB and tethering are locked down.
  The protocol already reserves the capability flag.
- Optional ChaCha20-Poly1305 link encryption (`flags.bit0`, reserved).
- HDR10 passthrough (HEVC Main10 is already negotiated for the Quality preset).
- Multi-monitor capture picker in the phone UI.
- A visual drag-and-drop editor for controller layouts. Layouts are already data-driven and stored per profile.

## Contributing

PRs are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md). The short version:
- Keep all three implementations (TS, C#, Kotlin) in sync with `protocol/spec.md`.
- Add a test for every behaviour change.
- Run the commands in [Building from source](#building-from-source) before pushing.

## License

[MIT](LICENSE). Release bundles include third-party binaries (FFmpeg, Android Platform-Tools) under
their own licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
