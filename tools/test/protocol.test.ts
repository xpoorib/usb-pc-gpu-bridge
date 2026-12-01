import { test } from "node:test";
import assert from "node:assert/strict";
import {
  encodeFrame,
  FrameDecoder,
  packVideoFrame,
  unpackVideoFrame,
  packAudioFrame,
  unpackAudioFrame,
  MessageType,
  MAGIC,
} from "../src/protocol.js";

test("frame round-trips through encode/decode", () => {
  const f = encodeFrame({ type: MessageType.STATS, encrypted: false, payload: Buffer.from('{"a":1}') });
  assert.deepEqual(f.subarray(0, 4), MAGIC);
  assert.equal(f.readUInt8(6), MessageType.STATS);
  assert.equal(f.readUInt32BE(7), 7);

  const got: unknown[] = [];
  const dec = new FrameDecoder((fr) => got.push(fr));
  dec.feed(f);
  assert.equal(got.length, 1);
  assert.equal((got[0] as { payload: Buffer }).payload.toString(), '{"a":1}');
});

test("decoder handles byte-by-byte partial delivery", () => {
  const f = encodeFrame({ type: MessageType.PING, encrypted: false, payload: Buffer.from('{"t0":1}') });
  const got: number[] = [];
  const dec = new FrameDecoder((fr) => got.push(fr.type));
  for (const b of f) dec.feed(Buffer.from([b]));
  assert.deepEqual(got, [MessageType.PING]);
});

test("decoder rejects oversized payloads", () => {
  const f = encodeFrame({ type: MessageType.ERROR, encrypted: false, payload: Buffer.alloc(0) });
  f.writeUInt32BE(999_999_999, 7);
  const dec = new FrameDecoder(() => {});
  assert.throws(() => dec.feed(f), /exceeds max/);
});

test("video frame packs and unpacks", () => {
  const data = Buffer.from([0x65, 0x01, 0x02, 0x03]);
  const packed = packVideoFrame({
    frameIndex: 7, width: 1920, height: 1080, codec: 2, ftype: 1,
    pts: 160, dts: 160, durationMs: 16, flags: 0, data,
  });
  const u = unpackVideoFrame(packed);
  assert.equal(u.frameIndex, 7);
  assert.equal(u.width, 1920);
  assert.equal(u.height, 1080);
  assert.equal(u.codec, 2);
  assert.equal(u.ftype, 1);
  assert.deepEqual(Buffer.from(u.data), data);
});

test("audio frame packs and unpacks", () => {
  const data = Buffer.from([9, 8, 7]);
  const packed = packAudioFrame({ codec: 1, channels: 2, sampleRate: 48000, pts: 12, data });
  const u = unpackAudioFrame(packed);
  assert.equal(u.codec, 1);
  assert.equal(u.channels, 2);
  assert.equal(u.sampleRate, 48000);
  assert.deepEqual(Buffer.from(u.data), data);
});
