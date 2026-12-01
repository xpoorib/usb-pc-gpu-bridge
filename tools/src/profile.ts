/**
 * Streaming profile model: validation, presets, and launch configuration.
 * Shared logic mirrored on host (C#) and client (Kotlin).
 */

import type { StreamConfig } from "./protocol.js";
import { QUALITY_PRESETS, type QualityMode } from "./adaptiveQuality.js";

export type LaunchType = "steam" | "epic" | "emu" | "exe" | "custom";

export interface LaunchConfig {
  type: LaunchType;
  /** Steam/app id, exe path, or emulator id. */
  target: string;
  /** Working directory (exe). */
  cwd?: string;
  /** Extra CLI arguments (templated with {ip}, {port}, {profile}). */
  args?: string[];
  /** Environment overrides. */
  env?: Record<string, string>;
  /** Pre-launch shell commands (host side). */
  preLaunch?: string[];
  /** Close on stream stop. */
  closeOnStop: boolean;
}

export interface ControllerButton {
  id: string;
  label: string;
  /** Normalized position within the on-screen safe area [0,1]. */
  x: number;
  y: number;
  radius: number;
  /** Maps to a gamepad button key. */
  mapsTo: string;
}

export interface ControllerStick {
  id: string;
  x: number;
  y: number;
  radius: number;
  deadZone: number;
  mapsTo: "left" | "right";
}

export interface ControllerLayout {
  id: string;
  name: string;
  buttons: ControllerButton[];
  sticks: ControllerStick[];
  opacity: number;
}

export interface StreamProfile {
  id: string;
  name: string;
  gameId?: string;
  qualityMode: QualityMode;
  config: StreamConfig;
  launch: LaunchConfig;
  controllerLayout: ControllerLayout;
  audio: { micPassthrough: boolean; micDevice?: string; volume: number };
  createdAt: number;
  updatedAt: number;
}

export function defaultControllerLayout(): ControllerLayout {
  return {
    id: "default-xbox",
    name: "Xbox-style",
    opacity: 0.6,
    sticks: [
      { id: "lx", x: 0.18, y: 0.72, radius: 0.09, deadZone: 0.12, mapsTo: "left" },
      { id: "rx", x: 0.8, y: 0.72, radius: 0.09, deadZone: 0.12, mapsTo: "right" },
    ],
    buttons: [
      { id: "a", label: "A", x: 0.86, y: 0.58, radius: 0.045, mapsTo: "a" },
      { id: "b", label: "B", x: 0.93, y: 0.65, radius: 0.045, mapsTo: "b" },
      { id: "x", label: "X", x: 0.79, y: 0.65, radius: 0.045, mapsTo: "x" },
      { id: "y", label: "Y", x: 0.86, y: 0.72, radius: 0.045, mapsTo: "y" },
      { id: "lb", label: "LB", x: 0.62, y: 0.45, radius: 0.04, mapsTo: "lb" },
      { id: "rb", label: "RB", x: 0.95, y: 0.45, radius: 0.04, mapsTo: "rb" },
      { id: "start", label: "≡", x: 0.7, y: 0.5, radius: 0.035, mapsTo: "start" },
      { id: "select", label: "≡", x: 0.64, y: 0.5, radius: 0.035, mapsTo: "select" },
    ],
  };
}

export function makeProfile(opts: {
  id: string;
  name: string;
  qualityMode?: QualityMode;
  gameId?: string;
  launch: LaunchConfig;
  overrides?: Partial<StreamConfig>;
}): StreamProfile {
  const base = QUALITY_PRESETS[opts.qualityMode ?? "balanced"];
  const config: StreamConfig = { ...base, ...(opts.overrides ?? {}) };
  const now = Date.now();
  return {
    id: opts.id,
    name: opts.name,
    gameId: opts.gameId,
    qualityMode: opts.qualityMode ?? "balanced",
    config,
    launch: opts.launch,
    controllerLayout: defaultControllerLayout(),
    audio: { micPassthrough: false, volume: 1.0 },
    createdAt: now,
    updatedAt: now,
  };
}

export interface ValidationError {
  field: string;
  message: string;
}

/** Validate a profile's numeric + structural invariants. */
export function validateProfile(p: StreamProfile): ValidationError[] {
  const errs: ValidationError[] = [];
  const c = p.config;
  if (!(c.width >= 320 && c.width <= 7680)) errs.push({ field: "config.width", message: "width out of range" });
  if (!(c.height >= 240 && c.height <= 4320)) errs.push({ field: "config.height", message: "height out of range" });
  if (!(c.fps >= 15 && c.fps <= 240)) errs.push({ field: "config.fps", message: "fps out of range" });
  if (!(c.bitrateKbps >= 500 && c.bitrateKbps <= 200000)) errs.push({ field: "config.bitrateKbps", message: "bitrate out of range" });
  if (!["h264", "hevc", "av1"].includes(c.codec)) errs.push({ field: "config.codec", message: "unknown codec" });
  if (!["opus", "aac", "pcm"].includes(c.audioCodec)) errs.push({ field: "config.audioCodec", message: "unknown audio codec" });
  if (!(c.audioSampleRate >= 8000 && c.audioSampleRate <= 192000)) errs.push({ field: "config.audioSampleRate", message: "sample rate out of range" });
  if (!(c.audioChannels >= 1 && c.audioChannels <= 8)) errs.push({ field: "config.audioChannels", message: "channels out of range" });
  if (!["landscape", "portrait"].includes(c.orientation)) errs.push({ field: "config.orientation", message: "bad orientation" });
  if (!["steam", "epic", "emu", "exe", "custom"].includes(p.launch.type)) errs.push({ field: "launch.type", message: "unknown launch type" });
  if (!p.launch.target || p.launch.target.trim().length === 0) errs.push({ field: "launch.target", message: "target required" });
  for (const b of p.controllerLayout.buttons) {
    if (b.x < 0 || b.x > 1 || b.y < 0 || b.y > 1) errs.push({ field: `controller.${b.id}`, message: "button position out of [0,1]" });
  }
  for (const s of p.controllerLayout.sticks) {
    if (s.deadZone < 0 || s.deadZone > 1) errs.push({ field: `stick.${s.id}`, message: "deadZone out of [0,1]" });
  }
  return errs;
}

/** Apply user quality overrides on top of a preset. */
export function withQuality(p: StreamProfile, mode: QualityMode, overrides?: Partial<StreamConfig>): StreamProfile {
  const base = QUALITY_PRESETS[mode];
  return {
    ...p,
    qualityMode: mode,
    config: { ...base, ...overrides },
    updatedAt: Date.now(),
  };
}
