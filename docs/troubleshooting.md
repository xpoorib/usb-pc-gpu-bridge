# Troubleshooting

Start with the built-in checks:
- **Phone:** *Help* tab. It checks USB debugging, the USB network and the last error, and
  **Copy diagnostics** copies a short report to the clipboard: versions, phone model, link status, stream settings and stats. It never includes tokens or device ids.
- **PC:** *Home* tab status and the *Setup* tab checklist. **Export diagnostics** writes the status
  plus the bridge app's own logcat lines to a folder in the logs directory.

Logs: `%LOCALAPPDATA%\UsbPcGpuBridge\logs` (JSON lines, rotated daily, 7 days kept).

## Connection

| What you see | Cause | Fix |
|---|---|---|
| PC: *Connect your phone with a USB data cable* | No device seen by adb | Try another cable (many are charge-only) and a rear USB port. On the phone, set USB mode to *File transfer*. |
| PC: *tap "Allow" on the "Allow USB debugging?" prompt* | Phone not authorized | Unlock the phone. If the prompt never appears: Developer options → *Revoke USB debugging authorizations*, then replug. |
| PC: *connected but not responding* (offline) | Stale adb connection | Replug. If it persists, run `platform-tools\adb.exe kill-server` (in the app folder), then replug. |
| PC: *platform-tools (adb) were not found* | `platform-tools\` missing next to the exe | Re-extract the release zip, or set `BRIDGE_ADB_PATH`. |
| PC: *Couldn't create the USB tunnel* | `adb reverse` refused | Some OEM ROMs block reverse forwarding. Turn on USB tethering on the phone and the app switches to the tether transport. |
| Phone: *Couldn't find the PC* | The phone can't reach `127.0.0.1:19090` and saw no beacon | Make sure the PC app is running and says *USB tunnel ready*. A firewall can't block loopback, but check that no other program is using port 19090 (change it with `BRIDGE_PORT`). |
| Phone: *Another device is streaming* | Another phone is connected | Disconnect it, or revoke it in *Devices*. |
| Phone: *different versions* | Protocol mismatch | Update both apps from the same release. |
| Keeps reconnecting every few seconds | Flaky cable or port, or USB power saving | Swap the cable. Disable *USB selective suspend* in Windows power options. Avoid unpowered hubs. |

## Pairing

| What you see | Fix |
|---|---|
| *Wrong PIN* | The PIN changes on every attempt, so use the one currently shown on the PC. |
| *Too many wrong PINs* | Pairing is locked for 10 minutes after 5 failures, to stop brute force. Wait, or restart the PC app. |
| *This phone was unpaired on the PC* | The token was revoked, or the phone's secure storage was reset (for example after a restore). Pair again. |

## Picture

| Symptom | Fix |
|---|---|
| Black screen, audio works | Switch codec to **H.264** in phone Settings. Update the GPU driver. Disable HDR on the captured display, since `ddagrab` captures SDR. On laptops with two GPUs, make sure the display is driven by the GPU you expect. |
| Black screen only in one game | Exclusive-fullscreen games can bypass Desktop Duplication on old drivers. Use *borderless windowed*. |
| Blocky / smeared during motion | The bitrate is too low for the content. Pick a higher preset, use a USB 3 port, or set Adaptive off with a fixed bitrate. |
| Green or corrupt frames for a moment | Normal after a reconnect or codec switch; the next keyframe fixes it. If it lasts, report it with diagnostics. |
| PC Home tab shows *Encoder: libx264* / *libx265* / *libsvtav1* | Those are software encoders: no supported GPU encoder was found. Install the latest GPU driver; on NVIDIA, check the GPU supports NVENC (not GT 1030 / MX models). |
| Stretched or letterboxed | Set *Orientation* to match how you hold the phone, or *Auto*. |

## Performance

| Symptom | Fix |
|---|---|
| High latency in overlay (> 40 ms) | Use the **Performance** preset, keep Adaptive on, avoid hubs and wireless debugging, and disable the phone's battery saver. |
| Decode time > 12 ms | Your phone's decoder struggles with this codec or resolution. Use H.264, or 720p (Performance). |
| Encode time > 8 ms | The GPU is busy with the game. Cap the game's fps to 60, or lower its settings. |
| Loss > 1 % | USB link errors: swap the cable or port. |
| Phone gets hot / fps drops to 30 | Thermal protection kicks in at 46 °C. Remove the phone case, lower the preset, or charge with a lower-watt charger while playing. |

## Input & audio

| Symptom | Fix |
|---|---|
| Controller doesn't work in games | Install **ViGEmBus** and restart the PC app. The Home tab shows a warning if it's missing. Some games only read the first controller, so disconnect other pads. |
| Mouse or keyboard doesn't work in some games | Games running as administrator ignore input from non-admin processes. Run the PC app as admin too, or don't run the game as admin. Anti-cheat may block injected input. |
| Two controllers appear in Windows | The on-screen controller and a physical pad are separate players by design. Hide the on-screen controller in the game's profile. |
| No sound | Check the Windows default output device (that's what gets captured) and that phone volume and the in-app volume slider are up. |
| Mic doesn't work | Install VB-CABLE, select *CABLE Output* as the input in your game or voice app, and grant the phone app microphone permission. |

## Collecting a bug report

1. Reproduce the problem.
2. On the PC, click **Export diagnostics**. On the phone, go to Help → **Copy diagnostics**.
3. Open a [bug report](https://github.com/xpoorib/usb-pc-gpu-bridge/issues/new?template=bug_report.yml)
   and attach both. Look them over first; they contain no tokens or device ids, but may include
   game names and your PC's network name.
