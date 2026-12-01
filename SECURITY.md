# Security policy

## Supported versions

Security fixes go into the latest minor release. Please update before reporting.

## Reporting a vulnerability

**Do not open a public issue.** Use GitHub's
[private vulnerability reporting](https://github.com/xpoorib/usb-pc-gpu-bridge/security/advisories/new).
Please include:

- affected component (Windows host / Android client / protocol) and version
- steps to reproduce or a proof of concept
- impact as you understand it

We aim to acknowledge reports within 3 working days and to ship a fix or mitigation within 30 days for
high-severity issues. Reporters are credited in the advisory unless they prefer otherwise.

## Threat model (summary)

| Asset | Protection |
|---|---|
| Control of the PC (input injection, game launch) | Only paired devices can stream or send input. Pairing needs a PIN that is shown only on the PC and proven by HMAC, never sent. Brute force is limited to 5 attempts per 10 minutes. Phones can only launch library entries the host advertised, and launch targets are validated: Steam ids must be numeric, executables must exist and are started directly with an argument list, not through a shell. Optional pre-launch commands run through `cmd.exe`, but they can only be set in the PC app, never from the phone. |
| Device tokens | 32 random bytes. The PC stores only a SHA-256 hash inside a DPAPI (CurrentUser) blob. The phone stores the token in EncryptedSharedPreferences with an Android Keystore key, excluded from backup. Comparisons are constant-time. |
| Network exposure | The server binds to `127.0.0.1` (ADB reverse) or to the USB tethering interface only, never to `0.0.0.0` or Wi-Fi. Tether beacons are accepted only from USB interfaces on the same subnet. |
| Screen contents in transit | The transport is a local USB link (an ADB tunnel or point-to-point RNDIS). Link encryption (`flags.bit0`) is reserved but **not implemented** in v1, so a process on the PC that can attach to the loopback port could observe the stream. Treat the PC as trusted. |
| Logs and diagnostics | Device ids and tokens are redacted with a per-run salted hash. No PII is logged by default. Crash upload is off unless `BRIDGE_CRASH_ENDPOINT` is set. |
| Malformed input | Frame payloads are capped at 16 MiB. JSON parsing is tolerant: malformed events are dropped, never thrown across the session. Gamepad count is capped at 4. |

Out of scope: an attacker who already has code execution as your Windows user, or who has unlocked
the phone and has USB-debugging access to it.
