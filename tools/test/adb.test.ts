import { test } from "node:test";
import assert from "node:assert/strict";
import { Adb } from "../src/adb.js";

const DEVICES_OUT = [
  "* daemon not running; starting now at tcp:5037",
  "* daemon started successfully",
  "List of devices attached",
  "serial1\tdevice product:raven model:Pixel_6 device:raven",
  "serial2\tunauthorized",
  "emulator-5554\toffline",
  "",
].join("\n");

test("parses adb devices -l output", () => {
  const devs = Adb.parseDevices(DEVICES_OUT);
  assert.equal(devs.length, 3);
  const d1 = devs[0];
  assert.equal(d1.serial, "serial1");
  assert.equal(d1.state, "device");
  assert.equal(d1.model, "Pixel_6");
  assert.equal(d1.usb, true);
  assert.equal(devs[1].state, "unauthorized");
  assert.equal(devs[2].serial, "emulator-5554");
});

test("reverse command targets the right serial and ports", () => {
  const adb = new Adb();
  assert.deepEqual(adb.reverseCommand("serial1", 7890), [
    "adb", "-s", "serial1", "reverse", "tcp:7890", "tcp:7890",
  ]);
  assert.deepEqual(adb.reverseRemoveCommand("serial1", 7890), [
    "adb", "-s", "serial1", "reverse", "--remove", "tcp:7890",
  ]);
});

test("tether + install + start commands", () => {
  const adb = new Adb();
  assert.deepEqual(adb.enableTetherCommand("serial1"), [
    "adb", "-s", "serial1", "shell", "svc", "usb", "setFunctions", "rndis",
  ]);
  assert.deepEqual(adb.installCommand("serial1", "/tmp/app.apk"), [
    "adb", "-s", "serial1", "install", "-r", "-g", "/tmp/app.apk",
  ]);
  assert.deepEqual(adb.startAppCommand("serial1", "app.bridge", ".MainActivity"), [
    "adb", "-s", "serial1", "shell", "am", "start", "-n", "app.bridge/.MainActivity",
  ]);
});
