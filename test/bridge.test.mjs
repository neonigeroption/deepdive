// Bridge tests against test/fake-host.mjs (the protocol-speaking stand-in).
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { chmodSync, existsSync, mkdirSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

import { HostBridge, HostError } from "../lib/bridge.js";

// `node --test` with no arguments collects test/fake-host.mjs too. That file
// exits when it sees the runner's NODE_TEST_CONTEXT, so the children spawned
// here must not inherit it.
delete process.env.NODE_TEST_CONTEXT;

const HERE = dirname(fileURLToPath(import.meta.url));
const FAKE = join(HERE, "fake-host.mjs");

// ---- launcher ---------------------------------------------------------------
// lib/bridge.js spawns `exe` with NO arguments and no shell, so neither a bare
// .mjs nor a .cmd shim (Node >= 20.12 refuses .cmd/.bat without a shell) works as
// `exe`. Windows gets a 15-line launcher compiled with the .NET Framework csc.exe
// that the host build already requires; POSIX gets a sh wrapper. Both re-exec
// `node fake-host.mjs` with inherited stdio, so the bridge's pipes reach the fake.

function sha1(text) {
  return createHash("sha1").update(text).digest("hex").slice(0, 10);
}

function csVerbatim(text) {
  return `@"${String(text).replace(/"/g, '""')}"`;
}

function findCsc() {
  const windir = process.env.WINDIR || process.env.SystemRoot || "C:\\Windows";
  const candidates = [
    join(windir, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe"),
    join(windir, "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe"),
  ];
  return candidates.find((p) => existsSync(p)) || null;
}

const LAUNCHER_CS = `using System;
using System.Diagnostics;

class DeepDiveFakeHostLauncher {
    static int Main(string[] args) {
        var psi = new ProcessStartInfo(NODE_PATH);
        string argline = SCRIPT_ARG;
        foreach (string a in args) {
            argline += " " + "\\"" + a.Replace("\\"", "\\\\\\"") + "\\"";
        }
        psi.Arguments = argline;
        psi.UseShellExecute = false;
        Process p = Process.Start(psi);
        if (p == null) return 1;
        p.WaitForExit();
        return p.ExitCode;
    }
}
`;

function launcherSource() {
  return LAUNCHER_CS.replace("NODE_PATH", csVerbatim(process.execPath)).replace(
    "SCRIPT_ARG",
    csVerbatim(`"${FAKE}"`),
  );
}

let launcherPath = null;
let launcherError = null;

function fakeHostExe() {
  if (launcherPath) return launcherPath;
  const tag = sha1(`${FAKE}|${process.execPath}`);

  if (process.platform !== "win32") {
    const dir = join(tmpdir(), `deepdive-fakehost-${tag}`);
    const wrapper = join(dir, "fake-host.sh");
    mkdirSync(dir, { recursive: true });
    writeFileSync(wrapper, `#!/bin/sh\nexec "${process.execPath}" "${FAKE}" "$@"\n`, "utf8");
    chmodSync(wrapper, 0o755);
    launcherPath = wrapper;
    return launcherPath;
  }

  const dir = join(tmpdir(), `deepdive-fakehost-${tag}`);
  const exe = join(dir, "fakehost.exe");
  const sourceTime = statSync(FAKE).mtimeMs;
  if (existsSync(exe) && statSync(exe).mtimeMs >= sourceTime) {
    launcherPath = exe;
    return launcherPath;
  }
  const csc = findCsc();
  if (!csc) throw new Error("csc.exe not found — cannot build the fake host launcher");
  mkdirSync(dir, { recursive: true });
  const cs = join(dir, "fakehost.cs");
  writeFileSync(cs, launcherSource(), "utf8");
  const built = spawnSync(csc, ["/nologo", "/target:exe", "/optimize+", `/out:${exe}`, cs], {
    encoding: "utf8",
    windowsHide: true,
  });
  if (built.status !== 0 || !existsSync(exe)) {
    throw new Error(`csc failed for the fake host launcher: ${built.stderr || built.stdout || built.error}`);
  }
  launcherPath = exe;
  return launcherPath;
}

try {
  fakeHostExe();
} catch (error) {
  launcherError = error;
}
const NEED_LAUNCHER = launcherError
  ? `fake host launcher unavailable: ${launcherError.message}`
  : false;

// ---- helpers ----------------------------------------------------------------

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function until(predicate, ms = 1500) {
  const deadline = Date.now() + ms;
  while (Date.now() < deadline) {
    if (predicate()) return true;
    await delay(10);
  }
  return predicate();
}

function makeBridge(requestTimeoutMs = 5000) {
  return new HostBridge({ exe: fakeHostExe(), requestTimeoutMs });
}

// ---- tests ------------------------------------------------------------------

test("hello: spawns the host on the first request and pairs the response", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  try {
    assert.equal(bridge.alive, false, "no host before the first request");
    const hello = await bridge.request("hello", {}, { timeoutMs: 5000 });
    assert.equal(hello.platform, "windows");
    assert.ok(hello.pid > 0);
    assert.ok(Array.isArray(hello.screens) && hello.screens.length >= 1);
    assert.equal(hello.hotkey, "ctrl+alt+q");
    assert.equal(bridge.alive, true, "host is up after a request");
  } finally {
    await bridge.close();
  }
  assert.equal(bridge.alive, false, "close() tears the host down");
});

test("concurrent requests are serialized and every response finds its request", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  try {
    const [first, second, third, ping] = await Promise.all([
      bridge.request("look", {}, { timeoutMs: 5000 }),
      bridge.request("look", {}, { timeoutMs: 5000 }),
      bridge.request("look", {}, { timeoutMs: 5000 }),
      bridge.request("ping", {}, { timeoutMs: 5000 }),
    ]);
    assert.equal(first.look, 1);
    assert.equal(second.look, 2);
    assert.equal(third.look, 3);
    assert.equal(ping.pong, true);
  } finally {
    await bridge.close();
  }
});

