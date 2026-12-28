// overlay/DeepDiveOverlay.exe — the floating bar: build it, then exercise its CLI
// (--print-config / --version / --smoke). The exe is a winexe built with csc, so it
// can only run on Windows; everywhere else every test is skipped.
import assert from "node:assert/strict";
import { spawn, spawnSync } from "node:child_process";
import { existsSync, mkdtempSync, readFileSync, rmSync, statSync } from "node:fs";
import { homedir, tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");
const OVERLAY_DIR = join(ROOT, "overlay");
const OVERLAY_BUILD = join(OVERLAY_DIR, "build.mjs");
const OVERLAY_SOURCE = join(OVERLAY_DIR, "DeepDiveOverlay.cs");
const SKIP = process.platform === "win32" ? false : "the overlay is a Windows Forms binary (needs win32)";

// spawnSync with a hard timeout: a hung overlay must not hang the suite. The exe is a
// winexe, so stdout/stderr are usually empty — exit codes are the signal we trust.
function runExe(exe, args, options = {}) {
  const result = spawnSync(exe, args, {
    encoding: "utf8",
    windowsHide: true,
    timeout: 20000,
    ...options,
  });
  return {
    status: result.status,
    stdout: result.stdout ?? "",
    stderr: result.stderr ?? "",
    error: result.error ?? null,
    signal: result.signal ?? null,
  };
}

// The overlay sources are written by another task in parallel; when they are not in the
// tree yet (or buildOverlay produced no exe) skip with a reason instead of faking a pass.
async function overlayExe(t) {
  if (!existsSync(OVERLAY_BUILD)) {
    t.skip("overlay/build.mjs is not in the tree yet");
    return null;
  }
  if (!existsSync(OVERLAY_SOURCE)) {
    t.skip("overlay/DeepDiveOverlay.cs is not in the tree yet");
    return null;
  }
  const mod = await import("../overlay/build.mjs");
  await mod.buildOverlay({ quiet: true });
  if (!existsSync(mod.OVERLAY_EXE)) {
    t.skip(`buildOverlay produced no exe at ${mod.OVERLAY_EXE}`);
    return null;
  }
  return mod.OVERLAY_EXE;
}

function credentialFiles() {
  const home = process.env.DSH_HOME || join(process.env.USERPROFILE || homedir(), ".dsh");
  return [join(home, ".credentials.yaml"), join(home, "credentials.yaml")];
}

// The raw allowance key must never reach the config file: only the masked form does.
// Read it from the credentials file we already have on disk (skip when there is none),
// or from the environment when a caller overrides the key that way.
function rawKeys() {
  const keys = [];
  for (const name of ["DEEPDIVE_API_KEY", "OPENCODE_GO_API_KEY"]) {
    const value = process.env[name];
    if (value && value.length >= 8) keys.push(value);
  }
  for (const file of credentialFiles()) {
    if (!existsSync(file)) continue;
    let text = "";
    try {
      text = readFileSync(file, "utf8");
    } catch {
      continue; // unreadable: no key to compare against
    }
    for (const line of text.split(/\r?\n/)) {
      const match = /^\s*(?:OPENCODE_GO_API_KEY|DEEPDIVE_API_KEY)\s*:\s*(.+?)\s*$/.exec(line);
      if (!match) continue;
      const value = match[1].replace(/^["']|["']$/g, "").trim();
      if (value.length >= 8) keys.push(value);
    }
  }
  return [...new Set(keys)];
}

test("buildOverlay compiles DeepDiveOverlay.exe", { skip: SKIP }, async (t) => {
  if (!existsSync(OVERLAY_BUILD)) return t.skip("overlay/build.mjs is not in the tree yet");
  if (!existsSync(OVERLAY_SOURCE)) return t.skip("overlay/DeepDiveOverlay.cs is not in the tree yet");
  const mod = await import("../overlay/build.mjs");
  assert.equal(typeof mod.buildOverlay, "function", "buildOverlay is exported");
  assert.equal(typeof mod.OVERLAY_EXE, "string", "OVERLAY_EXE is exported");
  await mod.buildOverlay({ quiet: true });
  const exe = mod.OVERLAY_EXE;
  assert.ok(existsSync(exe), `the exe should exist: ${exe}`);
  const size = statSync(exe).size;
  assert.ok(size > 10 * 1024, `the exe is a real binary (>10 KB), got ${size} bytes`);
  assert.match(exe, /DeepDiveOverlay\.exe$/i);
});

test("--print-config writes the resolved config and never the raw API key", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  // A temp directory with spaces in the path: the overlay must quote its own arguments.
  const dir = mkdtempSync(join(tmpdir(), "deepdive overlay "));
  const cfgPath = join(dir, "overlay config.json");
  try {
    const result = runExe(exe, ["--print-config", cfgPath]);
    assert.equal(result.error, null, `--print-config failed to run: ${result.error?.message}`);
    assert.equal(result.status, 0, `--print-config should exit 0 (signal ${result.signal})`);
    assert.ok(existsSync(cfgPath), `--print-config should write ${cfgPath}`);
    const raw = readFileSync(cfgPath, "utf8");
    const config = JSON.parse(raw);

    assert.equal(typeof config.model, "string", "model is a string");
    assert.ok(config.model.trim().length > 0, "model is a non-empty string");
    assert.equal(typeof config.base_url, "string", "base_url is a string");
    // A machine without DSH credentials resolves no endpoint at all (empty string);
    // when there is one, it must be an http(s) URL.
    if (config.base_url.length > 0) {
      assert.match(config.base_url, /^http/, `base_url starts with http: ${config.base_url}`);
    }
    assert.equal(typeof config.hotkey, "string", "hotkey is a string");
    assert.ok(config.hotkey.trim().length > 0, "hotkey is a non-empty string");

    // The key itself may be exposed as api_key or apiKey; either way it is masked.
    const masked = config.api_key ?? config.apiKey;
    if (masked !== undefined) {
      assert.equal(typeof masked, "string", "api_key is a string");
      assert.ok(masked.length > 0, "api_key is a masked value, not empty");
      assert.match(masked, /(…|\.\.\.|\*)/, `api_key should look masked: ${masked}`);
      assert.ok(masked.length < 40, `api_key is truncated, got ${masked.length} chars`);
    }

    for (const key of rawKeys()) {
      assert.ok(!raw.includes(key), "the raw API key must not appear anywhere in the config JSON");
    }
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("--version exits 0 (console output is optional for a winexe)", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  const result = runExe(exe, ["--version"]);
  assert.equal(result.error, null, `--version failed to run: ${result.error?.message}`);
  assert.equal(result.status, 0, `--version should exit 0 (signal ${result.signal})`);
  assert.equal(result.signal, null, "--version should not be killed");
  // AttachConsole(-1) means stdin/stdout pipes may be empty when spawned from Node;
  // accept that, or a version string when the console is attached.
  const text = `${result.stdout}${result.stderr}`;
  if (text.trim().length > 0) assert.match(text, /\d+\.\d+/, `version output: ${text.trim()}`);
});

test("--smoke opens the bar, closes it, and exits 0 within 20 s", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  const started = Date.now();
  const result = runExe(exe, ["--smoke"], { timeout: 20000 });
  const elapsed = Date.now() - started;
  assert.equal(result.error, null, `--smoke failed to finish in ${elapsed} ms: ${result.error?.message}`);
  assert.equal(result.status, 0, `--smoke should exit 0 (signal ${result.signal})`);
  assert.ok(elapsed < 20000, `--smoke should close within 20 s, took ${elapsed} ms`);
});

// --- round 2 (v0.4.0) --------------------------------------------------------
// --print-config gained action_speed / instructions_path, and --uia-dump dumps the
// foreground window's UI Automation digest as {"window": "...", "lines": [...]}.

const ACTION_SPEEDS = ["deliberate", "balanced", "fast"];
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// A fresh temp dir per dump. The directory name carries spaces on purpose: the
// overlay resolves its own argv and must cope with a quoted path.
function tempJsonFile(prefix) {
  const dir = mkdtempSync(join(tmpdir(), prefix));
  return {
    dir,
    file: join(dir, "dump.json"),
    done: () => rmSync(dir, { recursive: true, force: true }),
  };
}

// The masked key and "no raw key anywhere" checks, reused by the v0.4.0 config tests.
function assertNoRawKey(config, raw) {
  const masked = config.api_key ?? config.apiKey;
  if (masked !== undefined) {
    assert.equal(typeof masked, "string", "api_key is a string");
    assert.ok(masked.length > 0, "api_key is a masked value, not empty");
    assert.match(masked, /(…|\.\.\.|\*)/, `api_key should look masked: ${masked}`);
    assert.ok(masked.length < 40, `api_key is truncated, got ${masked.length} chars`);
  }
  for (const key of rawKeys()) {
    assert.ok(!raw.includes(key), "the raw API key must not appear anywhere in the config JSON");
  }
}

// Run --print-config into a temp file and return { config, raw }. Extra env vars are
// layered on top of the inherited environment (e.g. DEEPDIVE_ACTION_SPEED).
function printConfig(exe, extraEnv = {}) {
  const tmp = tempJsonFile("deepdive config ");
  try {
    const result = runExe(exe, ["--print-config", tmp.file], {
      env: { ...process.env, ...extraEnv },
    });
    assert.equal(result.error, null, `--print-config failed to run: ${result.error?.message}`);
    assert.equal(result.status, 0, `--print-config should exit 0 (signal ${result.signal})`);
    assert.ok(existsSync(tmp.file), `--print-config should write ${tmp.file}`);
    const raw = readFileSync(tmp.file, "utf8");
    return { config: JSON.parse(raw), raw };
  } finally {
    tmp.done();
  }
}

test("--print-config reports action_speed and instructions_path (v0.4.0)", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  const { config, raw } = printConfig(exe);

  assert.equal(typeof config.action_speed, "string", "action_speed is a string");
  assert.ok(
    ACTION_SPEEDS.includes(config.action_speed),
    `action_speed is one of ${ACTION_SPEEDS.join("/")}, got ${JSON.stringify(config.action_speed)}`,
  );
  if (!process.env.DEEPDIVE_ACTION_SPEED) {
    assert.equal(config.action_speed, "balanced", "action_speed defaults to balanced");
  }

  assert.equal(typeof config.instructions_path, "string", "instructions_path is a string");
  if (config.instructions_path.length > 0) {
    assert.match(
      config.instructions_path,
      /instructions\.md$/i,
      `instructions_path should point at instructions.md: ${config.instructions_path}`,
    );
  }

  assertNoRawKey(config, raw);
});

test("DEEPDIVE_ACTION_SPEED=fast is reflected in --print-config", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  const { config, raw } = printConfig(exe, { DEEPDIVE_ACTION_SPEED: "fast" });
  assert.equal(
    config.action_speed,
    "fast",
    "the DEEPDIVE_ACTION_SPEED override must show up as action_speed",
  );
  assertNoRawKey(config, raw);
});

test("--uia-dump writes { window, lines } JSON for the foreground window", { skip: SKIP }, async (t) => {
  const exe = await overlayExe(t);
  if (!exe) return;
  const tmp = tempJsonFile("deepdive uia ");
  try {
    const result = runExe(exe, ["--uia-dump", tmp.file]);
    assert.equal(result.error, null, `--uia-dump failed to run: ${result.error?.message}`);
    assert.equal(result.status, 0, `--uia-dump should exit 0 (signal ${result.signal})`);
    assert.ok(existsSync(tmp.file), `--uia-dump should write ${tmp.file}`);

    const dump = JSON.parse(readFileSync(tmp.file, "utf8"));
    assert.equal(typeof dump.window, "string", "window is the foreground window title (a string)");
    assert.ok(Array.isArray(dump.lines), "lines is an array");
    // A headless runner may have no foreground window at all: 0 lines is a valid dump.
    for (const line of dump.lines) assert.equal(typeof line, "string", "every digest line is a string");
  } finally {
    tmp.done();
  }
});

// Notepad PIDs currently on the desktop, so the test only ever closes what it opened.
function notepadPids() {
  const out = spawnSync("tasklist", ["/FI", "IMAGENAME eq notepad.exe", "/FO", "CSV", "/NH"], {
    encoding: "utf8",
    windowsHide: true,
    timeout: 10000,
  });
  const pids = new Set();
  for (const line of (out.stdout ?? "").split(/\r?\n/)) {
    const match = /^"notepad\.exe"\s*,\s*"(\d+)"/i.exec(line.trim());
    if (match) pids.add(Number(match[1]));
  }
  return pids;
}

test(
  "--uia-dump on Notepad lists its controls when Notepad owns the foreground",
  { skip: SKIP || (process.env.CI ? "CI is set: no interactive desktop to drive" : false) },
  async (t) => {
    const exe = await overlayExe(t);
    if (!exe) return;
    const probe = spawnSync("where", ["notepad"], { encoding: "utf8", windowsHide: true, timeout: 10000 });
    if (probe.status !== 0) return t.skip("notepad.exe is not on PATH");

    const before = notepadPids();
    const child = spawn("notepad.exe", [], { detached: true, stdio: "ignore", windowsHide: false });
    child.unref();
    const tmp = tempJsonFile("deepdive notepad ");
    try {
      await sleep(1500);
      const result = runExe(exe, ["--uia-dump", tmp.file]);
      assert.equal(result.error, null, `--uia-dump failed to run: ${result.error?.message}`);
      assert.equal(result.status, 0, `--uia-dump should exit 0 (signal ${result.signal})`);
      assert.ok(existsSync(tmp.file), `--uia-dump should write ${tmp.file}`);

      const dump = JSON.parse(readFileSync(tmp.file, "utf8"));
      assert.equal(typeof dump.window, "string", "window is a string");
      assert.ok(Array.isArray(dump.lines), "lines is an array");

      // Desktop luck: only check the control list when Notepad really is the foreground
      // window. Anything else (a window manager, a locked session) is a skip, not a failure.
      if (!/notepad|记事本/i.test(dump.window)) {
        return t.skip(`the foreground window is not Notepad (got ${JSON.stringify(dump.window)})`);
      }
      assert.ok(dump.lines.length >= 3, `Notepad should expose >=3 controls, got ${dump.lines.length}`);
      assert.ok(
        dump.lines.some((line) => /\[(Edit|Document|MenuBar)\]/.test(line)),
        `the Digest should include an editor control:\n${dump.lines.join("\n")}`,
      );
    } finally {
      // Close only the Notepad instances this test started.
      for (const pid of notepadPids()) {
        if (before.has(pid)) continue;
        spawnSync("taskkill", ["/PID", String(pid), "/F"], {
          windowsHide: true,
          timeout: 10000,
          stdio: "ignore",
        });
      }
      tmp.done();
    }
  },
);
