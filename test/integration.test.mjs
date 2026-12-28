// Integration against the real native host. Windows only, and only when the exe
// has been built. The single input action allowed here is `move` — this suite
// never clicks, never types, and always puts the cursor back where it was.
import assert from "node:assert/strict";
import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test, { after, before } from "node:test";

import { HostBridge, HostError } from "../lib/bridge.js";

const ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");
const EXE = join(ROOT, "host", "bin", "DeepDiveHost.exe");

const SKIP =
  process.platform === "win32" && existsSync(EXE)
    ? false
    : `needs Windows and a built host (${EXE})`;

let bridge = null;

const call = (cmd, args = {}, timeoutMs = 20000) => bridge.request(cmd, args, { timeoutMs });

function assertCursorAt(cursor, target, message) {
  assert.equal(typeof cursor?.x, "number", `${message}: cursor.x`);
  assert.equal(typeof cursor?.y, "number", `${message}: cursor.y`);
  assert.ok(Math.abs(cursor.x - target.x) <= 1, `${message}: cursor.x ${cursor.x} vs ${target.x}`);
  assert.ok(Math.abs(cursor.y - target.y) <= 1, `${message}: cursor.y ${cursor.y} vs ${target.y}`);
}

// The real cursor is shared with whoever is at the keyboard: a move that lands
// elsewhere is retried (up to 3 times) before it counts as a failure.
async function moveAndConfirm(target, label) {
  let last = null;
  for (let attempt = 0; attempt < 3; attempt += 1) {
    last = await call("act", { actions: [{ type: "move", x: target.x, y: target.y }] });
    assert.equal(last.performed, 1, `${label}: performed`);
    assert.deepEqual(last.errors, [], `${label}: errors`);
    if (Math.abs(last.cursor.x - target.x) <= 1 && Math.abs(last.cursor.y - target.y) <= 1) return last;
    await new Promise((resolve) => setTimeout(resolve, 30));
  }
  assert.fail(
    `${label}: host reported cursor (${last?.cursor?.x},${last?.cursor?.y}) after moving to (${target.x},${target.y})`,
  );
}

before(async () => {
  if (SKIP) return;
  bridge = new HostBridge({ exe: EXE, requestTimeoutMs: 30000 });
});

after(async () => {
  if (bridge) await bridge.close();
});

test("hello reports windows, screens and the panic hotkey", { skip: SKIP }, async () => {
  const hello = await call("hello");
  assert.equal(hello.platform, "windows");
  assert.ok(hello.version, "host version");
  assert.ok(Array.isArray(hello.screens) && hello.screens.length >= 1, "at least one screen");
  for (const screen of hello.screens) {
    assert.equal(typeof screen.name, "string");
    assert.ok(screen.w > 0 && screen.h > 0, `screen size ${screen.w}x${screen.h}`);
    assert.equal(typeof screen.x, "number");
    assert.equal(typeof screen.y, "number");
  }
  assert.ok(hello.virtual.w > 0 && hello.virtual.h > 0, "virtual screen rect");
  assert.equal(typeof hello.armed, "boolean");
  assert.ok(typeof hello.hotkey === "string" && hello.hotkey.length > 0, "panic hotkey");
  assert.equal(typeof hello.cursor.x, "number");
  assert.equal(typeof hello.cursor.y, "number");
});

