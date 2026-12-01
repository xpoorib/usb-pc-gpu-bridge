/**
 * Reconnection policy + state machine.
 *
 * Implements exponential backoff with full jitter, a maximum attempt budget,
 * and a "session keep-warm" window so a quick USB blip does not force a full
 * re-pair. Fully deterministic given a clock + RNG for easy testing.
 */

export interface ReconnectOptions {
  baseMs: number;
  maxMs: number;
  maxAttempts: number;
  /** Keep the host-side session warm for this long after disconnect. */
  resumeGraceMs: number;
  jitter: () => number; // returns [0,1)
}

export const DEFAULT_RECONNECT: ReconnectOptions = {
  baseMs: 250,
  maxMs: 8000,
  maxAttempts: 20,
  resumeGraceMs: 8000,
  jitter: Math.random,
};

export type ReconnectPhase = "idle" | "connecting" | "connected" | "retrying" | "exhausted";

export class ReconnectPolicy {
  attempt = 0;
  phase: ReconnectPhase = "idle";
  private lastDisconnectAt = 0;

  constructor(private opts: ReconnectOptions = DEFAULT_RECONNECT) {}

  /** Compute the wait (ms) before the next attempt, or null if exhausted. */
  nextDelay(): number | null {
    if (this.attempt >= this.opts.maxAttempts) {
      this.phase = "exhausted";
      return null;
    }
    // Exponential backoff: attempt 1 => base, attempt 2 => base*2, ...
    const exp = Math.min(this.opts.maxMs, this.opts.baseMs * 2 ** (this.attempt - 1));
    return Math.round(exp * this.opts.jitter());
  }

  /** Record that an attempt is being made. */
  onAttempt(): void {
    this.attempt++;
    this.phase = this.attempt === 1 ? "connecting" : "retrying";
  }

  /** Connection succeeded. */
  onConnected(): void {
    this.attempt = 0;
    this.phase = "connected";
  }

  /** Connection failed (or dropped). Returns the recommended wait. */
  onFailure(nowMs: number): number | null {
    this.lastDisconnectAt = nowMs;
    const delay = this.nextDelay();
    if (delay === null) this.phase = "exhausted";
    return delay;
  }

  /** Whether the host should keep the previous session warm for reconnect. */
  isSessionWarm(nowMs: number): boolean {
    return nowMs - this.lastDisconnectAt <= this.opts.resumeGraceMs;
  }

  reset(): void {
    this.attempt = 0;
    this.phase = "idle";
    this.lastDisconnectAt = 0;
  }
}
