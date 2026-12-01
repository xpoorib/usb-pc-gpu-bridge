/**
 * End-to-end demo over real localhost TCP (exercises the exact framing that
 * would cross the USB tunnel). Run with: `npm run demo`.
 */
import net from "node:net";
import { TcpTransport } from "./transport.js";
import { runHost, SAMPLE_HOST_INFO } from "./mockHost.js";
import { runClient } from "./mockClient.js";

async function main(): Promise<void> {
  const PORT = 19090;
  const pinPromise = new Promise<string>((resolve) => {
    (globalThis as unknown as { __resolvePin?: (p: string) => void }).__resolvePin = resolve;
  });

  const server = net.createServer();
  let hostDone: Promise<unknown> = Promise.resolve();
  server.on("connection", (sock) => {
    const t = new TcpTransport(sock);
    hostDone = runHost(t, {
      hostInfo: SAMPLE_HOST_INFO,
      knownTokens: new Set<string>(),
      onPin: (pin) => {
        console.log(`[HOST] Pairing PIN: ${pin}`);
        (globalThis as unknown as { __resolvePin?: (p: string) => void }).__resolvePin?.(pin);
      },
    }).catch((e) => {
      console.error("[HOST] error", e);
    });
  });

  await new Promise<void>((resolve) => server.listen(PORT, "127.0.0.1", () => resolve()));
  console.log(`[demo] host listening on 127.0.0.1:${PORT}`);

  const sock = net.connect(PORT, "127.0.0.1");
  await new Promise<void>((resolve, reject) => {
    sock.once("connect", () => resolve());
    sock.once("error", reject);
  });

  const client = new TcpTransport(sock);
  const clientResult = await runClient(client, {
    deviceId: "android-demo",
    appVersion: "1.0.0",
    promptPin: async () => {
      console.log("[CLIENT] prompting for PIN…");
      return pinPromise;
    },
  });

  const hostResult = (await hostDone) as { deviceId: string; paired: boolean };
  // `paired` = an existing token was accepted; false means a fresh PIN pairing just happened.
  const how = (already: boolean) => (already ? "existing token" : "new PIN pairing");
  console.log(`[demo] handshake ok — host: ${how(hostResult.paired)}, client: ${how(clientResult.paired)}`);
  console.log("[demo] negotiated config:", JSON.stringify(clientResult.config));
  console.log("[demo] OK — protocol round trip completed");

  server.close();
  sock.end();
}

main().catch((e) => {
  console.error(e);
  process.exit(1);
});
