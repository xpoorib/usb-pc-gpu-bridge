/**
 * USB PC GPU Bridge — shared wire protocol (TypeScript reference).
 *
 * This module is the single source of truth for framing + message schemas
 * used by the C#, Kotlin, and TypeScript implementations. It is intentionally
 * dependency-free so it can run in Node, the browser, or be ported 1:1.
 */

export const MAGIC = Buffer.from([0x42, 0x52, 0x47, 0x31]); // "BRG1"
export const PROTOCOL_VERSION = 1;
export const MAX_PAYLOAD = 16 * 1024 * 1024; // 16 MiB hard cap

export const MessageType = {
  HELLO: 1,
  AUTH: 2,
  HOST_INFO: 3,
  CLIENT_INFO: 4,
  STREAM_CONFIG: 5,
  CONTROL: 6,
  VIDEO_FRAME: 7,
  AUDIO_FRAME: 8,
  INPUT_EVENT: 9,
  INPUT_ACK: 10,
  PING: 11,
  PONG: 12,
  STATS: 13,
  ERROR: 14,
  DISCONNECT: 15,
} as const;
export type MessageTypeName = keyof typeof MessageType;
export type MessageTypeValue = (typeof MessageType)[MessageTypeName];

export const Codec = { H264: 1, HEVC: 2, AV1: 3 } as const;
export const AudioCodec = { OPUS: 1, AAC: 2, PCM: 3 } as const;

export const VideoFlags = { LAST_FRAGMENT: 1, FRAGMENTED: 2 } as const;

export type JsonObject = Record<string, unknown>;

export interface Hello {
  deviceId: string;
  appVersion: string;
  protocolVersion: number;
  pairing: boolean;
  capabilities: { usbTether: boolean; aoa: boolean };
}

export type AuthReason = "ok" | "bad-pin" | "bad-token" | "revoked";
export interface Auth {
  deviceId: string;
  token?: string;
  pinProof?: string;
  nonce?: string;
  ok?: boolean;
  deviceToken?: string;
  reason?: AuthReason;
}

export interface GameEntry {
  id: string;
  name: string;
  type: "steam" | "epic" | "emu" | "exe" | "custom";
  defaultProfile?: Partial<StreamConfig>;
}

export interface HostInfo {
  hostName: string;
  gpu: { vendor: string; name: string; encoders: string[] };
  encoders: string[];
  audio: { sampleRates: number[]; codecs: string[] };
  maxBitrateKbps: number;
  games: GameEntry[];
  usb: { interface: string; throughputKbps: number };
}

export interface ClientInfo {
  model: string;
  androidSdk: number;
  screen: { width: number; height: number; refreshHz: number; density: number };
  decoders: string[];
  sensors: { gyro: boolean; accel: boolean; bluetooth: boolean };
  audio: { sampleRates: number[]; codecs: string[] };
  features: {
    virtualGamepad: boolean;
    peripheralGamepad: boolean;
    micPassthrough: boolean;
  };
}

export type Orientation = "landscape" | "portrait";
export interface StreamConfig {
  width: number;
  height: number;
  fps: number;
  bitrateKbps: number;
  codec: "h264" | "hevc" | "av1";
  audioCodec: "opus" | "aac" | "pcm";
  audioSampleRate: number;
  audioChannels: number;
  micPassthrough: boolean;
  orientation: Orientation;
  lowLatency: boolean;
  tenBit: boolean;
  controllerLayoutId: string;
}

export type ControlAction =
  | "start"
  | "stop"
  | "pause"
  | "resume"
  | "quality"
  | "pair-pin"
  | "pair-cancel";
export interface Control {
  action: ControlAction;
  pin?: string;
  quality?: Partial<StreamConfig>;
}

export type InputKind = "touch" | "mouse" | "key" | "gamepad" | "gyro" | "battery";
export interface InputEvent {
  id: string;
  ts: number;
  seq: number;
  kind: InputKind;
  data: JsonObject;
}
export interface InputAck {
  id: string;
  ok: boolean;
}
export interface Ping {
  t0: number;
  seq: number;
}
export interface Pong {
  t0: number;
  seq: number;
}
export interface Stats {
  side: "client" | "host";
  fps: number;
  encodeMs: number;
  decodeMs: number;
  e2eMs: number;
  bitrateKbps: number;
  packetLossPct: number;
  usbThroughputKbps: number;
  rttMs: number;
  battery: { level: number; tempC: number; charging: boolean };
  tempWarn: boolean;
}
export interface ErrorMsg {
  code: string;
  message: string;
  recoverable: boolean;
}
export interface Disconnect {
  reason: string;
  reconnect: boolean;
}

/** A fully framed message ready to write to the socket. */
export interface Frame {
  type: MessageTypeValue;
  encrypted: boolean;
  payload: Buffer;
}

/** Encode a frame to bytes. */
export function encodeFrame(frame: Frame): Buffer {
  if (frame.payload.length > MAX_PAYLOAD) {
    throw new Error(`payload ${frame.payload.length} exceeds max ${MAX_PAYLOAD}`);
  }
  const out = Buffer.allocUnsafe(11 + frame.payload.length);
  MAGIC.copy(out, 0);
  out.writeUInt8(PROTOCOL_VERSION, 4);
  out.writeUInt8(frame.encrypted ? 1 : 0, 5);
  out.writeUInt8(frame.type, 6);
  out.writeUInt32BE(frame.payload.length, 7);
  frame.payload.copy(out, 11);
  return out;
}

