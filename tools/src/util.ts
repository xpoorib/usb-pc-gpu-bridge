import { type Frame, type MessageTypeValue, FrameDecoder } from "./protocol.js";
import type { Transport } from "./transport.js";

export function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

/** Resolve with the next frame of the requested type, or reject on timeout. */
export function waitForMessage(
  transport: Transport,
  type: MessageTypeValue,
  timeoutMs = 5000,
): Promise<Frame> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      transport.offMessage(handler);
      reject(new Error(`timed out waiting for message type ${type}`));
    }, timeoutMs);
    const handler = (f: Frame) => {
      if (f.type === type) {
        clearTimeout(timer);
        transport.offMessage(handler);
        resolve(f);
      }
    };
    transport.onMessage(handler);
  });
}

export { FrameDecoder };
