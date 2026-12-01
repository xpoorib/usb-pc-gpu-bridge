# USB PC GPU Bridge — Wire Protocol Specification

**Version:** 1.0 (protocol magic `BRG1`)
**Status:** Stable for v1.0

This document defines the transport, framing, message types, and payload
schemas used between the **Windows host** (game/encoder side) and the
**Android client** (decoder/input side). It is intentionally language-agnostic;
the C#, Kotlin, and TypeScript implementations MUST interoperate.

---

## 1. Topology

```
┌──────────────────────────┐                USB (tether / accessory)
│   Windows Host (PC)      │  ◀─────────────── cable ───────────────▶  ┌──────────────────────────┐
│  - Runs the game/emulator│                                            │  Android Client (phone)  │
│  - GPU renders + encodes │   TCP tunnel (single logical connection)  │  - Decodes + displays    │
│  - Sends video/audio     │  ◀──── frames ────┐  ┌──── input ────▶    │  - Captures touch/ctrl   │
│  - Injects input         │                   │  │                     │  - Sends input back      │
└──────────────────────────┘                   │  │                     └──────────────────────────┘
```

### 1.1 Establishing the USB tunnel
The host exposes a single TCP server. Two discovery/transport modes are
supported, selected automatically:

| Mode | How it works | When |
|------|--------------|------|
| **ADB reverse** | Host runs server on `127.0.0.1:<port>`. Client issues `adb reverse tcp:<port> tcp:<port>` (or host does, if ADB server on PC). Android connects to `127.0.0.1:<port>`. | Default when ADB is available and USB debugging is on. |
| **USB tethering (RNDIS)** | Host enables USB tethering, receives an IP on the RNDIS interface (commonly `192.168.42.129` or `192.168.43.1`). Android connects to that IP on `<port>`. | Fallback when ADB is blocked but tethering works. |
| **Accessory (AOA2)** | Android enters accessory mode; host talks over the accessory bulk endpoints. | Future/optional; tunnel still exposes a TCP-like stream. |

The connection is **single-stream, full-duplex** over one socket: video/audio
flow host→client, input/stats flow client→host. Control and PING/PONG are
bidirectional.

### 1.2 Authentication / pairing
1. Client sends `HELLO` (`pairing=true` if it has no stored token); host
   answers with its own `HELLO`.
2. Client sends `AUTH` with `deviceId` and its stored `token` (if any).
3. **Known device:** if the token matches, host replies `AUTH{ok:true,
   deviceToken}` followed by `HOST_INFO`. Done.
4. **Unknown/revoked device:** host replies `AUTH{ok:false, reason:"bad-token",
   nonce}` and shows a fresh 6-digit PIN **on the PC screen only** — the PIN is
   never sent over the link.
5. The user types the PIN on the phone. Client sends
   `AUTH{pinProof = hex(HMAC-SHA256(key = deviceId, msg = pin || nonce))}`.
6. Host verifies in constant time. On success: `AUTH{ok:true, deviceToken}`
   (random 32 bytes, hex) then `HOST_INFO`; the client persists the token in
   Keystore-backed storage. On failure: `AUTH{ok:false, reason:"bad-pin"}` and
   the connection closes. After 5 failures a device is locked out for 10 min
   (`reason:"rate-limited"`).
7. Tokens can be revoked from the host UI; a revoked device gets step 4 again.

Cross-implementation test vector:
`pinProof("123456", nonce "abcd", deviceId "phone-1") =
35d5f1ee38fb41707817a98d3c7c2cae3ed0242b84e97cce665e6e5760242ebf`.

No user credentials are ever transmitted. The PIN is only used for the initial
pairing handshake and is never stored.

---

## 2. Framing

Every message on the socket is framed identically:

```
 0               1               2               3
 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                     Magic = "BRG1" (0x42 0x52 0x47 0x31)      |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| Version (1)   |   Flags       |   MessageType (1)            |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                     Payload Length (uint32, BE)              |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                       Payload (Length bytes)                 |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
```

