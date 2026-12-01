import { test } from "node:test";
import assert from "node:assert/strict";
import net from "node:net";
import { LoopbackTransport, TcpTransport } from "../src/transport.js";
import { runHost, SAMPLE_HOST_INFO } from "../src/mockHost.js";
import { runClient } from "../src/mockClient.js";

test("full handshake + negotiate + stream over loopback", async () => {
  const hostT = new LoopbackTransport();
  const clientT = new LoopbackTransport();
  hostT.link(clientT);

  let pin = "";
  const hostDone = runHost(hostT, {
    hostInfo: SAMPLE_HOST_INFO,
    knownTokens: new Set<string>(),
    onPin: (p) => { pin = p; },
  });
  const clientDone = runClient(clientT, {
    deviceId: "android-loop",
    appVersion: "1.0.0",
    promptPin: async () => pin,
  });

  const [host, client] = await Promise.all([hostDone, clientDone]);
  assert.equal(host.paired, false);
  assert.equal(client.paired, false);
  assert.equal(client.deviceToken !== undefined, true);
  assert.ok((host as { inputReceived: unknown }).inputReceived);
  assert.deepEqual(host.config, client.config);
  hostT.close();
  clientT.close();
});

test("reconnect uses the persisted token (no new PIN)", async () => {
  const hostT = new LoopbackTransport();
  const clientT = new LoopbackTransport();
  hostT.link(clientT);
  const knownTokens = new Set<string>();

  let pin = "";
  const [firstHost, client1] = await Promise.all([
    runHost(hostT, {
      hostInfo: SAMPLE_HOST_INFO, knownTokens, onPin: (p) => { pin = p; },
    }),
    runClient(clientT, {
      deviceId: "android-re", appVersion: "1.0.0", promptPin: async () => pin,
    }),
  ]);
  assert.equal(firstHost.paired, false);
  assert.ok(client1.deviceToken);

  // New transports (simulating a fresh USB connection) but same token.
  const hostT2 = new LoopbackTransport();
  const clientT2 = new LoopbackTransport();
  hostT2.link(clientT2);
  let pairedWithPin = false;
  const host2 = runHost(hostT2, {
    hostInfo: SAMPLE_HOST_INFO, knownTokens, onPin: () => { pairedWithPin = true; },
  });
  const client2 = runClient(clientT2, {
    deviceId: "android-re", appVersion: "1.0.0",
    storedToken: client1.deviceToken, promptPin: async () => { throw new Error("should not prompt"); },
  });
  await Promise.all([host2, client2]);
  assert.equal(pairedWithPin, false, "second connection should not require a PIN");
});

test("full session over real TCP sockets", { timeout: 20000 }, async () => {
  const server = net.createServer();
  let pin = "";
  let hostSocket: net.Socket | undefined;
  let hostTransport: TcpTransport | undefined;
  let hostPromise: Promise<unknown> = Promise.resolve();
  server.on("connection", (sock) => {
    hostSocket = sock;
    hostTransport = new TcpTransport(sock);
    hostPromise = runHost(hostTransport, {
      hostInfo: SAMPLE_HOST_INFO, knownTokens: new Set<string>(), onPin: (p) => { pin = p; },
    }).catch((e) => { throw e; });
  });
  await new Promise<void>((res) => server.listen(0, "127.0.0.1", () => res()));
  const addr = server.address() as net.AddressInfo;

  const sock = net.connect(addr.port, "127.0.0.1");
  await new Promise<void>((res, rej) => {
    sock.once("connect", () => res());
    sock.once("error", rej);
  });

  const client = new TcpTransport(sock);
  const cr = await runClient(client, {
    deviceId: "android-tcp", appVersion: "1.0.0", promptPin: async () => pin,
  });
  const hr = (await hostPromise) as { paired: boolean; inputReceived: unknown };

  assert.equal(hr.paired, false);
  assert.equal(cr.paired, false);
  assert.ok(hr.inputReceived);

  client.close();
  hostTransport?.close();
  hostSocket?.destroy();
  sock.destroy();
  await new Promise<void>((res) => server.close(() => res()));
});