/** Encode an arbitrary object as a JSON control message. */
export function encodeJson(type: MessageTypeValue, obj: object, encrypted = false): Buffer {
  return encodeFrame({ type, encrypted, payload: Buffer.from(JSON.stringify(obj), "utf8") });
}

/** Pack a VideoFrame header + encoded bytes. */
export function packVideoFrame(p: {
  frameIndex: number;
  width: number;
  height: number;
  codec: number;
  ftype: number; // 1 = IDR/key, 0 = inter
  pts: number;
  dts: number;
  durationMs: number;
  flags: number;
  data: Buffer;
}): Buffer {
  const header = Buffer.allocUnsafe(24);
  header.writeUInt32BE(p.frameIndex >>> 0, 0);
  header.writeUInt16BE(p.width & 0xffff, 4);
  header.writeUInt16BE(p.height & 0xffff, 6);
  header.writeUInt8(p.codec & 0xff, 8);
  header.writeUInt8(p.ftype & 0xff, 9);
  header.writeUInt32BE(p.pts >>> 0, 10);
  header.writeUInt32BE(p.dts >>> 0, 14);
  header.writeUInt16BE(p.durationMs & 0xffff, 18);
  header.writeUInt8(p.flags & 0xff, 20);
  header.writeUInt8(0, 21);
  return Buffer.concat([header, p.data]);
}

/** Parse a VideoFrame buffer into a typed object. */
export function unpackVideoFrame(buf: Buffer): {
  frameIndex: number;
  width: number;
  height: number;
  codec: number;
  ftype: number;
  pts: number;
  dts: number;
  durationMs: number;
  flags: number;
  data: Buffer;
} {
  if (buf.length < 24) throw new Error("video frame too short");
  return {
    frameIndex: buf.readUInt32BE(0),
    width: buf.readUInt16BE(4),
    height: buf.readUInt16BE(6),
    codec: buf.readUInt8(8),
    ftype: buf.readUInt8(9),
    pts: buf.readUInt32BE(10),
    dts: buf.readUInt32BE(14),
    durationMs: buf.readUInt16BE(18),
    flags: buf.readUInt8(20),
    data: buf.subarray(24),
  };
}

/** Pack an AudioFrame header + encoded bytes. */
export function packAudioFrame(p: {
  codec: number;
  channels: number;
  sampleRate: number;
  pts: number;
  data: Buffer;
}): Buffer {
  const header = Buffer.allocUnsafe(12);
  header.writeUInt16BE(p.codec & 0xffff, 0);
  header.writeUInt16BE(p.channels & 0xffff, 2);
  header.writeUInt32BE(p.sampleRate >>> 0, 4);
  header.writeUInt32BE(p.pts >>> 0, 8);
  return Buffer.concat([header, p.data]);
}

export function unpackAudioFrame(buf: Buffer): {
  codec: number;
  channels: number;
  sampleRate: number;
  pts: number;
  data: Buffer;
} {
  if (buf.length < 12) throw new Error("audio frame too short");
  return {
    codec: buf.readUInt16BE(0),
    channels: buf.readUInt16BE(2),
    sampleRate: buf.readUInt32BE(4),
    pts: buf.readUInt32BE(8),
    data: buf.subarray(12),
  };
}

/**
 * Incremental, allocation-friendly frame decoder for TCP streams where bytes
 * arrive in arbitrary chunks. Feed it every chunk; it invokes `onFrame` for
 * each complete frame.
 */
export class FrameDecoder {
  private buf = Buffer.alloc(0);
  constructor(private readonly onFrame: (frame: Frame) => void) {}

  feed(chunk: Buffer): void {
    this.buf = this.buf.length === 0 ? chunk : (Buffer.concat([this.buf, chunk]) as unknown as Buffer);
    for (;;) {
      if (this.buf.length < 11) return;
      if (this.buf[0] !== MAGIC[0] || this.buf[1] !== MAGIC[1] || this.buf[2] !== MAGIC[2] || this.buf[3] !== MAGIC[3]) {
        throw new Error("bad magic — stream desynchronized");
      }
      const version = this.buf.readUInt8(4);
      if (version !== PROTOCOL_VERSION) {
        throw new Error(`unsupported protocol version ${version}`);
      }
      const encrypted = this.buf.readUInt8(5) === 1;
      const type = this.buf.readUInt8(6) as MessageTypeValue;
      const len = this.buf.readUInt32BE(7);
      if (len > MAX_PAYLOAD) throw new Error(`payload ${len} exceeds max`);
      if (this.buf.length < 11 + len) return; // wait for full payload
      const payload = Buffer.from(this.buf.subarray(11, 11 + len)) as unknown as Buffer;
      this.buf = Buffer.from(this.buf.subarray(11 + len)) as unknown as Buffer;
      this.onFrame({ type, encrypted, payload });
    }
  }

  /** Parse a JSON control payload. */
  static parseJson<T = JsonObject>(payload: Buffer): T {
    return JSON.parse(payload.toString("utf8")) as T;
  }
}
