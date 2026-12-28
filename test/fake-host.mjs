#!/usr/bin/env node
// DeepDive fake host — speaks the same NDJSON protocol as host/DeepDiveHost.exe,
// so the bridge and the CLI can be exercised anywhere (no Windows, no screens, no
// real cursor). It never touches the machine: `act` only moves a number.
//
// Deliberate protocol hazards used by the tests:
//   crash  — die without answering (exercises the bridge's restart path)
//   slow   — answer after args.ms (exercises per-request timeouts)
//   event  — push an unsolicited `{"event":"disarmed"}` line before acking
import { createInterface } from "node:readline";

// `node --test` (no path arguments) collects every file under test/ as a test
// file. This helper is not a test: when the runner hands it the child context it
// must exit at once instead of waiting on a stdin the runner never closes.
// bridge.test.mjs deletes NODE_TEST_CONTEXT before it spawns the real fake host.
if (process.env.NODE_TEST_CONTEXT) process.exit(0);

const VERSION = "fake-1.0.0";
const HOTKEY = "ctrl+alt+q";
const SCREEN = { x: 0, y: 0, w: 1920, h: 1080 };
const IMAGE = { w: 640, h: 360 };
// A tiny "JPEG": correct SOI/EOI bytes, nothing else. Enough to check magic numbers.
const JPEG = Buffer.concat([
  Buffer.from([0xff, 0xd8, 0xff, 0xe0]),
  Buffer.from("deepdive-fake-jpeg"),
  Buffer.from([0xff, 0xd9]),
]);
const SLOW = Symbol("slow"); // sentinel: the handler writes its own response later

const state = {
  armed: false,
  armTtlMs: 120000,
  look: 0,
  cursor: { x: 400, y: 300 },
  startedAt: Date.now(),
};

function write(obj) {
  process.stdout.write(JSON.stringify(obj) + "\n");
}

function boom(kind, message) {
  const error = new Error(message);
  error.kind = kind;
  throw error;
}

function foreground() {
  return { title: "DeepDive fake host", process: "node", pid: process.pid };
}

function hello() {
  return {
    version: VERSION,
    platform: "windows",
    pid: process.pid,
    screens: [{ name: "FAKE", x: SCREEN.x, y: SCREEN.y, w: SCREEN.w, h: SCREEN.h, primary: true }],
    virtual: { x: SCREEN.x, y: SCREEN.y, w: SCREEN.w, h: SCREEN.h },
    cursor: { ...state.cursor },
    foreground: foreground(),
    armed: state.armed,
    arm_ttl_ms: state.armTtlMs,
    hotkey: HOTKEY,
  };
}

function look(a) {
  state.look += 1;
  const scale = SCREEN.w / IMAGE.w;
  const skipped = a.skip_if_unchanged === true && state.look > 1;
  return {
    look: state.look,
    changed: !skipped,
    skipped,
    image: {
      w: IMAGE.w,
      h: IMAGE.h,
      bytes: skipped ? 0 : JPEG.length,
      jpeg: skipped ? "" : JPEG.toString("base64"),
    },
    screen: { ...SCREEN },
    scale,
    cursor: {
      x: state.cursor.x,
      y: state.cursor.y,
      ix: Math.round(state.cursor.x / scale),
      iy: Math.round(state.cursor.y / scale),
    },
    foreground: foreground(),
    armed: state.armed,
    ms: 1,
  };
}

function act(a) {
  const dry = a.dry_run === true;
  if (!dry && !state.armed) boom("not_armed", "host is not armed — run `deepdive arm` first");
  const actions = Array.isArray(a.actions) ? a.actions : [];
  const errors = [];
  let performed = 0;
  actions.forEach((action, index) => {
    if (!action || typeof action !== "object" || typeof action.type !== "string") {
      errors.push({ index, message: "action needs a string `type`" });
      return;
    }
    switch (action.type) {
      case "move":
        state.cursor = {
          x: Math.round(Number.isFinite(action.x) ? action.x : state.cursor.x),
          y: Math.round(Number.isFinite(action.y) ? action.y : state.cursor.y),
        };
        performed += 1;
        break;
      case "click":
      case "drag":
      case "scroll":
      case "type":
      case "key":
      case "wait":
        performed += 1; // accepted, never touches the machine
        break;
      default:
        errors.push({ index, message: `unknown action: ${action.type}` });
    }
  });
  return {
    performed,
    dry_run: dry,
    errors,
    cursor: { ...state.cursor },
    armed: state.armed,
    ms: 1,
  };
}

function dispatch(cmd, a, id) {
  switch (cmd) {
    case "hello":
      return hello();
    case "ping":
      return { pong: true, armed: state.armed, uptime_ms: Date.now() - state.startedAt };
    case "look":
      return look(a);
    case "act":
      return act(a);
    case "wait": {
      const timeout = Number.isFinite(a.timeout_ms) ? a.timeout_ms : 8000;
      return { changed: false, waited_ms: timeout, diff_percent: 0 };
    }
    case "arm": {
      const armed = a.armed !== false;
      state.armed = armed;
      state.armTtlMs = Number.isFinite(a.ttl_ms) ? a.ttl_ms : state.armTtlMs;
      return {
        armed,
        ttl_ms: state.armTtlMs,
        hotkey: HOTKEY,
        armed_ms_left: armed ? state.armTtlMs : 0,
      };
    }
    case "disarm":
      state.armed = false;
      return { armed: false };
    case "quit":
      return { bye: true };
    case "event": {
      // Unsolicited event line, then the normal response for this request.
      write({ event: "disarmed", reason: a.reason || "ttl", hotkey: HOTKEY });
      if (a.armed === true) state.armed = false;
      return { emitted: true };
    }
    case "crash":
      // Deliberate: die without answering anything.
      process.exit(3);
      break;
    case "slow": {
      const ms = Number.isFinite(a.ms) ? a.ms : 5000;
      setTimeout(() => {
        write({ id, ok: true, result: { slow: true, ms } });
      }, ms);
      return SLOW;
    }
    default:
      boom("bad_command", `unknown command: ${cmd}`);
  }
}

const rl = createInterface({ input: process.stdin, crlfDelay: Infinity });

rl.on("line", (raw) => {
  const line = raw.trim();
  if (!line) return;
  let req;
  try {
    req = JSON.parse(line);
  } catch (error) {
    write({ id: 0, ok: false, error: { message: `bad json: ${error.message}`, kind: "bad_json" } });
    return;
  }
  const id = req && req.id !== undefined ? req.id : 0;
  const cmd = req && typeof req.cmd === "string" ? req.cmd : "";
  const args = req && req.args && typeof req.args === "object" ? req.args : {};
  let result;
  try {
    result = dispatch(cmd, args, id);
  } catch (error) {
    write({
      id,
      ok: false,
      error: { message: String((error && error.message) || error), kind: (error && error.kind) || "error" },
    });
    return;
  }
  if (result === SLOW) return; // the handler already scheduled its own response
  write({ id, ok: true, result });
  if (cmd === "quit") setImmediate(() => process.exit(0));
});

rl.on("close", () => process.exit(0));
