import { test } from "node:test";
import assert from "node:assert/strict";
import {
  makeProfile,
  validateProfile,
  defaultControllerLayout,
  withQuality,
} from "../src/profile.js";

test("makeProfile builds a valid balanced profile", () => {
  const p = makeProfile({
    id: "p1",
    name: "CS2",
    gameId: "steam:730",
    launch: { type: "steam", target: "steam:730", closeOnStop: true },
  });
  assert.equal(validateProfile(p).length, 0);
  assert.equal(p.config.codec, "hevc");
  assert.equal(p.config.width, 1920);
});

test("default controller layout stays within safe area", () => {
  const l = defaultControllerLayout();
  for (const b of l.buttons) {
    assert.ok(b.x >= 0 && b.x <= 1 && b.y >= 0 && b.y <= 1, `button ${b.id}`);
  }
  for (const s of l.sticks) {
    assert.ok(s.deadZone >= 0 && s.deadZone <= 1, `stick ${s.id}`);
  }
});

test("validation catches out-of-range bitrate and bad codec", () => {
  const p = makeProfile({
    id: "p2", name: "bad", launch: { type: "exe", target: "x", closeOnStop: true },
  });
  p.config.bitrateKbps = 999999;
  (p.config as unknown as { codec: string }).codec = "vp9";
  const errs = validateProfile(p);
  assert.ok(errs.some((e) => e.field === "config.bitrateKbps"));
  assert.ok(errs.some((e) => e.field === "config.codec"));
});

test("validation requires a launch target", () => {
  const p = makeProfile({
    id: "p3", name: "no-target", launch: { type: "exe", target: "  ", closeOnStop: true },
  });
  assert.ok(validateProfile(p).some((e) => e.field === "launch.target"));
});

test("withQuality swaps preset and preserves overrides", () => {
  const p = makeProfile({
    id: "p4", name: "q", launch: { type: "emu", target: "a", closeOnStop: true },
  });
  const q = withQuality(p, "performance", { width: 1024, height: 576 });
  assert.equal(q.config.width, 1024);
  assert.equal(q.config.height, 576);
  assert.equal(q.config.fps, 60); // from performance preset
});