- **Magic**: 4 bytes, ASCII `BRG1`.
- **Version**: 1 byte, currently `0x01`.
- **Flags**: 1 byte. `bit0` = encrypted — reserved for a future
  ChaCha20-Poly1305 layer; v1 implementations MUST send 0 (see §6). Remaining
  bits reserved (MUST be 0).
- **MessageType**: 1 byte (see §3).
- **Payload Length**: 4-byte big-endian unsigned integer. Max `16 MiB`.
  Receivers MUST reject larger frames to bound memory.
- **Payload**: JSON (UTF-8) for control messages; binary for media messages.
  JSON objects are defined in §4.

### 2.1 Streaming fragmentation
A single encoded video frame may exceed a comfortable datagram size but is
still sent as **one** `VIDEO_FRAME` message. If a frame is larger than
`payloadMax = 1 MiB`, the sender MAY split it across multiple `VIDEO_FRAME`
messages sharing the same `frameIndex`, setting `flags.fragmented` on all but
the last and `flags.lastFragment` on the final one. The receiver reassembles.

---

## 3. Message types

| Value | Name | Direction | Payload |
|------:|------|-----------|---------|
| 1 | `HELLO` | C→H | JSON `Hello` |
| 2 | `AUTH` | C→H, H→C | JSON `Auth` |
| 3 | `HOST_INFO` | H→C | JSON `HostInfo` |
| 4 | `CLIENT_INFO` | C→H | JSON `ClientInfo` |
| 5 | `STREAM_CONFIG` | H→C, C→H | JSON `StreamConfig` |
| 6 | `CONTROL` | both | JSON `Control` |
| 7 | `VIDEO_FRAME` | H→C | binary `VideoFrame` |
| 8 | `AUDIO_FRAME` | H→C | binary `AudioFrame` |
| 9 | `INPUT_EVENT` | C→H | JSON `InputEvent` |
| 10 | `INPUT_ACK` | H→C | JSON `InputAck` |
| 11 | `PING` | both | JSON `Ping` |
| 12 | `PONG` | both | JSON `Pong` |
| 13 | `STATS` | both | JSON `Stats` |
| 14 | `ERROR` | both | JSON `ErrorMsg` |
| 15 | `DISCONNECT` | both | JSON `Disconnect` |

---

## 4. Payload schemas

All JSON fields are `camelCase`. Unknown fields MUST be ignored. Required
fields are marked.

### 4.1 `Hello` (HELLO)
```json
{
  "deviceId": "android-xxxxxxxx",   // required, stable per-device id
  "appVersion": "1.0.0",           // required
  "protocolVersion": 1,            // required
  "pairing": false,                // true if no stored token
  "capabilities": { "usbTether": true, "aoa": false }
}
```

### 4.2 `Auth` (AUTH)
```json
{
  "deviceId": "android-xxxxxxxx",  // required
  "token": "hex...",               // stored device token, or empty on first pair
  "pinProof": "hex-hmac...",       // HMAC-SHA256(pin||nonce, deviceId); first pair only
  "nonce": "hex...",               // server-provided challenge (pairing only)
  "ok": true,                      // host→client result
  "deviceToken": "hex...",         // host→client on success (persist)
  "reason": "ok"                   // host→client: ok|bad-pin|bad-token|revoked
}
```

### 4.3 `HostInfo` (HOST_INFO)
```json
{
  "hostName": "GAMING-PC",
  "gpu": { "vendor": "nvidia", "name": "RTX 4070", "encoders": ["nvenc","hevc","av1"] },
  "encoders": ["nvenc","amf","qsv","ffmpeg-sw"],
  "audio": { "sampleRates": [48000], "codecs": ["opus","aac"] },
  "maxBitrateKbps": 120000,
  "games": [ { "id":"steam:730", "name":"Counter-Strike 2", "type":"steam",
               "defaultProfile": { "width":1920,"height":1080,"fps":60,"bitrateKbps":40000,"codec":"hevc" } } ],
  "usb": { "interface":"rndis", "throughputKbps": 380000 }
}
```