test("sequential requests reuse one host process", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  try {
    const a = await bridge.request("ping", {}, { timeoutMs: 5000 });
    const b = await bridge.request("ping", {}, { timeoutMs: 5000 });
    assert.equal(a.pong, true);
    assert.equal(b.pong, true);
    assert.ok(b.uptime_ms >= a.uptime_ms, "same resident host across requests");
  } finally {
    await bridge.close();
  }
});

test("a host error becomes a HostError carrying the host kind", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  try {
    const error = await bridge
      .request("act", { actions: [{ type: "move", x: 1, y: 2 }] }, { timeoutMs: 5000 })
      .then(
        () => null,
        (e) => e,
      );
    assert.ok(error, "act without arm must reject");
    assert.ok(error instanceof HostError);
    assert.equal(error.kind, "not_armed");

    const unknown = await bridge.request("definitely-not-a-command", {}, { timeoutMs: 5000 }).then(
      () => null,
      (e) => e,
    );
    assert.ok(unknown instanceof HostError);
    assert.equal(unknown.kind, "bad_command");
  } finally {
    await bridge.close();
  }
});

test("a slow request rejects with a timeout HostError and the host keeps serving", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge(4000);
  try {
    const started = Date.now();
    const error = await bridge.request("slow", { ms: 4000 }, { timeoutMs: 150 }).then(
      () => null,
      (e) => e,
    );
    assert.ok(error, "slow must time out");
    assert.ok(error instanceof HostError);
    assert.equal(error.kind, "timeout");
    assert.ok(Date.now() - started < 2500, "the timeout fired without waiting for the host");

    const ping = await bridge.request("ping", {}, { timeoutMs: 2000 });
    assert.equal(ping.pong, true, "the host still answers after a timed-out request");
  } finally {
    await bridge.close();
  }
});

test("a crashed host rejects the pending request and auto-restarts on the next one", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  try {
    const before = await bridge.request("hello", {}, { timeoutMs: 5000 });
    const crashError = await bridge.request("crash", {}, { timeoutMs: 3000 }).then(
      () => null,
      (e) => e,
    );
    assert.ok(crashError, "the crash must not resolve");
    assert.ok(crashError instanceof HostError);
    assert.ok(
      ["host_exited", "timeout"].includes(crashError.kind),
      `unexpected crash kind: ${crashError.kind}`,
    );

    await until(() => bridge.alive === false, 2000);
    assert.equal(bridge.alive, false);

    const after = await bridge.request("hello", {}, { timeoutMs: 8000 });
    assert.notEqual(after.pid, before.pid, "a fresh host process answered");
    assert.equal(after.platform, "windows");
    assert.equal(bridge.alive, true);
  } finally {
    await bridge.close();
  }
});

test("onEvent delivers unsolicited events and the unsubscribe stops them", { skip: NEED_LAUNCHER }, async () => {
  const bridge = makeBridge();
  const seen = [];
  const off = bridge.onEvent((ev) => seen.push(ev));
  try {
    await bridge.request("event", { reason: "hotkey" }, { timeoutMs: 5000 });
    await until(() => seen.length >= 1, 1500);
    assert.equal(seen.length, 1);
    assert.equal(seen[0].event, "disarmed");
    assert.equal(seen[0].reason, "hotkey");
    assert.equal(seen[0].hotkey, "ctrl+alt+q");

    off();
    await bridge.request("event", { reason: "ttl" }, { timeoutMs: 5000 });
    await delay(200);
    assert.equal(seen.length, 1, "no callbacks after unsubscribe");
  } finally {
    await bridge.close();
  }
});
