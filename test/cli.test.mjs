// bin/deepdive.mjs — argument handling, usage errors and `doctor`.
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");
const CLI = join(ROOT, "bin", "deepdive.mjs");

function run(args, options = {}) {
  const result = spawnSync(process.execPath, [CLI, ...args], {
    encoding: "utf8",
    windowsHide: true,
    timeout: 180000,
    ...options,
  });
  return {
    status: result.status,
    stdout: result.stdout ?? "",
    stderr: result.stderr ?? "",
    error: result.error ?? null,
  };
}

test("--help exits 0 and lists every command", () => {
  const result = run(["--help"]);
  assert.equal(result.error, null, `spawn failed: ${result.error?.message}`);
  assert.equal(result.status, 0, `stderr: ${result.stderr}`);
  for (const command of ["doctor", "look", "act", "wait", "arm", "disarm", "bench", "install", "version"]) {
    assert.match(result.stdout, new RegExp(`\\b${command}\\b`), `usage should mention ${command}`);
  }
});

test("a bare invocation prints the usage on stderr and exits 2", () => {
  const result = run([]);
  assert.equal(result.status, 2);
  assert.equal(result.stdout, "");
  assert.match(result.stderr, /用法|usage/i);
});

test("an unknown command prints the usage on stderr and exits 2", () => {
  const result = run(["definitely-not-a-command"]);
  assert.equal(result.status, 2);
  assert.equal(result.stdout, "");
  assert.match(result.stderr, /definitely-not-a-command/);
  assert.match(result.stderr, /用法|usage/i, "usage text follows the error");
});

test("bad option values are usage errors (exit 2), without touching the host", () => {
  const cases = [
    ["look", "--quality", "abc"],
    ["look", "--monitor", "1.5"],
    ["look", "--region", "1,2,3"],
    ["look", "--region", "0,0,0,10"],
    ["look", "--nope"],
    ["wait", "--timeout", "-1"],
    ["arm", "--ttl", "zero"],
    ["bench", "--n", "0"],
    ["act"],
    ["act", "not json at all"],
    ['act', '{"type":"move","x":1,"y":2}'],
    ["act", "[]"],
    ["install", "--profile", "bad name"],
  ];
  for (const args of cases) {
    const result = run(args);
    assert.equal(result.status, 2, `${JSON.stringify(args)} should exit 2, got ${result.status}: ${result.stderr}`);
    assert.match(result.stderr, /deepdive: /, `${JSON.stringify(args)} should explain itself`);
  }
});

test("version prints the package version", () => {
  const result = run(["version"]);
  assert.equal(result.status, 0, result.stderr);
  assert.match(result.stdout, /^deepdive \d+\.\d+\.\d+/);
  let pkgVersion = null;
  try {
    pkgVersion = JSON.parse(readFileSync(join(ROOT, "package.json"), "utf8")).version;
  } catch {
    /* no package.json yet: only the shape is checked */
  }
  if (pkgVersion) assert.equal(result.stdout.trim(), `deepdive ${pkgVersion}`);
});

test(
  "doctor exits 0 when the host builds and answers hello",
  { skip: process.platform !== "win32" ? "the native host needs Windows" : false },
  () => {
    const result = run(["doctor"]);
    assert.equal(result.status, 0, `doctor failed:\n${result.stdout}\n${result.stderr}`);
    assert.match(result.stdout, new RegExp(process.version.replace(/\./g, "\\.")), "node version");
    assert.match(result.stdout, /hello\s+ok/, "hello handshake");
    assert.match(result.stdout, /screens\s+\d+/, "screen count");
    assert.match(result.stdout, /armed\s+(yes|no)/, "armed state");
    assert.match(result.stdout, /hotkey\s+ctrl\+alt\+q/, "panic hotkey");
  },
);
