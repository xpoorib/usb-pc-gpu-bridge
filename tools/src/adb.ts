/**
 * ADB wrapper — builds and parses Android Debug Bridge commands used for
 * device discovery, USB-tunnel setup, app install, and diagnostics.
 *
 * This module does NOT shell out by itself; it returns fully-formed command
 * arrays so it is trivially testable and so the platform hosts (C#/Kotlin)
 * can execute them through their own process runners.
 */

export interface AdbDevice {
  serial: string;
  state: "device" | "offline" | "unauthorized" | "unknown";
  model?: string;
  usb: boolean;
  product?: string;
}

export interface AdbTransportResult {
  serial: string;
  hostPort: number;
  command: string[];
}

const TRANSPORT_TYPES = ["usb", "wireless"] as const;
export type AdbTransportType = (typeof TRANSPORT_TYPES)[number];

/** Android client log tags collected for diagnostics (everything else is silenced). Keep in sync with the host. */
export const CLIENT_LOG_TAGS = ["UsbPcGpuBridge", "VideoDecoder", "AudioPlayer", "MicCapture", "SecureStore"] as const;

export class Adb {
  constructor(private adbBin = "adb") {}

  /** `adb devices -l` */
  devicesCommand(): string[] {
    return [this.adbBin, "devices", "-l"];
  }

  /** Parse `adb devices -l` output into structured records. */
  static parseDevices(out: string): AdbDevice[] {
    const devices: AdbDevice[] = [];
    for (const raw of out.split(/\r?\n/)) {
      const line = raw.trim();
      // Real `adb devices -l` prints a header ("List of devices attached")
      // and may emit daemon-status lines; device rows are tab-separated.
      if (!line.includes("\t")) continue;
      const parts = line.split(/\s+/);
      const serial = parts[0];
      const state = (parts[1] as AdbDevice["state"]) ?? "unknown";
      if (!["device", "offline", "unauthorized", "unknown"].includes(state)) continue;
      const attrs: Record<string, string> = {};
      for (const kv of parts.slice(2)) {
        const [k, v] = kv.split(":");
        if (k && v !== undefined) attrs[k] = v;
      }
      devices.push({
        serial,
        state,
        usb: !serial.includes(":"),
        model: attrs.model,
        product: attrs.product,
      });
    }
    return devices;
  }

  /** Reverse a TCP port from device → host (device connects to host server). */
  reverseCommand(serial: string, port: number): string[] {
    return [this.adbBin, "-s", serial, "reverse", `tcp:${port}`, `tcp:${port}`];
  }

  /** Remove a previously established reverse. */
  reverseRemoveCommand(serial: string, port: number): string[] {
    return [this.adbBin, "-s", serial, "reverse", "--remove", `tcp:${port}`];
  }

  /** Switch the connected USB functions to RNDIS (USB tethering). */
  enableTetherCommand(serial: string): string[] {
    return [this.adbBin, "-s", serial, "shell", "svc", "usb", "setFunctions", "rndis"];
  }

  /** Install the bridge APK onto the device. */
  installCommand(serial: string, apkPath: string): string[] {
    return [this.adbBin, "-s", serial, "install", "-r", "-g", apkPath];
  }

  /** Launch the bridge activity on the device. */
  startAppCommand(serial: string, pkg: string, activity: string): string[] {
    return [this.adbBin, "-s", serial, "shell", "am", "start", "-n", `${pkg}/${activity}`];
  }

  /** Pull the bridge logcat for diagnostics. */
  logcatCommand(serial: string, lines = 200): string[] {
    return [this.adbBin, "-s", serial, "logcat", "-d", "-t", String(lines), "-s", ...CLIENT_LOG_TAGS.map((t) => `${t}:V`)];
  }

  /** Build a transport setup plan for a detected device. */
  planTransport(device: AdbDevice, port: number): AdbTransportResult {
    return {
      serial: device.serial,
      hostPort: port,
      command: device.usb
        ? this.reverseCommand(device.serial, port)
        : this.reverseCommand(device.serial, port),
    };
  }
}
