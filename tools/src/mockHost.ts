/**
 * Reference host behaviour (runnable over any Transport). Used by the demo and
 * by integration tests to exercise the full handshake → negotiate → stream →
 * input → teardown flow without real GPU hardware.
 */

import {
  MessageType,
  FrameDecoder,
  packVideoFrame,
  type HostInfo,
  type StreamConfig,
} from "./protocol.js";
import type { Transport } from "./transport.js";
import { waitForMessage } from "./util.js";
import { hostHandshake, hostNegotiate, type HostHandshakeOpts } from "./session.js";

export function codecNameToInt(codec: string): number {
  return codec === "hevc" ? 2 : codec === "av1" ? 3 : 1;
}

export const SAMPLE_HOST_INFO: HostInfo = {
  hostName: "GAMING-PC",
  gpu: { vendor: "nvidia", name: "RTX 4070", encoders: ["nvenc", "hevc", "av1"] },
  encoders: ["nvenc", "amf", "qsv", "ffmpeg-sw"],
  audio: { sampleRates: [48000], codecs: ["opus", "aac"] },
  maxBitrateKbps: 120000,
  games: [
    {
      id: "steam:730",
      name: "Counter-Strike 2",
      type: "steam",
      defaultProfile: { width: 1920, height: 1080, fps: 60, bitrateKbps: 40000, codec: "hevc" },
    },
  ],
  usb: { interface: "rndis", throughputKbps: 380000 },
};

export interface HostRunSummary {
  deviceId: string;
  paired: boolean;
  client: unknown;
  config: StreamConfig;
  inputReceived: unknown;
  statsReceived: boolean;
}

export async function runHost(
  transport: Transport,
  opts: HostHandshakeOpts & { frames?: number } = { hostInfo: SAMPLE_HOST_INFO, knownTokens: new Set() },
): Promise<HostRunSummary> {
  const hs = await hostHandshake(transport, opts);
  const { client, config } = await hostNegotiate(transport, (_c, proposed) => proposed);
  transport.sendJson(MessageType.CONTROL, { action: "start" });

  const frames = opts.frames ?? 1;
  for (let i = 0; i < frames; i++) {
    const vf = packVideoFrame({
      frameIndex: i,
      width: config.width,
      height: config.height,
      codec: codecNameToInt(config.codec),
      ftype: i === 0 ? 1 : 0,
      pts: i * 16,
      dts: i * 16,
      durationMs: 16,
      flags: 0,
      data: Buffer.from([0xaa, 0xbb, 0xcc, i & 0xff]),
    });
    transport.send({ type: MessageType.VIDEO_FRAME, encrypted: false, payload: vf });
  }

  const inputFrame = await waitForMessage(transport, MessageType.INPUT_EVENT);
  const statsFrame = await waitForMessage(transport, MessageType.STATS);
  transport.sendJson(MessageType.PING, { t0: Date.now(), seq: 1 });
  await waitForMessage(transport, MessageType.PONG).catch(() => undefined);
  transport.sendJson(MessageType.DISCONNECT, { reason: "demo", reconnect: false });

  return {
    deviceId: hs.deviceId,
    paired: hs.paired,
    client,
    config,
    inputReceived: FrameDecoder.parseJson(inputFrame.payload),
    statsReceived: !!statsFrame,
  };
}
