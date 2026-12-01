/**
 * Transport abstraction used by the reference host/client. The real Windows
 * host and Android client implement the same shape against sockets/ADB
 * tunnels; here we provide a TCP implementation (for the mock harness) and a
 * pure in-memory loopback for unit tests.
 *
 * Contract: `send()` is the ONLY place bytes are serialized. `sendJson()`
 * builds a Frame and delegates to `send()`.
 */

import {
  type Frame,
  type MessageTypeValue,
  FrameDecoder,
  encodeFrame,
} from "./protocol.js";

export type MessageHandler = (frame: Frame) => void;

export interface Transport {
  send(frame: Frame): void;
  sendJson(type: MessageTypeValue, obj: object, encrypted?: boolean): void;
  onMessage(handler: MessageHandler): void;
  offMessage(handler: MessageHandler): void;
  close(): void;
}

function jsonFrame(type: MessageTypeValue, obj: object, encrypted: boolean): Frame {
  return { type, encrypted, payload: Buffer.from(JSON.stringify(obj), "utf8") };
}

/** In-memory full-duplex loopback connecting two peers with no I/O. */
export class LoopbackTransport implements Transport {
  private peer?: LoopbackTransport;
  private handlers: MessageHandler[] = [];
  closed = false;
  readonly tag: string;

  constructor(tag = "loopback") {
    this.tag = tag;
  }

  link(other: LoopbackTransport): void {
    this.peer = other;
    other.peer = this;
  }

  send(frame: Frame): void {
    if (this.closed) throw new Error("transport closed");
    // Deliver on a macrotask (not a microtask) so that, as on a real socket,
    // both peers have finished registering their transient waitForMessage
    // handlers before the frame is processed. Using queueMicrotask here caused
    // races where a reply arrived before the awaiter subscribed.
    const data = Buffer.from(encodeFrame(frame));
    const toTag = this.peer?.tag ?? "none";
    setImmediate(() => {
      if (this.peer && !this.peer.closed) {
        if (process.env.BRG_DEBUG) console.error(`[loop] ${this.tag} -> ${toTag} type=${frame.type}`);
        new FrameDecoder((f) => this.peer!.emit(f)).feed(data);
      }
    });
  }

  sendJson(type: MessageTypeValue, obj: object, encrypted = false): void {
    this.send(jsonFrame(type, obj, encrypted));
  }

  private emit(frame: Frame): void {
    for (const h of this.handlers) h(frame);
  }

  onMessage(handler: MessageHandler): void {
    this.handlers.push(handler);
  }

  offMessage(handler: MessageHandler): void {
    this.handlers = this.handlers.filter((h) => h !== handler);
  }

  close(): void {
    this.closed = true;
    this.peer = undefined;
  }
}

/** TCP transport backed by Node's `net` socket (mock host/client only). */
export class TcpTransport implements Transport {
  private handlers: MessageHandler[] = [];
  private decoder = new FrameDecoder((f) => this.emit(f));

  constructor(private socket: import("net").Socket) {
    this.socket.on("data", (d: Buffer) => this.decoder.feed(d));
  }

  send(frame: Frame): void {
    if (this.socket.destroyed) throw new Error("socket closed");
    this.socket.write(encodeFrame(frame));
  }

  sendJson(type: MessageTypeValue, obj: object, encrypted = false): void {
    this.send(jsonFrame(type, obj, encrypted));
  }

  private emit(frame: Frame): void {
    for (const h of this.handlers) h(frame);
  }

  onMessage(handler: MessageHandler): void {
    this.handlers.push(handler);
  }

  offMessage(handler: MessageHandler): void {
    this.handlers = this.handlers.filter((h) => h !== handler);
  }

  close(): void {
    this.socket.destroy();
  }
}