### 4.4 `ClientInfo` (CLIENT_INFO)
```json
{
  "model": "Pixel 8 Pro",
  "androidSdk": 34,
  "screen": { "width":1080, "height":2400, "refreshHz":120, "density":420 },
  "decoders": ["hevc","h264","av1"],
  "sensors": { "gyro": true, "accel": true, "bluetooth": true },
  "audio": { "sampleRates":[48000], "codecs":["opus","aac"] },
  "features": { "virtualGamepad": true, "peripheralGamepad": true, "micPassthrough": true }
}
```

### 4.5 `StreamConfig` (STREAM_CONFIG)
Negotiated settings. Either side may propose; the host has final say and
echoes the accepted config.
```json
{
  "width": 1920, "height": 1080, "fps": 60,
  "bitrateKbps": 40000, "codec": "hevc",
  "audioCodec": "opus", "audioSampleRate": 48000, "audioChannels": 2,
  "micPassthrough": false,
  "orientation": "landscape",        // landscape | portrait
  "lowLatency": true, "tenBit": false,
  "controllerLayoutId": "default-xbox"
}
```

### 4.6 `Control` (CONTROL)
```json
{
  "action": "start",                 // start | stop | pause | resume | quality | launch | pair-cancel
  "quality": { "width":1280,"height":720,"fps":60,"bitrateKbps":20000,"codec":"h264" },  // quality only
  "gameId": "steam-730"              // launch only; must be one of HOST_INFO.games[].id
}
```
- `launch` (C→H) starts a title from the host's library. The host never runs
  arbitrary commands from the phone: unknown ids get `ERROR{code:"unknown-game"}`,
  launcher failures `ERROR{code:"launch-failed"}`.
- `pause`/`resume` (C→H) stop/restart encoding while the app is backgrounded;
  the first frame after `resume` is an IDR.
- `pair-pin` is **reserved and MUST NOT carry a PIN** (see §1.2).
- Client `ERROR{code:"decoder-reset"}` asks the host for an immediate IDR.

### 4.7 `VideoFrame` (VIDEO_FRAME) — binary
```
 0               1               2               3
 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|                      frameIndex (uint32 BE)                   |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|          width (uint16)       |       height (uint16)         |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| codec | ftype |            pts (uint32 BE, 90kHz)             |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|            dts (uint32 BE)       |      durationMs (uint16)   |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| Flags (uint8)  |  reserved (uint8) |  encoded bytes ...
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
```
- `codec`: 1=H.264, 2=HEVC, 3=AV1.
- `ftype`: 1=IDR/key, 0=inter.
- `Flags`: `bit0`=lastFragment, `bit1`=fragmented(continued).

### 4.8 `AudioFrame` (AUDIO_FRAME) — binary
```
 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7 0 1 2 3 4 5 6 7
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| codec (uint16) | channels (uint16) |  sampleRate (uint32 BE)  |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
|            pts (uint32 BE)        |  encoded audio bytes ...
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
```
- `codec`: 1=Opus, 2=AAC, 3=PCM16LE.

### 4.9 `InputEvent` (INPUT_EVENT) — JSON
```json
{
  "id": "uuid", "ts": 1717000000000, "seq": 12,
  "kind": "touch",                    // touch|mouse|key|gamepad|gyro|battery
  "data": { "pointerId": 0, "x": 0.42, "y": 0.55, "action": "move", "pressure": 0.8 }
}
```
- `touch`: `{pointerId, x∈[0,1], y∈[0,1], action: down|move|up|cancel, pressure∈[0,1]}`
- `mouse`: `{dx, dy, buttons:0, wheel:0}` — `buttons` is the full held-button **state** bitmask (bit0 left, bit1 right, bit2 middle); the host emits press/release on each bit change. Events that change `buttons` are discrete and never stale-dropped.
- `key`: `{keyCode:int, down:bool, modifiers:0}`
- `gamepad`: `{deviceId, axes:{lx,ly,rx,ry,lt,rt}, buttons:{a,b,x,y,lb,rb,start,select,home,l3,r3,up,down,left,right}}` (axes ∈ [-1,1])
- `gyro`: `{ax,ay,az,gx,gy,gz}` (accel m/s², gyro rad/s)
- `battery`: `{level:0..1, tempC, charging:bool}`

