import { test } from "node:test";
import assert from "node:assert/strict";
import { ReconnectPolicy, DEFAULT_RECONNECT } from "../src/reconnect.js";

test("backoff grows exponentially then caps", () => {
  const p = new ReconnectPolicy({ ...DEFAULT_RECONNECT, jitter: () => 0.5 });
  p.onAttempt();
  const d1 = p.nextDelay();
  p.onAttempt();
  const d2 = p.nextDelay();
  assert.equal(d1, 125); // 250 * 2^0 * 0.5
  assert.equal(d2, 250); // 250 * 2^1 * 0.5
  assert.ok(d2 > d1);
});

test("exhausts after maxAttempts", () => {
  const p = new ReconnectPolicy({ ...DEFAULT_RECONNECT, maxAttempts: 3, jitter: () => 0 });
  for (let i = 0; i < 3; i++) { p.onAttempt(); const d = p.nextDelay(); if (d === null) break; }
  p.onAttempt();
  const d = p.nextDelay();
  assert.equal(d, null);
  assert.equal(p.phase, "exhausted");
});

test("session stays warm within grace window", () => {
  const p = new ReconnectPolicy({ ...DEFAULT_RECONNECT, resumeGraceMs: 8000, jitter: () => 0 });
  const now = 1000;
  p.onFailure(now);
  assert.equal(p.isSessionWarm(now + 1000), true);
  assert.equal(p.isSessionWarm(now + 9000), false);
});

test("reset returns to idle", () => {
  const p = new ReconnectPolicy(DEFAULT_RECONNECT);
  p.onAttempt();
  p.onAttempt();
  p.reset();
  assert.equal(p.attempt, 0);
  assert.equal(p.phase, "idle");
});
