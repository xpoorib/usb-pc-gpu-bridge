# Third-party notices

USB PC GPU Bridge is MIT-licensed (see [LICENSE](LICENSE)). It builds on the open-source components
listed below, which remain under their own licenses. This file is shipped inside every release zip.

## Bundled executables (Windows release zip)

These are **separate programs** that the host launches as child processes. They are not linked into
USB PC GPU Bridge.

| Component | Location in zip | License | Source |
|---|---|---|---|
| **FFmpeg** 7.1.x, "gpl" build by BtbN (includes x264, x265, SVT-AV1, NVENC/AMF/QSV headers) | `ffmpeg/ffmpeg.exe` (+ `ffmpeg/LICENSE.txt`, `ffmpeg/ffmpeg.sha256`) | **GPL-3.0-or-later** | https://ffmpeg.org/download.html · build scripts: https://github.com/BtbN/FFmpeg-Builds · release branch `release/7.1` |
| **Android SDK Platform-Tools** (`adb.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll`, …) | `platform-tools/` (includes Google's `NOTICE.txt`) | Android Software Development Kit License Agreement; adb itself is built from AOSP sources (Apache-2.0) | https://developer.android.com/tools/releases/platform-tools · https://android.googlesource.com/platform/packages/modules/adb |

**GPL source offer.** The FFmpeg binary is distributed unmodified. The exact build's SHA-256 is in
`ffmpeg/ffmpeg.sha256`. Its complete corresponding source code is available from the links above.
On request, the maintainers will provide it for at least three years after the release: open an
issue at https://github.com/xpoorib/usb-pc-gpu-bridge/issues.

To run without the bundled tools, delete the `ffmpeg/` and/or `platform-tools/` folders and put your
own `ffmpeg` / `adb` on `PATH`, or set `BRIDGE_FFMPEG_PATH` / `BRIDGE_ADB_PATH`.

## Not bundled — installed separately by the user

| Component | Used for | License |
|---|---|---|
| ViGEmBus driver (Nefarius Software Solutions) | Virtual Xbox 360 controllers | BSD-3-Clause |
| VB-CABLE or any virtual audio device (optional) | Phone-mic passthrough | Vendor's terms |

## Windows host libraries (NuGet)

| Package | Version | License |
|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter | 11.1.3 | MIT (Inter font: SIL OFL 1.1) |
| CommunityToolkit.Mvvm | 8.2.2 | MIT |
| NAudio.Core, NAudio.Wasapi | 2.2.1 | MIT |
| Concentus (managed Opus codec) | 1.1.7 | BSD-3-Clause (same terms as libopus) |
| Nefarius.ViGEm.Client | 1.21.256 | MIT |
| Serilog.Extensions.Logging, Serilog.Formatting.Compact, Serilog.Sinks.File | 8.0.0 / 2.0.0 / 5.0.0 | Apache-2.0 |
| Microsoft.Extensions.Logging.Abstractions | 8.0.2 | MIT |
| System.Security.Cryptography.ProtectedData | 8.0.0 | MIT |
| Microsoft.Win32.Registry | 5.0.0 | MIT |
| .NET 8 runtime (self-contained publish) | 8.0.x | MIT |

Test-only (not shipped): xunit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk, coverlet.collector
(MIT / Apache-2.0).

## Android client libraries (Maven)

| Library | Version | License |
|---|---|---|
| Kotlin standard library, kotlinx.coroutines, kotlinx.serialization | 2.0.20 / 1.9.0 / 1.7.3 | Apache-2.0 |
| AndroidX Core KTX, Lifecycle, Activity Compose, Navigation Compose | 1.13.1 / 2.8.6 / 1.9.2 / 2.8.2 | Apache-2.0 |
| Jetpack Compose (BOM 2024.09.03) incl. Material 3 and Material Icons | — | Apache-2.0 |
| AndroidX Room | 2.6.1 | Apache-2.0 |
| AndroidX DataStore | 1.1.1 | Apache-2.0 |
| AndroidX Security Crypto | 1.1.0-alpha06 | Apache-2.0 |

Video and audio decoding on Android use the platform's MediaCodec. No codec libraries are bundled
in the APK.

## Protocol reference tooling (`tools/`, development only)

TypeScript and @types/node (Apache-2.0 / MIT). Not shipped in releases.

---

If you believe a notice is missing or wrong, please open an issue. Full license texts are in each
project's repository and package.
