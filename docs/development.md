# Development guide

## Toolchains

| Part | Needs | Notes |
|---|---|---|
| `tools/` | Node 22 | Pure TypeScript, runs on any OS. The fastest way to try protocol changes. |
| `host/` | .NET 8 SDK | Capture, encoding, ViGEm, SendInput and WASAPI need Windows 10/11. All libraries and tests build and run on Linux/macOS: Windows-only sinks are guarded with `OperatingSystem.IsWindows()`, and tests use fakes. |
| `android/` | JDK 17, Android SDK 34 (build-tools 34), Gradle 8.9 | No wrapper JAR is committed. Run `gradle wrapper --gradle-version 8.9` once, or open the folder in Android Studio Koala or newer. |

You also need `ffmpeg` 6.1+ (7.1 recommended, GPL build with `ddagrab`) and `adb` on `PATH`,
or set `BRIDGE_FFMPEG_PATH` / `BRIDGE_ADB_PATH`.

## Everyday commands

```bash
# Protocol reference
cd tools && npm ci && npm run typecheck && npm test
npm run demo            # in-process host+client loopback session with synthetic frames

# Windows host
dotnet test host/UsbPcGpuBridge.sln
dotnet run --project host/src/Host.UI            # tray app
dotnet format host/UsbPcGpuBridge.sln analyzers --verify-no-changes --severity error

# Android
cd android
gradle ktlintCheck lintDebug testDebugUnitTest   # what CI runs
gradle installDebug                              # onto the connected phone
gradle ktlintFormat                              # auto-fix style
```

## Running host and phone together

1. Start the host (`dotnet run --project host/src/Host.UI`) with the phone plugged in.
2. `gradle installDebug`, then open the app. The debug build shows the version name with `-debug`.
3. Logs:
   - host: `%LOCALAPPDATA%\UsbPcGpuBridge\logs\host-*.jsonl`
   - phone: `adb logcat -s UsbPcGpuBridge VideoDecoder AudioPlayer MicCapture SecureStore`

To test the tether path without adb, disable *USB debugging* and enable *USB tethering*. Watch for
`Tether listener + beacon active on USB interface` in the host log.

### Without a phone

`tools/` contains a scriptable client. `npm run demo` drives a full handshake → pairing →
negotiation → streaming → input session against the TS host. The C# integration tests
(`SessionIntegrationTests`) do the same against the real `HostSession` with a fake encoder over
`LoopbackTransport`.

## Changing the protocol

1. Edit `protocol/spec.md`. Additive JSON fields don't need a version bump; changed byte layouts or
   semantics do (`Hello.protocolVersion`, and the frame `version` byte if framing changes).
2. Implement and test in `tools/`.
3. Port to `host/src/Host.Protocol` (+ `Host.Core` if behaviour changes) and
   `android/.../protocol` (+ `session`). Keep JSON camelCase via `ProtocolJson` on both sides.
4. Add or extend shared vectors. The pairing HMAC vector is asserted in all three test suites.

## Adding an encoder or codec

- `Host.Encoding/EncoderProbe.cs`: map the ffmpeg encoder name to a vendor and codec.
- `Host.Encoding/FfmpegArgs.cs`: low-latency arguments. Rules: CBR, VBV of about one frame,
  no B-frames, GOP = 2 s, AUD + repeated headers, Annex-B output.
- `Host.Encoding/EncoderFactory.cs`: fallback order.
- Android `media/VideoDecoder.kt`: MIME mapping and `supportedCodecs()`.
- `StreamNegotiator` and Android `proposalFor` negotiate automatically once both sides advertise
  the codec.

## Release process

Releases are tag-driven (`.github/workflows/release.yml`):

```bash
git tag v1.2.0 && git push origin v1.2.0      # or run the workflow manually with a version
```

The workflow:
1. derives `versionCode = major·10000 + minor·100 + patch`;
2. builds and signs the release APK;
3. publishes the self-contained single-file host;
4. bundles the APK, FFmpeg (+ SHA-256), Android Platform-Tools, LICENSE and THIRD_PARTY_NOTICES
   into `UsbPcGpuBridge-<v>-win-x64.zip`;
5. creates a GitHub Release with `SHA256SUMS`. Versions containing `-` (e.g. `1.3.0-beta.1`) are
   marked pre-release.

### Android signing secrets

| Secret | Value |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | `base64 -w0 release.jks` |
| `ANDROID_KEYSTORE_PASSWORD` | keystore password |
| `ANDROID_KEY_ALIAS` | key alias |
| `ANDROID_KEY_PASSWORD` | key password |

Without them (for example on forks), the release APK is debug-signed and the workflow prints a
warning. Never commit a keystore. `*.jks` and `*.keystore` are git-ignored.

Locally, the same environment variables (`ANDROID_KEYSTORE_PATH`, `ANDROID_KEYSTORE_PASSWORD`,
`ANDROID_KEY_ALIAS`, `ANDROID_KEY_PASSWORD`, `VERSION_NAME`, `VERSION_CODE`) are read by
`android/app/build.gradle.kts`.

### Bundled third-party binaries

The release zip redistributes FFmpeg (GPL) and Android SDK Platform-Tools. Keep
`THIRD_PARTY_NOTICES.md` current. If you'd rather not redistribute Platform-Tools under the
Android SDK terms, delete the "adb" lines in the *Bundle* step. The host then uses `adb` from `PATH`
and the Setup tab tells users how to install it.

## Manual test matrix

Run before each minor release (record results in the release PR):

| Area | Cases |
|---|---|
| GPUs | NVIDIA (NVENC H.264/HEVC/AV1 if available), AMD (AMF), Intel iGPU (QSV), no-GPU VM (software) |
| Phones | One Android 8–9 device, one Android 13+, one tablet or foldable (posture changes) |
| Transport | adb reverse, USB tethering, USB 2 vs USB 3 cable |
| Lifecycle | Unplug mid-stream and replug within 8 s and after 8 s · background/foreground · lock/unlock · rotate · revoke mic permission mid-stream · kill the PC app mid-stream · second phone connects while streaming |
| Input | On-screen pad + physical pad simultaneously, gyro aim, keyboard, trackpad mouse, touch-as-mouse |
| Pairing | First pair, wrong PIN ×5 (lockout), revoke on PC → re-pair |
| Accessibility | TalkBack through onboarding and Home, font scale 200 %, dark/light theme |
