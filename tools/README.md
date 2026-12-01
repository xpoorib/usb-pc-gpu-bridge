# USB PC GPU Bridge — Reference Tools

A **runnable, fully-tested reference implementation** of the USB PC GPU Bridge
protocol and core algorithms. It is written in TypeScript so it can be executed
and tested on any machine (including CI) without the Windows/Android SDKs, and it
is kept byte-for-byte compatible with the production C# (host) and Kotlin
(Android) implementations, which follow the same [`../protocol/spec.md`](../protocol/spec.md).

## What's inside

| Module | File | Responsibility |
|--------|------|----------------|
| Protocol | `src/protocol.ts` | Framing (`BRG1`), message types, JSON schemas, binary video/audio pack/unpack, streaming `FrameDecoder`. |
| Transport | `src/transport.ts` | `Transport` abstraction + `LoopbackTransport` (tests) and `TcpTransport` (real sockets). |
| Session | `src/session.ts` | Pairing handshake (PIN + HMAC) and stream negotiation. |
| Adaptive quality | `src/adaptiveQuality.ts` | Latency/loss/thermal/throughput-driven bitrate & resolution controller. |
| Reconnect | `src/reconnect.ts` | Exponential backoff + session-keep-warm state machine. |
| Profiles | `src/profile.ts` | Stream profile model, validation, quality presets, launch config. |
| ADB | `src/adb.ts` | Device discovery, reverse-tunnel, tethering, install, diagnostics. |
| Host/Client refs | `src/mockHost.ts`, `src/mockClient.ts` | Runnable host/client behaviors over any `Transport`. |
| Demo | `src/demo.ts` | End-to-end session over real localhost TCP. |

## Run it

```bash
npm install
npm test        # node:test + tsx loader — 26 tests
npm run typecheck
npm run demo     # full handshake → negotiate → stream → input → teardown over TCP
```

## Tests

- `protocol.test.ts` — framing round-trip, partial (byte-by-byte) delivery, oversize rejection, video/audio pack/unpack.
- `adaptiveQuality.test.ts` — bitrate up/downgrade, resolution shedding at floor, thermal capping, throughput ceiling, cooldown.
- `reconnect.test.ts` — backoff growth/cap, exhaustion, session-keep-warm window.
- `profile.test.ts` — profile validation, controller-layout bounds, quality swaps.
- `adb.test.ts` — `adb devices -l` parsing, tunnel/tether/install commands.
- `integration.test.ts` — full handshake+negotiate+stream over loopback **and** real TCP sockets, plus token-based reconnect (no second PIN).

## Why this exists

The Windows host and Android client are the shipping products, but their
protocol and decision logic must be verifiable everywhere. This package is the
**single source of truth** for that logic: any change to framing, the pairing
handshake, adaptive quality, reconnection, or profiles should be reflected here
first, then ported to C#/Kotlin. CI runs `npm test` on every PR.
