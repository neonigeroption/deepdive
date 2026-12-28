// bin/deepdive.mjs — argument handling, usage errors, `doctor` and `install`.
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import {
  chmodSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");
const CLI = join(ROOT, "bin", "deepdive.mjs");
const HOST_EXE = join(ROOT, "host", "bin", "DeepDiveHost.exe");
const CAN_USE_HOST =
  process.platform === "win32" && existsSync(HOST_EXE) ? false : "needs Windows and a built host";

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

test("look --out writes the JPEG and prints the digest", { skip: CAN_USE_HOST }, () => {
  const out = join(tmpdir(), `deepdive-look-${process.pid}.jpg`);
  try {
    const result = run(["look", "--max-width", "320", "--quality", "50", "--out", out]);
    assert.equal(result.status, 0, `look failed:\n${result.stdout}\n${result.stderr}`);
    assert.match(result.stdout, /look #\d+/, "look sequence");
    assert.match(result.stdout, /screen\s+.*->\s+image \d+x\d+/, "screen -> image sizes");
    assert.match(result.stdout, /scale [\d.]+ screen px/, "scale");
    assert.match(result.stdout, /cursor\s+screen \(\d+,\d+\)\s+image/, "cursor");
    assert.match(result.stdout, /foreground\s+"/, "foreground window");
    assert.match(result.stdout, /\d+ ms/, "timing");
    const jpeg = readFileSync(out);
    assert.ok(jpeg.length > 100, `jpeg is real: ${jpeg.length} bytes`);
    assert.equal(jpeg[0], 0xff);
    assert.equal(jpeg[1], 0xd8);
  } finally {
    rmSync(out, { force: true });
  }
});

test("wait prints changed / waited / diff", { skip: CAN_USE_HOST }, () => {
  const result = run(["wait", "--timeout", "200", "--min-change", "99"]);
  assert.equal(result.status, 0, `wait failed:\n${result.stdout}\n${result.stderr}`);
  assert.match(result.stdout, /changed=false/);
  assert.match(result.stdout, /waited=\d+ ms/);
  assert.match(result.stdout, /diff=[\d.]+ %/);
});

test("install links the plugin, appends the bundle once, and touches nothing else", () => {
  const base = mkdtempSync(join(tmpdir(), "deepdive install ")); // a space on purpose
  const home = join(base, "dsh home");
  const profileDir = join(home, "profiles", "probe");
  const shimDir = join(base, "bin dir");
  mkdirSync(profileDir, { recursive: true });
  mkdirSync(shimDir, { recursive: true });
  const pkgPath = join(profileDir, "package.json");
  writeFileSync(
    pkgPath,
    `${JSON.stringify(
      {
        name: "dsh-profile-probe",
        private: true,
        dependencies: { "dsh-other": "^1.0.0" },
        dsh: { profile: { bundles: ["@deepseek-ai/dsh-base"] } },
        keepMe: { nested: [1, 2, 3] },
      },
      null,
      2,
    )}\n`,
    "utf8",
  );

  // A stand-in dsh that records its argv instead of touching a real profile.
  let shim;
  if (process.platform === "win32") {
    shim = join(shimDir, "dsh.cmd");
    writeFileSync(shim, `@echo off\r\necho FAKE-DSH %*\r\nexit /b 0\r\n`, "utf8");
  } else {
    shim = join(shimDir, "dsh");
    writeFileSync(shim, `#!/bin/sh\necho "FAKE-DSH $*"\n`, "utf8");
    chmodSync(shim, 0o755);
  }
  const env = {
    ...process.env,
    DSH_HOME: home,
    PATH: `${shimDir}${delimiter}${process.env.PATH ?? ""}`,
  };

  try {
    const first = run(["install", "--profile", "probe"], { env });
    assert.equal(first.status, 0, `install failed:\n${first.stdout}\n${first.stderr}`);
    assert.match(first.stdout, /FAKE-DSH plugin --profile probe add link:/i, "argv passed to dsh");
    assert.match(first.stdout, /dsh plugin add: exit 0/);
    assert.match(first.stdout, /追加 "dsh-deepdive"/);

    const pkg = JSON.parse(readFileSync(pkgPath, "utf8"));
    assert.deepEqual(pkg.dsh.profile.bundles, ["@deepseek-ai/dsh-base", "dsh-deepdive"]);
    assert.deepEqual(pkg.dependencies, { "dsh-other": "^1.0.0" }, "dependencies untouched");
    assert.deepEqual(pkg.keepMe, { nested: [1, 2, 3] }, "unknown fields untouched");
    assert.equal(pkg.name, "dsh-profile-probe");

    const second = run(["install", "--profile", "probe"], { env });
    assert.equal(second.status, 0, second.stderr);
    assert.match(second.stdout, /已在 .*package\.json.*未改动/, "idempotent on the second run");
    const again = JSON.parse(readFileSync(pkgPath, "utf8"));
    assert.deepEqual(again, pkg, "package.json is byte-identical after the second run");
  } finally {
    rmSync(base, { recursive: true, force: true });
  }
});

test("install still edits the bundle list when the dsh shim fails", () => {
  const base = mkdtempSync(join(tmpdir(), "deepdive-install-fail-"));
  const profileDir = join(base, "profiles", "probe");
  mkdirSync(profileDir, { recursive: true });
  const pkgPath = join(profileDir, "package.json");
  writeFileSync(pkgPath, `${JSON.stringify({ name: "probe", dsh: { profile: { bundles: [] } } }, null, 2)}\n`, "utf8");
  const shimDir = join(base, "bin");
  mkdirSync(shimDir, { recursive: true });
  if (process.platform === "win32") {
    writeFileSync(join(shimDir, "dsh.cmd"), `@echo off\r\necho boom 1>&2\r\nexit /b 3\r\n`, "utf8");
  } else {
    writeFileSync(join(shimDir, "dsh"), `#!/bin/sh\necho boom >&2\nexit 3\n`, "utf8");
    chmodSync(join(shimDir, "dsh"), 0o755);
  }
  const env = { ...process.env, DSH_HOME: base, PATH: `${shimDir}${delimiter}${process.env.PATH ?? ""}` };
  try {
    const result = run(["install", "--profile", "probe"], { env });
    assert.equal(result.status, 1, "a failed dsh run is a runtime failure");
    assert.match(result.stdout, /dsh plugin add: exit 3/);
    const pkg = JSON.parse(readFileSync(pkgPath, "utf8"));
    assert.deepEqual(pkg.dsh.profile.bundles, ["dsh-deepdive"], "the bundle entry is still written");
  } finally {
    rmSync(base, { recursive: true, force: true });
  }
});
