import { test } from "node:test";
import assert from "node:assert/strict";
import {
  AdaptiveQualityController,
  DEFAULT_TUNING,
  type AdaptiveTuning,
} from "../src/adaptiveQuality.js";
import type { Stats, StreamConfig } from "../src/protocol.js";

const base: StreamConfig = {
  width: 1920, height: 1080, fps: 60, bitrateKbps: 30000, codec: "hevc",
  audioCodec: "opus", audioSampleRate: 48000, audioChannels: 2,
  micPassthrough: false, orientation: "landscape", lowLatency: true,
  tenBit: false, controllerLayoutId: "default-xbox",
};

function stats(over: Partial<Stats>): Stats {
  return {
    side: "client", fps: 60, encodeMs: 4, decodeMs: 8, e2eMs: 20,
    bitrateKbps: 30000, packetLossPct: 0, usbThroughputKbps: 200000,
    rttMs: 5, battery: { level: 0.8, tempC: 35, charging: true }, tempWarn: false,
    ...over,
  };
}

/** A clock that advances 2s per sample so the 1s change cooldown elapses. */
function advancingClock() {
  let t = 0;
  return () => (t += 2000);
}

test("upgrades bitrate when there is headroom", () => {
  const c = new AdaptiveQualityController({ ...base }, DEFAULT_TUNING, advancingClock());
  let last = c.config;
  for (let i = 0; i < DEFAULT_TUNING.requiredStableSamples; i++) {
    last = c.update(stats({ e2eMs: 15, usbThroughputKbps: 200000 })).config;
  }
  assert.ok(last.bitrateKbps > base.bitrateKbps, `expected upgrade, got ${last.bitrateKbps}`);
});

test("downgrades bitrate when latency/ loss is high", () => {
  const c = new AdaptiveQualityController({ ...base }, DEFAULT_TUNING, advancingClock());
  let last = c.config;
  for (let i = 0; i < DEFAULT_TUNING.requiredStableSamples; i++) {
    last = c.update(stats({ e2eMs: 80, packetLossPct: 4 })).config;
  }
  assert.ok(last.bitrateKbps < base.bitrateKbps, `expected downgrade, got ${last.bitrateKbps}`);
});

test("sheds resolution at the bitrate floor under sustained pressure", () => {
  const tuning: AdaptiveTuning = { ...DEFAULT_TUNING, minBitrateKbps: 4000, requiredStableSamples: 1 };
  const c = new AdaptiveQualityController({ ...base, bitrateKbps: 4000 }, tuning, advancingClock());
  const r = c.update(stats({ e2eMs: 120, packetLossPct: 6 }));
  assert.equal(r.config.width, 1600);
  assert.equal(r.config.height, 900);
});

test("thermal critical immediately caps fps and resolution", () => {
  const c = new AdaptiveQualityController({ ...base }, DEFAULT_TUNING, () => 0);
  const r = c.update(stats({ battery: { level: 0.5, tempC: 48, charging: false } }));
  assert.equal(r.config.fps, 30);
  assert.equal(r.config.width, 1600);
});

test("respects cooldown between changes", () => {
  let t = 0;
  const c = new AdaptiveQualityController({ ...base }, DEFAULT_TUNING, () => t);
  c.update(stats({ e2eMs: 15 }));
  t = 100; // < 1000ms cooldown
  const r = c.update(stats({ e2eMs: 15 }));
  assert.equal(r.changed, false);
});

test("never exceeds throughput-derived ceiling", () => {
  const c = new AdaptiveQualityController({ ...base }, DEFAULT_TUNING, advancingClock());
  for (let i = 0; i < 30; i++) c.update(stats({ e2eMs: 10, usbThroughputKbps: 20000 }));
  assert.ok(c.config.bitrateKbps <= 20000 * DEFAULT_TUNING.throughputSafety + 1,
    `bitrate ${c.config.bitrateKbps} exceeded ceiling`);
});
