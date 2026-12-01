/**
 * Pairing handshake + stream negotiation shared by host and client. Kept
 * transport-agnostic so it can run over LoopbackTransport (tests) or a real
 * USB tunnel.
 */

import { createHmac, randomBytes, randomInt } from "node:crypto";
import {
  MessageType,
  FrameDecoder,
  type Hello,
  type Auth,
  type HostInfo,
  type ClientInfo,
  type StreamConfig,
} from "./protocol.js";
import type { Transport } from "./transport.js";
import { waitForMessage } from "./util.js";

export interface PairedDevice {
  deviceId: string;
  deviceToken: string;
}

export function generatePin(): string {
  return String(randomInt(0, 1_000_000)).padStart(6, "0");
}

function pinProof(pin: string, nonce: string, deviceId: string): string {
  return createHmac("sha256", deviceId).update(`${pin}${nonce}`).digest("hex");
}

export interface HostHandshakeOpts {
  hostInfo: HostInfo;
  knownTokens: Set<string>;
  /** Called when a fresh pairing PIN must be shown to the user. */
  onPin?: (pin: string) => void;
}

export async function hostHandshake(
  transport: Transport,
  opts: HostHandshakeOpts,
): Promise<{ deviceId: string; paired: boolean }> {
  const helloFrame = await waitForMessage(transport, MessageType.HELLO);
  const hello = FrameDecoder.parseJson<Hello>(helloFrame.payload);
  transport.sendJson(MessageType.HELLO, {
    deviceId: "host",
    appVersion: "1.0.0",
    protocolVersion: 1,
    pairing: false,
    capabilities: { usbTether: true, aoa: false },
  });

  const authFrame = await waitForMessage(transport, MessageType.AUTH);
  const auth = FrameDecoder.parseJson<Auth>(authFrame.payload);

  if (auth.token && opts.knownTokens.has(auth.token)) {
    transport.sendJson(MessageType.AUTH, {
      deviceId: auth.deviceId,
      ok: true,
      reason: "ok",
      deviceToken: auth.token,
    });
    transport.sendJson(MessageType.HOST_INFO, opts.hostInfo);
    return { deviceId: auth.deviceId, paired: true };
  }

  // New device → interactive pairing.
  const pin = generatePin();
  const nonce = randomBytes(16).toString("hex");
  opts.onPin?.(pin);
  transport.sendJson(MessageType.AUTH, {
    deviceId: auth.deviceId,
    nonce,
    ok: false,
    reason: "bad-token",
  });

  const auth2Frame = await waitForMessage(transport, MessageType.AUTH);
  const auth2 = FrameDecoder.parseJson<Auth>(auth2Frame.payload);
  const expected = pinProof(pin, nonce, auth.deviceId);
  if (auth2.pinProof !== expected) {
    transport.sendJson(MessageType.AUTH, { deviceId: auth.deviceId, ok: false, reason: "bad-pin" });
    throw new Error("pairing failed: PIN mismatch");
  }
  const deviceToken = randomBytes(32).toString("hex");
  opts.knownTokens.add(deviceToken);
  transport.sendJson(MessageType.AUTH, { deviceId: auth.deviceId, ok: true, deviceToken, reason: "ok" });
  transport.sendJson(MessageType.HOST_INFO, opts.hostInfo);
  return { deviceId: auth.deviceId, paired: false };
}

export interface ClientHandshakeOpts {
  deviceId: string;
  appVersion: string;
  storedToken?: string;
  /** Prompt the user for the 6-digit PIN shown on the host. */
  promptPin: () => Promise<string>;
}

export async function clientHandshake(
  transport: Transport,
  opts: ClientHandshakeOpts,
): Promise<{ deviceToken?: string; paired: boolean }> {
  transport.sendJson(MessageType.HELLO, {
    deviceId: opts.deviceId,
    appVersion: opts.appVersion,
    protocolVersion: 1,
    pairing: !opts.storedToken,
    capabilities: { usbTether: true, aoa: false },
  });
  // Host echoes HELLO.
  await waitForMessage(transport, MessageType.HELLO);

  transport.sendJson(MessageType.AUTH, {
    deviceId: opts.deviceId,
    token: opts.storedToken,
  });
  const authFrame = await waitForMessage(transport, MessageType.AUTH);
  const auth = FrameDecoder.parseJson<Auth>(authFrame.payload);

  if (auth.ok && (auth.deviceToken || auth.token)) {
    // Already paired.
    await waitForMessage(transport, MessageType.HOST_INFO);
    return { deviceToken: (auth.deviceToken ?? auth.token)!, paired: true };
  }
  if (!auth.nonce) throw new Error("host rejected token but sent no pairing nonce");

  const pin = await opts.promptPin();
  transport.sendJson(MessageType.AUTH, {
    deviceId: opts.deviceId,
    pinProof: pinProof(pin, auth.nonce, opts.deviceId),
  });
  const finalFrame = await waitForMessage(transport, MessageType.AUTH);
  const final = FrameDecoder.parseJson<Auth>(finalFrame.payload);
  if (!final.ok || !final.deviceToken) {
    throw new Error(`pairing failed: ${final.reason ?? "unknown"}`);
  }
  await waitForMessage(transport, MessageType.HOST_INFO);
  return { deviceToken: final.deviceToken, paired: false };
}

/** Host decides the final config after receiving client info + proposal. */
export async function hostNegotiate(
  transport: Transport,
  decide: (client: ClientInfo, proposed: StreamConfig) => StreamConfig,
): Promise<{ client: ClientInfo; config: StreamConfig }> {
  const ciFrame = await waitForMessage(transport, MessageType.CLIENT_INFO);
  const client = FrameDecoder.parseJson<ClientInfo>(ciFrame.payload);
  const scFrame = await waitForMessage(transport, MessageType.STREAM_CONFIG);
  const proposed = FrameDecoder.parseJson<StreamConfig>(scFrame.payload);
  const config = decide(client, proposed);
  transport.sendJson(MessageType.STREAM_CONFIG, config);
  return { client, config };
}

/** Client proposes config and returns the host-accepted config. */
export async function clientNegotiate(
  transport: Transport,
  client: ClientInfo,
  proposed: StreamConfig,
): Promise<StreamConfig> {
  transport.sendJson(MessageType.CLIENT_INFO, client);
  transport.sendJson(MessageType.STREAM_CONFIG, proposed);
  const f = await waitForMessage(transport, MessageType.STREAM_CONFIG);
  return FrameDecoder.parseJson<StreamConfig>(f.payload);
}
