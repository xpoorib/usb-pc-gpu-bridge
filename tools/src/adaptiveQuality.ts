/**
 * Adaptive quality controller.
 *
 * Continuously adjusts resolution / fps / bitrate / codec based on measured
 * USB throughput, decode & end-to-end latency, packet loss, and device thermal
 * state. Designed to be deterministic and unit-testable: feed it a Stats
 * sample, get back a (possibly unchanged) StreamConfig.
 */

import type { StreamConfig, Stats } from "./protocol.js";

export type QualityMode = "performance" | "balanced" | "quality";

export const QUALITY_PRESETS: Record<QualityMode, StreamConfig> = {
  performance: {
    width: 1280,
    height: 720,
    fps: 60,
    bitrateKbps: 12000,
    codec: "h264",
    audioCodec: "opus",
    audioSampleRate: 48000,
    audioChannels: 2,
    micPassthrough: false,
    orientation: "landscape",
    lowLatency: true,
    tenBit: false,
    controllerLayoutId: "default-xbox",
  },
  balanced: {
    width: 1920,
    height: 1080,
    fps: 60,
    bitrateKbps: 30000,
    codec: "hevc",
    audioCodec: "opus",
    audioSampleRate: 48000,
    audioChannels: 2,
    micPassthrough: false,
    orientation: "landscape",
    lowLatency: true,
    tenBit: false,
    controllerLayoutId: "default-xbox",
  },
  quality: {
    width: 2560,
    height: 1440,
    fps: 60,
    bitrateKbps: 60000,
    codec: "hevc",
    audioCodec: "opus",
    audioSampleRate: 48000,
    audioChannels: 2,
    micPassthrough: false,
    orientation: "landscape",
    lowLatency: false,
    tenBit: true,
    controllerLayoutId: "default-xbox",
  },
};

export interface AdaptiveTuning {
  /** Target end-to-end latency ceiling (ms). Above this we downgrade. */
  targetE2eMs: number;
  /** Latency headroom (ms) before we allow upgrades. */
  upgradeE2eMs: number;
  /** Packet loss % above which we shed bitrate. */
  lossCeilingPct: number;
  /** Thermal ceiling (°C); above warn we reduce fps + resolution. */
  tempWarnC: number;
  tempCriticalC: number;
  /** Fraction of measured USB throughput we dare to use. */
  throughputSafety: number;
  /** Up/down step sizes. */
  bitrateUpStepKbps: number;
  bitrateDownStepKbps: number;
  minBitrateKbps: number;
  maxBitrateKbps: number;
  /** Consecutive good/bad samples required before changing tier. */
  requiredStableSamples: number;
}

export const DEFAULT_TUNING: AdaptiveTuning = {
  targetE2eMs: 40,
  upgradeE2eMs: 22,
  lossCeilingPct: 1.5,
  tempWarnC: 40,
  tempCriticalC: 46,
  throughputSafety: 0.6,
  bitrateUpStepKbps: 2000,
  bitrateDownStepKbps: 4000,
  minBitrateKbps: 4000,
  maxBitrateKbps: 120000,
  requiredStableSamples: 5,
};

const RESOLUTION_LADDER: Array<{ w: number; h: number }> = [
  { w: 854, h: 480 },
  { w: 1280, h: 720 },
  { w: 1600, h: 900 },
  { w: 1920, h: 1080 },
  { w: 2560, h: 1440 },
  { w: 3840, h: 2160 },
];

export class AdaptiveQualityController {
  private cfg: StreamConfig;
  private goodSamples = 0;
  private badSamples = 0;
  private lastChange = 0;

  constructor(
    initial: StreamConfig,
    private tuning: AdaptiveTuning = DEFAULT_TUNING,
    private now: () => number = () => Date.now(),
  ) {
    this.cfg = { ...initial };
  }

  get config(): Readonly<StreamConfig> {
    return this.cfg;
  }

  /** Force the active config (e.g. user override or negotiated agreement). */
  setConfig(next: StreamConfig): void {
    this.cfg = { ...next };
  }

