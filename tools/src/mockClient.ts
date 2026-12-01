/**
 * Reference client behaviour (runnable over any Transport). Mirrors what the
 * Android app does: handshake (with interactive PIN if unpaired), negotiate,
 * acknowledge stream start, send input + telemetry, answer pings, teardown.
 */

import {
  MessageType,
  FrameDecoder,
  type ClientInfo,
  type StreamConfig,
  type Stats,
} from "./protocol.js";
import type { Transport } from "./transport.js";
import { waitForMessage } from "./util.js";
import { clientHandshake, clientNegotiate } from "./session.js";

export const SAMPLE_CLIENT_INFO: ClientInfo = {
  model: "Pixel 8 Pro",
  androidSdk: 34,
  screen: { width: 1080, height: 2400, refreshHz: 120, density: 420 },
  decoders: ["hevc", "h264", "av1"],
  sensors: { gyro: true, accel: true, bluetooth: true },
  audio: { sampleRates: [48000], codecs: ["opus", "aac"] },
  features: { virtualGamepad: true, peripheralGamepad: true, micPassthrough: true },
};

export function sampleStats(side: "client" | "host"): Stats {
  return {
    side,
    fps: 60,
    encodeMs: 4.1,
    decodeMs: 8.3,
    e2eMs: 22.0,
    bitrateKbps: 39500,
    packetLossPct: 0.0,
    usbThroughputKbps: 120000,
    rttMs: 6.0,
    battery: { level: 0.82, tempC: 34.5, charging: true },
    tempWarn: false,
  };
}

export interface ClientRunSummary {
  deviceToken?: string;
  paired: boolean;
  config: StreamConfig;
}

export async function runClient(
  transport: Transport,
  opts: {
    deviceId: string;
    appVersion: string;
    storedToken?: string;
    promptPin: () => Promise<string>;
    clientInfo?: ClientInfo;
    proposedConfig?: StreamConfig;
  },
): Promise<ClientRunSummary> {
  const hs = await clientHandshake(transport, {
    deviceId: opts.deviceId,
    appVersion: opts.appVersion,
    storedToken: opts.storedToken,
    promptPin: opts.promptPin,
  });
  const proposed = opts.proposedConfig ?? {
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
  };
  const config = await clientNegotiate(transport, opts.clientInfo ?? SAMPLE_CLIENT_INFO, proposed);

  await waitForMessage(transport, MessageType.CONTROL);
  transport.sendJson(MessageType.INPUT_EVENT, {
    id: "u1",
    ts: Date.now(),
    seq: 1,
    kind: "touch",
    data: { pointerId: 0, x: 0.5, y: 0.5, action: "down", pressure: 1 },
  });
  transport.sendJson(MessageType.STATS, sampleStats("client"));

  // Answer pings for the lifetime of the session.
  transport.onMessage((f) => {
    if (f.type === MessageType.PING) {
      const p = FrameDecoder.parseJson<{ t0: number; seq: number }>(f.payload);
      transport.sendJson(MessageType.PONG, { t0: p.t0, seq: p.seq });
    }
  });

  await waitForMessage(transport, MessageType.DISCONNECT);
  return { deviceToken: hs.deviceToken, paired: hs.paired, config };
}