test("look returns a real JPEG plus the screen/image sizes", { skip: SKIP }, async () => {
  const shot = await call("look", { max_width: 640 }, 30000);
  assert.ok(Number.isInteger(shot.look), "look sequence");
  assert.ok(shot.image.w > 0 && shot.image.h > 0, `image ${shot.image.w}x${shot.image.h}`);
  assert.ok(shot.image.w <= 640, `image width ${shot.image.w} respects max_width`);
  assert.ok(shot.screen.w > 0 && shot.screen.h > 0, "screen rect");
  assert.ok(typeof shot.scale === "number" && shot.scale > 0, "scale");
  assert.equal(shot.skipped, false, "no skip on a plain look");

  const jpeg = Buffer.from(shot.image.jpeg, "base64");
  assert.equal(jpeg.length, shot.image.bytes, "base64 length matches the byte count");
  assert.equal(jpeg[0], 0xff, "JPEG SOI high byte");
  assert.equal(jpeg[1], 0xd8, "JPEG SOI low byte");
  assert.equal(jpeg[jpeg.length - 2], 0xff, "JPEG EOI high byte");
  assert.equal(jpeg[jpeg.length - 1], 0xd9, "JPEG EOI low byte");
  assert.ok(jpeg.length > 1000, `a screenshot is not a stub: ${jpeg.length} bytes`);
});

test("wait with an unreachable change threshold times out with changed:false", { skip: SKIP }, async () => {
  const result = await call("wait", { timeout_ms: 300, min_changed_percent: 99 }, 15000);
  assert.equal(result.changed, false);
  assert.ok(result.waited_ms >= 280, `waited_ms should track the timeout, got ${result.waited_ms}`);
  assert.equal(typeof result.diff_percent, "number");
});

test("act is refused with kind not_armed while the host is disarmed", { skip: SKIP }, async () => {
  const disarmed = await call("disarm");
  assert.equal(disarmed.armed, false);

  const error = await call("act", { actions: [{ type: "move", x: 0, y: 0 }] }).then(
    () => null,
    (e) => e,
  );
  assert.ok(error, "act without arm must be refused");
  assert.ok(error instanceof HostError);
  assert.equal(error.kind, "not_armed");

  // dry_run is allowed without arming — and must not touch the cursor.
  const before = (await call("hello")).cursor;
  const dry = await call("act", { actions: [{ type: "move", x: before.x + 5, y: before.y + 5 }], dry_run: true });
  assert.equal(dry.dry_run, true);
  assert.equal(dry.performed, 1);
  assert.deepEqual(dry.errors, []);
  assertCursorAt(dry.cursor, before, "dry_run must not move the cursor");
});

test("arm -> move twice -> disarm: the cursor follows, then act is refused again", { skip: SKIP }, async () => {
  const hello = await call("hello");
  const origin = { x: hello.cursor.x, y: hello.cursor.y };
  const v = hello.virtual;
  const clamp = (x, y) => ({
    x: Math.min(Math.max(x, v.x + 1), v.x + v.w - 2),
    y: Math.min(Math.max(y, v.y + 1), v.y + v.h - 2),
  });
  const first = clamp(origin.x + 24, origin.y + 18);
  const second = clamp(origin.x - 24, origin.y - 18);
  assert.ok(first.x !== second.x || first.y !== second.y, "the two probe positions must differ");

  try {
    const armed = await call("arm", { armed: true, ttl_ms: 60000 });
    assert.equal(armed.armed, true);
    assert.ok(armed.ttl_ms > 0);
    assert.ok(armed.armed_ms_left > 0);
    assert.equal(typeof armed.hotkey, "string");

    const move1 = await moveAndConfirm(first, "after the first move");
    assert.equal(move1.dry_run, false);
    assert.equal(move1.armed, true);

    await moveAndConfirm(second, "after the second move");

    const off = await call("disarm");
    assert.equal(off.armed, false);

    const refused = await call("act", { actions: [{ type: "move", x: origin.x, y: origin.y }] }).then(
      () => null,
      (e) => e,
    );
    assert.ok(refused, "act after disarm must be refused");
    assert.ok(refused instanceof HostError);
    assert.equal(refused.kind, "not_armed");
  } finally {
    // Put the cursor back where we found it (a move, so the host has to be armed),
    // then leave the host disarmed.
    try {
      await call("arm", { armed: true, ttl_ms: 5000 });
      await moveAndConfirm(origin, "restore");
    } catch {
      /* best effort: the assertions above are what count */
    }
    try {
      await call("disarm");
    } catch {
      /* best effort */
    }
  }
});