The host SHOULD reply with `INPUT_ACK` (`{id, ok}`) for `gamepad`/`key` events
when reliable delivery is requested; touch/mouse may be fire-and-forget for
minimum latency.

### 4.10 `Ping`/`Pong`
```json
{ "t0": 1717000000000, "seq": 7 }   // Pong echoes t0; RTT = now - t0
```

### 4.11 `Stats` (STATS)
```json
{
  "side": "client",                  // client|host
  "fps": 60, "encodeMs": 4.1, "decodeMs": 8.3, "e2eMs": 22.0,
  "bitrateKbps": 39500, "packetLossPct": 0.0,
  "usbThroughputKbps": 120000, "rttMs": 6.0,
  "battery": { "level": 0.82, "tempC": 34.5, "charging": true },
  "tempWarn": false
}
```

### 4.12 `ErrorMsg` (ERROR)
```json
{ "code": "encoder-init-failed", "message": "NVENC unavailable; falling back", "recoverable": true }
```

### 4.13 `Disconnect` (DISCONNECT)
```json
{ "reason": "usb-removed", "reconnect": true }
```

---

## 5. Lifecycle

```
C                                   H
|  HELLO (pairing?)                 |
|---------------------------------->|
|                 HELLO             |
|<----------------------------------|
|  AUTH (deviceId, token?)          |
|---------------------------------->|
|   AUTH ok+deviceToken  — or —  AUTH ok:false + nonce (PIN shown on PC)
|<----------------------------------|
|  [AUTH pinProof → AUTH ok+deviceToken]   (pairing only)
|                 HOST_INFO         |
|<----------------------------------|
|  CLIENT_INFO                      |
|---------------------------------->|
|  STREAM_CONFIG (proposal)         |
|---------------------------------->|
|  STREAM_CONFIG (decided; may repeat before start on encoder fallback)
|<----------------------------------|
|                 CONTROL start     |
|<----------------------------------|
|  VIDEO_FRAME (IDR first) / AUDIO_FRAME
|<==================================|
|  INPUT_EVENT / STATS / PING/PONG / CONTROL pause|resume|quality|launch
|<=================================>|
|  DISCONNECT                       |
|---------------------------------->|
```

### 5.1 Keepalive & reconnection
- Each side sends `PING` every `keepaliveMs` (default 1000ms) and expects a
  `PONG` within `pingTimeoutMs` (default 3000ms).
- If 2 consecutive pings are unanswered, the connection is declared dead.
- On `usb-removed` the client attempts automatic reconnect with exponential
  backoff: `250ms, 500ms, 1s, 2s, 4s, 8s` (cap), up to `maxRetries` (default
  20). The host keeps the session + last encoder state warm for
  `resumeGraceMs` (default 8000ms) so reconnect is seamless.
- `DISCONNECT` with `reconnect:true` tells the peer to keep the session.
- The host streams to one client at a time. A second connection gets
  `ERROR{code:"busy"}` then `DISCONNECT{reason:"busy", reconnect:true}`; the
  client treats it like a lost link and retries with backoff. That covers the
  window after a cable pull where the host hasn't yet timed out the old socket.

---

## 6. Security notes
- Pairing uses a short-lived PIN; the resulting `deviceToken` is the only
  persisted secret and is stored in OS secure storage (Windows DPAPI /
  Android EncryptedSharedPreferences).
- Flags bit0 ("encrypted") is **reserved** for a future ChaCha20-Poly1305
  layer and is not implemented in v1: the link is either loopback (ADB
  reverse) or a point-to-point USB network, and the host never listens on
  Wi-Fi/LAN interfaces. Implementations MUST send 0.
- No personal data, game credentials, or screen contents beyond the negotiated
  stream are transmitted. Telemetry is local-only unless the user opts in.
- ADB is used only for tunnel setup, app install, and diagnostics — never to
  exfiltrate data.