  /**
   * Observe a stats sample and return the (possibly updated) config plus a
   * flag indicating whether a (re)negotiation should be pushed to the peer.
   */
  update(sample: Stats): { config: StreamConfig; changed: boolean; reason?: string } {
    const prev = JSON.stringify(this.cfg);
    const t = this.tuning;
    const ts = this.now();
    const cooldownMs = 1000;
    const canChange = ts - this.lastChange >= cooldownMs;

    // --- Thermal management (highest priority, always acts) ---
    if (sample.battery.tempC >= t.tempCriticalC) {
      this.cfg.fps = Math.min(this.cfg.fps, 30);
      this.cfg = this.downResolution(this.cfg);
      this.cfg.bitrateKbps = Math.max(t.minBitrateKbps, Math.round(this.cfg.bitrateKbps * 0.7));
      this.lastChange = ts;
      return this.commit(prev, "thermal-critical");
    } else if (sample.battery.tempC >= t.tempWarnC) {
      if (this.cfg.fps > 30) {
        this.cfg.fps = 30;
        this.lastChange = ts;
        return this.commit(prev, "thermal-warn");
      }
    }

    // --- Throughput ceiling ---
    const safeKbps = Math.round(sample.usbThroughputKbps * t.throughputSafety);
    const ceiling = Math.min(t.maxBitrateKbps, safeKbps || t.maxBitrateKbps);

    // Always honor the throughput ceiling, even when latency looks fine.
    if (this.cfg.bitrateKbps > ceiling) {
      this.cfg.bitrateKbps = ceiling;
      this.lastChange = ts;
      return this.commit(prev, "throughput-clamp");
    }

    // --- Latency + loss driven bitrate ---
    const latencyBad = sample.e2eMs > t.targetE2eMs || sample.packetLossPct > t.lossCeilingPct;
    if (latencyBad) {
      this.badSamples++;
      this.goodSamples = 0;
    } else if (sample.e2eMs < t.upgradeE2eMs && sample.packetLossPct <= t.lossCeilingPct * 0.5) {
      this.goodSamples++;
      this.badSamples = 0;
    } else {
      this.goodSamples = 0;
      this.badSamples = 0;
    }

    if (this.badSamples >= t.requiredStableSamples && canChange) {
      this.cfg.bitrateKbps = Math.max(
        t.minBitrateKbps,
        this.cfg.bitrateKbps - t.bitrateDownStepKbps,
      );
      if (this.cfg.bitrateKbps <= t.minBitrateKbps) {
        // already at floor → shed resolution instead
        const before = this.cfg;
        this.cfg = this.downResolution(this.cfg);
        if (JSON.stringify(before) !== JSON.stringify(this.cfg)) {
          this.cfg.bitrateKbps = Math.min(ceiling, this.cfg.bitrateKbps + t.bitrateUpStepKbps);
        }
      }
      this.badSamples = 0;
      this.lastChange = ts;
      return this.commit(prev, "latency-loss");
    }

    if (
      this.goodSamples >= t.requiredStableSamples &&
      canChange &&
      this.cfg.bitrateKbps < ceiling
    ) {
      this.cfg.bitrateKbps = Math.min(ceiling, this.cfg.bitrateKbps + t.bitrateUpStepKbps);
      this.goodSamples = 0;
      this.lastChange = ts;
      return this.commit(prev, "headroom");
    }

    return { config: this.cfg, changed: false };
  }

  private downResolution(cfg: StreamConfig): StreamConfig {
    const idx = RESOLUTION_LADDER.findIndex(
      (r) => r.w === cfg.width && r.h === cfg.height,
    );
    if (idx > 0) {
      const r = RESOLUTION_LADDER[idx - 1];
      return { ...cfg, width: r.w, height: r.h };
    }
    return cfg;
  }

  private commit(prev: string, reason: string): { config: StreamConfig; changed: boolean; reason: string } {
    return { config: this.cfg, changed: JSON.stringify(this.cfg) !== prev, reason };
  }
}
