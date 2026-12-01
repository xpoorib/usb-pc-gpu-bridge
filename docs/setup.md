# Setup guide

This takes about five minutes, once. After that you just plug in and tap **Connect**.

## 1. Requirements

| | Minimum | Recommended |
|---|---|---|
| PC | Windows 10 21H2 (64-bit). Desktop Duplication needs a real display, or a dummy HDMI plug on headless PCs. | Windows 11 |
| GPU | Any DirectX 11 GPU; software encoding is the fallback | NVIDIA GTX 900 or newer (NVENC), AMD RX 400 or newer (AMF), Intel 7th gen or newer (QSV) |
| Phone | Android 8.0 (API 26), H.264 hardware decoder | Android 10+, HEVC decoder, 90/120 Hz screen |
| Cable | USB 2.0 data cable (fine up to 1080p at ~30 Mb/s) | USB 3 cable to a rear port, no hub |

Encoder support by GPU generation:

| Codec | NVIDIA | AMD | Intel |
|---|---|---|---|
| H.264 | GTX 600+ | GCN 1+ | Gen 7+ |
| HEVC | GTX 950+ | RX 400+ | Gen 9 (Skylake)+ |
| AV1 | RTX 40 | RX 7000 | Arc / Core Ultra |

The host probes your GPU at startup, so you don't have to pick anything.

## 2. Install the PC app

1. Download `UsbPcGpuBridge-<version>-win-x64.zip` from
   [Releases](https://github.com/xpoorib/usb-pc-gpu-bridge/releases) and check it against
   `SHA256SUMS` if you like.
2. Extract it anywhere you can write to, for example `C:\Games\UsbPcGpuBridge`, and run
   `UsbPcGpuBridge.exe`. SmartScreen may warn about an unsigned app: choose *More info → Run anyway*.
3. Optional extras:
   - **Controllers:** install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases). Without it,
     touch, mouse and keyboard still work; the app shows a warning on the Home tab.
   - **Mic passthrough:** install [VB-CABLE](https://vb-audio.com/Cable/). Then select
     *CABLE Output* as the microphone in your game or voice chat. The host plays the phone's mic
     into *CABLE Input*; change the device in Settings or with `BRIDGE_MIC_DEVICE`.

The app lives in the system tray. Closing the window keeps it running; use the tray menu → *Quit* to
exit.

## 3. Prepare the phone

1. **Settings → About phone → Build number:** tap 7 times. Some phones put this under
   *Software information*.
2. **Settings → System → Developer options → USB debugging:** on.
   - Xiaomi/MIUI/HyperOS: also enable *USB debugging (Security settings)* so input works.
   - Some phones revoke debugging after 7 days. Turn off *Disable adb authorization timeout* if
     you see that option.
3. Plug the phone into the PC. When *Allow USB debugging?* appears, tick *Always allow from this
   computer* and tap **Allow**.

The PC app's **Home** tab should now say *USB tunnel ready*. If it doesn't, the **Setup** tab walks
through each step and shows what's missing.

## 4. Install the phone app

Either:
- click **Install / update phone app** in the PC app's *Setup* tab (this uses `adb install`), or
- download `usb-pc-gpu-bridge-<version>.apk` from Releases and open it on the phone.

## 5. Pair and play

1. Open **USB PC GPU Bridge** on the phone. The first-run guide checks USB debugging for you.
2. Tap **Connect over USB**. The PC shows a 6-digit PIN; type it on the phone.
3. Choose **PC Desktop** or a game from the library. Steam and common emulators are found
   automatically; to add anything else, use **Add game…** in the PC app's *Library* tab and pick its `.exe`.

Long-press a game on the phone to give it a profile: quality preset, codec, virtual controller
on/off, gyro aim and stick dead zone.

## Without USB debugging (tethering fallback)

If your phone or company policy blocks USB debugging:

1. Turn on **USB tethering** on the phone: *Settings → Network → Hotspot & tethering*.
2. The PC app detects the USB network adapter and starts announcing itself on it only.
3. Open the phone app and tap **Connect**. It finds the PC through the USB network.

ADB features (one-click install, device diagnostics) aren't available in this mode.

## Uninstall

Delete the extracted folder and `%LOCALAPPDATA%\UsbPcGpuBridge`, then uninstall the phone app. To
revoke the phone's access first, use the PC app's **Devices** tab → *Revoke*.
