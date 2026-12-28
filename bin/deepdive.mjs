#!/usr/bin/env node
// DeepDive CLI — drives the native host (host/bin/DeepDiveHost.exe) from a shell,
// without the DSH agent in the middle. Zero dependencies, ESM, Node >= 20.
//
// Every command prints a compact human digest first, then the raw host payload.
// Exit codes: 0 ok, 1 runtime failure, 2 usage error.
import { spawn, execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { homedir, tmpdir } from "node:os";
import { delimiter, dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..");

const EXIT_OK = 0;
const EXIT_FAIL = 1;
const EXIT_USAGE = 2;

const USAGE = `DeepDive — 让 agent 看见屏幕、动的了鼠标键盘（DeepSeek Harness 版）

用法:
  deepdive <command> [options]

人用的入口是 overlay（Skydive 手感）：Ctrl+Alt+Space 唤出屏幕顶部的小条，说完它就动手。
其余命令是给 agent / 脚本用的编程接口（look/act/wait/arm）。

命令:
  overlay [options]                 悬浮条（Skydive 手感）: Ctrl+Alt+Space 唤出，打字/说话即开工
      --model ID                    模型（默认 deepseek-v4.1-flash；DEEPDIVE_MODEL 也可设）
      --hotkey KEY                  唤出热键（默认 ctrl+space）
      --max-width N                 截图最大宽度（默认 1280）
      --check                       只打印解析后的配置 JSON（API key 打码），不开窗、不调模型
  game                              游戏搭档（DeepDive.Game，统一版）: 《酒鬼女神的酒诡》专用，窗口内虚拟指针
  doctor                            自检: node 版本、host exe 构建与 hello、屏幕、armed、热键
  look [options]                    截屏并打印摘要（--out 时把 JPEG 落盘）
      --max-width N                 图像最大宽度（像素，默认 1280）
      --quality N                   JPEG 质量 1..100（默认 80）
      --monitor N                   显示器: 省略/-2 主屏, -1 虚拟桌面, >=0 screens[i]
      --region x,y,w,h              只截这一块（屏幕像素）
      --skip-if-unchanged           与上一帧相同则不回传图像
      --out FILE                    把 JPEG 写到文件
  act [--dry-run] <json|@file>      执行动作，坐标一律是屏幕像素
  wait [--timeout MS] [--min-change PCT]   等屏幕变化（默认 8000 ms / 0.4%）
  arm [--ttl MS]                    上膛（允许动作），默认 120000 ms
  disarm                            解除（等同于用户按热键）
  bench [--n 5]                     连测 look 延迟，打印 min/median/max 与每帧字节数
  install [--profile desktop]       接入 dsh profile（plugin add link: 本目录 + bundles 追加）
  version                           打印版本
  --help, -h                        这份帮助

actions（act 的 JSON，屏幕像素）:
  {"type":"move","x":100,"y":200}
  {"type":"click","x":100,"y":200,"button":"left","count":1}
  {"type":"drag","from":{"x":100,"y":200},"to":{"x":300,"y":400},"duration_ms":300}
  {"type":"scroll","dy":3}
  {"type":"type","text":"你好"}
  {"type":"key","keys":["ctrl","shift","s"]}
  {"type":"wait","ms":500}

退出码: 0 成功 / 1 运行失败 / 2 用法错误
`;

const VERSION = (() => {
  try {
    return JSON.parse(readFileSync(join(ROOT, "package.json"), "utf8")).version || "0.0.0";
  } catch {
    return "0.0.0";
  }
})();

class UsageError extends Error {
  constructor(message, showUsage = true) {
    super(message);
    this.showUsage = showUsage;
  }
}

// ---- small helpers ---------------------------------------------------------

function errText(error) {
  if (!error) return "unknown error";
  const kind = error.kind ? String(error.kind) : "";
  const message = String(error.message || error);
  return kind && !message.includes(kind) ? `${kind}: ${message}` : message;
}

function fmtDec(n, digits = 1) {
  return typeof n === "number" && Number.isFinite(n) ? n.toFixed(digits) : String(n);
}

function toInt(raw, name, min = -(2 ** 31), max = 2 ** 31 - 1) {
  const n = Number(raw);
  if (!Number.isInteger(n)) throw new UsageError(`--${name} 需要整数，收到 ${JSON.stringify(raw)}`);
  if (n < min || n > max) throw new UsageError(`--${name} 要在 [${min}, ${max}] 之间，收到 ${n}`);
  return n;
}

function toNum(raw, name, min, max) {
  const n = Number(raw);
  if (!Number.isFinite(n)) throw new UsageError(`--${name} 需要数字，收到 ${JSON.stringify(raw)}`);
  if (n < min || n > max) throw new UsageError(`--${name} 要在 [${min}, ${max}] 之间，收到 ${n}`);
  return n;
}

/**
 * Minimal option parser. `values` take an argument (--k v | --k=v), `flags` are
 * booleans. Anything else starting with "-" is a usage error.
 */
function parseCli(argv, { values = [], flags = [] } = {}) {
  const opts = {};
  const pos = [];
  for (let i = 0; i < argv.length; i += 1) {
    const token = argv[i];
    if (token === "--") {
      pos.push(...argv.slice(i + 1));
      break;
    }
    if (token.startsWith("--")) {
      const eq = token.indexOf("=");
      const name = eq === -1 ? token.slice(2) : token.slice(2, eq);
      if (flags.includes(name)) {
        if (eq !== -1) throw new UsageError(`--${name} 不接收取值`);
        opts[name] = true;
        continue;
      }
      if (values.includes(name)) {
        const value = eq === -1 ? argv[++i] : token.slice(eq + 1);
        if (value === undefined) throw new UsageError(`--${name} 需要一个值`);
        opts[name] = value;
        continue;
      }
      throw new UsageError(`未知选项: --${name}`);
    }
    if (token.startsWith("-") && token !== "-") throw new UsageError(`未知选项: ${token}`);
    pos.push(token);
  }
  return { opts, pos };
}

function parseRegion(raw) {
  const parts = String(raw).split(",").map((s) => s.trim());
  if (parts.length !== 4) throw new UsageError(`--region 需要 x,y,w,h 四个数，收到 ${JSON.stringify(raw)}`);
  const nums = parts.map((s) => {
    const n = Number(s);
    if (!Number.isInteger(n)) throw new UsageError(`--region 需要整数，收到 ${JSON.stringify(raw)}`);
    return n;
  });
  if (nums[2] <= 0 || nums[3] <= 0) throw new UsageError(`--region 的 w,h 必须大于 0，收到 ${JSON.stringify(raw)}`);
  return nums;
}

// ---- host plumbing (lib is loaded lazily so --help/version never need it) ---

let cachedLibs = null;

async function libs() {
  if (!cachedLibs) {
    const [bridge, pathing] = await Promise.all([import("../lib/bridge.js"), import("../lib/pathing.js")]);
    cachedLibs = { HostBridge: bridge.HostBridge, hostExe: pathing.hostExe };
  }
  return cachedLibs;
}

async function resolveHostExe() {
  const { hostExe } = await libs();
  try {
    return hostExe({ build: true });
  } catch (error) {
    throw new Error(`host 不可用: ${errText(error)}`);
  }
}

async function openBridge(requestTimeoutMs = 20000) {
  const { HostBridge } = await libs();
  const exe = await resolveHostExe();
  return new HostBridge({ exe, requestTimeoutMs });
}

/** Run `fn(bridge)` against a fresh host, always closing the child afterwards. */
async function withBridge(fn, requestTimeoutMs = 20000) {
  const bridge = await openBridge(requestTimeoutMs);
  try {
    return await fn(bridge);
  } finally {
    try {
      await bridge.close();
    } catch {
      /* the host is already gone */
    }
  }
}

function screenSize(screen) {
  return screen ? `${screen.x},${screen.y} ${screen.w}x${screen.h}` : "?";
}

// ---- commands --------------------------------------------------------------

async function cmdDoctor(argv) {
  parseCli(argv, {});
  const lines = [];
  let ok = true;

  lines.push(`node            ${process.version}  ${process.platform}/${process.arch}`);

  let exe = null;
  try {
    exe = await resolveHostExe();
    let kb = "";
    try {
      kb = `  (${Math.round(statSync(exe).size / 1024)} KB)`;
    } catch {
      /* size is cosmetic */
    }
    lines.push(`host exe        ${exe}${kb}`);
  } catch (error) {
    ok = false;
    lines.push(`host exe        构建失败: ${errText(error)}`);
  }

  if (exe) {
    const { HostBridge } = await libs();
    const bridge = new HostBridge({ exe, requestTimeoutMs: 20000 });
    const t0 = Date.now();
    try {
      const hello = await bridge.request("hello", {}, { timeoutMs: 20000 });
      lines.push(`hello           ok  version=${hello.version}  pid=${hello.pid}  platform=${hello.platform}  (${Date.now() - t0} ms)`);
      const screens = Array.isArray(hello.screens) ? hello.screens : [];
      lines.push(`screens         ${screens.length}`);
      screens.forEach((s, i) => {
        lines.push(`  [${i}] ${s.name ?? "?"}  ${screenSize(s)}${s.primary ? "  (primary)" : ""}`);
      });
      if (hello.virtual) lines.push(`virtual         ${screenSize(hello.virtual)}`);
      lines.push(`cursor          ${hello.cursor ? `${hello.cursor.x},${hello.cursor.y}` : "?"}`);
      if (hello.foreground) {
        lines.push(`foreground      ${JSON.stringify(hello.foreground.title ?? "")}  ${hello.foreground.process ?? ""}${hello.foreground.pid ? ` pid ${hello.foreground.pid}` : ""}`);
      }
      lines.push(`armed           ${hello.armed ? "yes" : "no"}  arm_ttl_ms=${hello.arm_ttl_ms}`);
      lines.push(`hotkey          ${hello.hotkey}  (按下即解除)`);
    } catch (error) {
      ok = false;
      lines.push(`hello           失败: ${errText(error)}`);
    } finally {
      try {
        await bridge.close();
      } catch {
        /* already closed */
      }
    }
  }

  console.log(lines.join("\n"));
  return ok ? EXIT_OK : EXIT_FAIL;
}

function lookDigest(result, writtenTo) {
  const image = result.image || {};
  const screen = result.screen || {};
  const cursor = result.cursor || {};
  const foreground = result.foreground || {};
  const lines = [];
  lines.push(
    `look #${result.look}  ${result.ms} ms  changed=${result.changed}  skipped=${result.skipped}  armed=${result.armed}`,
  );
  lines.push(
    `screen  ${screenSize(screen)}  ->  image ${image.w}x${image.h}  (scale ${fmtDec(result.scale, 3)} screen px / image px)`,
  );
  lines.push(`cursor  screen (${cursor.x},${cursor.y})  image (${cursor.ix},${cursor.iy})`);
  lines.push(
    `foreground  ${JSON.stringify(foreground.title ?? "")}  ${foreground.process ?? ""}${foreground.pid ? ` pid ${foreground.pid}` : ""}`,
  );
  lines.push(
    `jpeg  ${image.bytes ?? 0} bytes` + (writtenTo ? `  -> ${writtenTo}` : "  (加 --out FILE 可落盘)"),
  );
  return lines.join("\n");
}

async function cmdLook(argv) {
  const { opts } = parseCli(argv, {
    values: ["max-width", "quality", "monitor", "region", "out"],
    flags: ["skip-if-unchanged"],
  });
  const args = {};
  if (opts["max-width"] !== undefined) args.max_width = toInt(opts["max-width"], "max-width", 16, 8192);
  if (opts.quality !== undefined) args.quality = toInt(opts.quality, "quality", 1, 100);
  if (opts.monitor !== undefined) args.monitor = toInt(opts.monitor, "monitor", -2, 64);
  if (opts.region !== undefined) args.region = parseRegion(opts.region);
  if (opts["skip-if-unchanged"]) args.skip_if_unchanged = true;

  const result = await withBridge((bridge) => bridge.request("look", args, { timeoutMs: 30000 }), 20000);

  let writtenTo = null;
  if (opts.out) {
    const outPath = resolve(opts.out);
    const jpeg = result?.image?.jpeg || "";
    if (!jpeg) {
      console.log(`look --out: host 没有回传图像（skipped=${result?.skipped}），未写 ${outPath}`);
    } else {
      mkdirSync(dirname(outPath), { recursive: true });
      writeFileSync(outPath, Buffer.from(jpeg, "base64"));
      writtenTo = outPath;
    }
  }
  console.log(lookDigest(result, writtenTo));
  return EXIT_OK;
}

async function cmdAct(argv) {
  const { opts, pos } = parseCli(argv, { flags: ["dry-run"] });
  if (pos.length !== 1) throw new UsageError("act 需要且只需要一个参数: <json | @file>");

  const source = pos[0];
  let text = source;
  if (source.startsWith("@")) {
    const file = resolve(source.slice(1));
    try {
      // Windows editors (and PowerShell) like to prepend a BOM; JSON.parse hates it.
      text = readFileSync(file, "utf8").replace(/^\uFEFF/, "");
    } catch (error) {
      throw new UsageError(`读不到动作文件 ${file}: ${error.message}`, false);
    }
  }
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch (error) {
    throw new UsageError(`动作不是合法 JSON: ${error.message}`, false);
  }
  const actions = Array.isArray(parsed) ? parsed : Array.isArray(parsed?.actions) ? parsed.actions : null;
  if (!actions) throw new UsageError('动作 JSON 必须是动作数组，或 {"actions": [...]}', false);
  if (!actions.length) throw new UsageError("动作数组是空的", false);

  const args = { actions };
  if (opts["dry-run"] || parsed?.dry_run === true) args.dry_run = true;

  try {
    const result = await withBridge((bridge) => bridge.request("act", args, { timeoutMs: 120000 }), 20000);
    console.log(
      `act ok  performed=${result.performed}  dry_run=${result.dry_run}  armed=${result.armed}  ${result.ms} ms`,
    );
    if (result.cursor) console.log(`cursor  ${result.cursor.x},${result.cursor.y}`);
    const errors = Array.isArray(result.errors) ? result.errors : [];
    if (errors.length) {
      console.log(`errors  ${errors.length}`);
      for (const e of errors) console.log(`  - [${e.index ?? "?"}] ${e.message ?? JSON.stringify(e)}`);
    }
    console.log(`result  ${JSON.stringify(result)}`);
    return EXIT_OK;
  } catch (error) {
    if (error?.kind === "not_armed") {
      console.error(`act 被拒: ${errText(error)}`);
      console.error("提示: 先执行 deepdive arm（模型侧用 deepdive_arm），动作才会被 host 放行。");
      return EXIT_FAIL;
    }
    throw error;
  }
}

async function cmdWait(argv) {
  const { opts } = parseCli(argv, { values: ["timeout", "min-change"] });
  const args = {};
  if (opts.timeout !== undefined) args.timeout_ms = toInt(opts.timeout, "timeout", 0, 600000);
  if (opts["min-change"] !== undefined) {
    args.min_changed_percent = toNum(opts["min-change"], "min-change", 0, 100);
  }
  const result = await withBridge(
    (bridge) => bridge.request("wait", args, { timeoutMs: (args.timeout_ms ?? 8000) + 15000 }),
    20000,
  );
  console.log(
    `changed=${result.changed}  waited=${result.waited_ms} ms  diff=${fmtDec(result.diff_percent, 3)} %`,
  );
  console.log(`result  ${JSON.stringify(result)}`);
  return EXIT_OK;
}

async function cmdArm(argv) {
  const { opts } = parseCli(argv, { values: ["ttl"] });
  const args = { armed: true };
  if (opts.ttl !== undefined) args.ttl_ms = toInt(opts.ttl, "ttl", 1, 3600000);
  const result = await withBridge((bridge) => bridge.request("arm", args, { timeoutMs: 15000 }), 20000);
  console.log(
    `armed=${result.armed}  ttl=${result.ttl_ms} ms  left=${result.armed_ms_left} ms  hotkey=${result.hotkey}`,
  );
  console.log(`用户按 ${result.hotkey} 立刻解除。`);
  return EXIT_OK;
}

async function cmdDisarm(argv) {
  parseCli(argv, {});
  const result = await withBridge((bridge) => bridge.request("disarm", {}, { timeoutMs: 15000 }), 20000);
  console.log(`armed=${result.armed}`);
  return EXIT_OK;
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);
  return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
}

async function cmdBench(argv) {
  const { opts } = parseCli(argv, { values: ["n"] });
  const n = opts.n === undefined ? 5 : toInt(opts.n, "n", 1, 200);
  console.log(`bench look x${n}（默认参数，同一个常驻 host）`);
  const bridge = await openBridge(60000);
  try {
    const tCold = Date.now();
    await bridge.request("hello", {}, { timeoutMs: 60000 });
    console.log(`  host 冷启动 + hello: ${Date.now() - tCold} ms`);
    const samples = [];
    const bytes = [];
    let size = "";
    for (let i = 1; i <= n; i += 1) {
      const t0 = Date.now();
      const result = await bridge.request("look", {}, { timeoutMs: 60000 });
      const ms = Date.now() - t0;
      samples.push(ms);
      const b = result?.image?.bytes ?? 0;
      bytes.push(b);
      size = `${result?.image?.w}x${result?.image?.h}`;
      console.log(`  #${i}  ${ms} ms  ${b} bytes  ${size}  ${result?.skipped ? "skipped" : "jpg"}`);
    }
    const total = samples.reduce((a, b) => a + b, 0);
    const totalBytes = bytes.reduce((a, b) => a + b, 0);
    console.log(
      `=> min ${Math.min(...samples)} ms  median ${fmtDec(median(samples))} ms  max ${Math.max(...samples)} ms  mean ${fmtDec(total / samples.length)} ms`,
    );
    console.log(`=> ${fmtDec(totalBytes / bytes.length / 1024)} KB / frame（平均），图 ${size}`);
    return EXIT_OK;
  } finally {
    try {
      await bridge.close();
    } catch {
      /* the host is already gone */
    }
  }
}

// ---- install ---------------------------------------------------------------

function dshHome() {
  return process.env.DSH_HOME ? resolve(process.env.DSH_HOME) : join(homedir(), ".dsh");
}

function findDshShim() {
  const names = process.platform === "win32" ? ["dsh.cmd", "dsh.exe", "dsh.bat", "dsh"] : ["dsh"];
  const dirs = (process.env.PATH || "")
    .split(delimiter)
    .map((d) => d.trim().replace(/^"(.*)"$/, "$1"))
    .filter(Boolean);
  for (const dir of dirs) {
    for (const name of names) {
      const candidate = join(dir, name);
      try {
        if (existsSync(candidate) && statSync(candidate).isFile()) return candidate;
      } catch {
        /* unreadable PATH entry: keep looking */
      }
    }
  }
  return null;
}

/** Quote one argument for the command processor. */
function quoteForCmd(arg) {
  const text = String(arg);
  if (text === "") return '""';
  if (!/[\s"&|<>^()%!;,=]/.test(text)) return text;
  return `"${text.replace(/"/g, '\\"')}"`;
}

/**
 * Spawn the DSH CLI. The host builds ship a `dsh.cmd` shim, and Node >= 20.12
 * refuses to spawn .cmd/.bat without a shell (EINVAL), so on Windows the shim
 * goes through ComSpec with hand-built, fully quoted arguments and
 * `windowsVerbatimArguments` — no shell string ever contains user text unquoted.
 */
function spawnDsh(shim, args) {
  const opts = { stdio: ["ignore", "pipe", "pipe"], windowsHide: true };
  if (process.platform === "win32" && /\.(cmd|bat)$/i.test(shim)) {
    const comspec =
      process.env.ComSpec || process.env.COMSPEC || join(process.env.SystemRoot || "C:\\Windows", "System32", "cmd.exe");
    const line = [`"${shim}"`, ...args.map(quoteForCmd)].join(" ");
    return spawn(comspec, ["/d", "/s", "/c", `"${line}"`], { ...opts, windowsVerbatimArguments: true });
  }
  return spawn(shim, args, { ...opts, shell: false });
}

function collect(child) {
  return new Promise((resolvePromise, reject) => {
    let out = "";
    let err = "";
    child.stdout?.on("data", (d) => {
      out += d;
    });
    child.stderr?.on("data", (d) => {
      err += d;
    });
    child.on("error", reject);
    child.on("close", (code, signal) => resolvePromise({ code, signal, out, err }));
  });
}

const BUNDLE = "dsh-deepdive";

/** Read the profile package.json, make sure dsh.profile.bundles has BUNDLE. */
function ensureBundle(pkgPath) {
  let pkg = {};
  let created = false;
  if (existsSync(pkgPath)) {
    let raw;
    try {
      raw = readFileSync(pkgPath, "utf8");
    } catch (error) {
      throw new Error(`读不到 ${pkgPath}: ${error.message}`);
    }
    raw = raw.replace(/^\uFEFF/, ""); // editors on Windows add a BOM; JSON.parse does not accept it
    try {
      pkg = JSON.parse(raw);
    } catch (error) {
      throw new Error(`${pkgPath} 不是合法 JSON: ${error.message}`);
    }
    if (!pkg || typeof pkg !== "object" || Array.isArray(pkg)) throw new Error(`${pkgPath} 顶层不是对象`);
  } else {
    created = true;
  }

  if (!pkg.dsh || typeof pkg.dsh !== "object" || Array.isArray(pkg.dsh)) pkg.dsh = {};
  if (!pkg.dsh.profile || typeof pkg.dsh.profile !== "object" || Array.isArray(pkg.dsh.profile)) {
    pkg.dsh.profile = {};
  }
  if (!Array.isArray(pkg.dsh.profile.bundles)) pkg.dsh.profile.bundles = [];
  const bundles = pkg.dsh.profile.bundles;

  if (bundles.includes(BUNDLE)) {
    return `bundles: "${BUNDLE}" 已在 ${pkgPath}（共 ${bundles.length} 项），未改动`;
  }
  bundles.push(BUNDLE);
  mkdirSync(dirname(pkgPath), { recursive: true });
  writeFileSync(pkgPath, `${JSON.stringify(pkg, null, 2)}\n`, "utf8");
  return `bundles: ${created ? "新建" : "更新"} ${pkgPath} — 追加 "${BUNDLE}"（共 ${bundles.length} 项）`;
}

async function cmdInstall(argv) {
  const { opts } = parseCli(argv, { values: ["profile"] });
  const profile = opts.profile ?? "desktop";
  if (!/^[A-Za-z0-9._-]+$/.test(profile)) throw new UsageError(`--profile 只接受字母数字和 . _ -: ${profile}`);

  const pkgPath = join(dshHome(), "profiles", profile, "package.json");
  const spec = `link:${ROOT}`;
  const shim = findDshShim();
  let ok = true;

  if (!shim) {
    ok = false;
    console.error("找不到 dsh：PATH 里没有 dsh.cmd / dsh。把 DSH 的 bin 目录加进 PATH 再跑一次。");
  } else {
    const args = ["plugin", "--profile", profile, "add", spec];
    console.log(`$ ${shim} ${args.map(quoteForCmd).join(" ")}`);
    try {
      const r = await collect(spawnDsh(shim, args));
      if (r.out.trim()) process.stdout.write(`${r.out.trimEnd()}\n`);
      if (r.err.trim()) process.stderr.write(`${r.err.trimEnd()}\n`);
      console.log(`dsh plugin add: exit ${r.code}`);
      if (r.code !== 0) ok = false;
    } catch (error) {
      ok = false;
      console.error(`dsh plugin add 启动失败: ${errText(error)}`);
    }
  }

  console.log(ensureBundle(pkgPath));
  return ok ? EXIT_OK : EXIT_FAIL;
}

// ---- overlay (人用的桌面小条) -----------------------------------------------

const OVERLAY_USAGE = `DeepDive Overlay — 屏幕顶部的小条（Skydive 手感）

用法:
  deepdive overlay [options]

选项:
  --model ID       模型 id（默认 deepseek-v4.1-flash；DEEPDIVE_MODEL 也可设）
  --hotkey KEY     唤出热键（默认 ctrl+alt+space；Ctrl+Space 也会注册；支持 ctrl/alt/shift/win + a-z 0-9 space f1-f12 enter）
  --max-width N    截图最大宽度（像素，默认 1280）
  --voice          启动后直接进入语音聆听态（I'm all ears…）
  --check          只跑 DeepDiveOverlay.exe --print-config 打印解析后的配置 JSON（key 打码），不开窗、不调模型
  --help, -h       这份帮助

启动后:
  Ctrl+Alt+Space 唤出/收起 · Enter 开始（或给正在干活的它补一句）· Esc 分层停 ·
  Ctrl+Alt+Q / Ctrl+Alt+Esc / 「停止」急停 · 你一动鼠标它就暂停。缺 exe 或源码更新时会先调 overlay/build.mjs 的 buildOverlay() 编一次。

配置解析顺序: flags → DEEPDIVE_* 环境变量 → DSH 的 opencode-go 凭据 → 默认值。
`;

let cachedOverlay = null;

async function overlayBuild() {
  if (!cachedOverlay) {
    try {
      cachedOverlay = await import("../overlay/build.mjs");
    } catch (error) {
      throw new Error(`找不到 overlay 构建脚本 overlay/build.mjs: ${errText(error)}`);
    }
  }
  return cachedOverlay;
}

/** Make sure DeepDiveOverlay.exe exists and is up to date; return its path. */
async function resolveOverlayExe() {
  if (process.platform !== "win32") {
    throw new Error("DeepDive Overlay 是 Windows 程序（WinForms + .NET Framework 的 csc.exe）。");
  }
  const mod = await overlayBuild();
  if (typeof mod.buildOverlay !== "function") {
    throw new Error("overlay/build.mjs 没有导出 buildOverlay()");
  }
  let exe;
  try {
    exe = mod.buildOverlay({});
  } catch (error) {
    throw new Error(`overlay 构建失败: ${errText(error)}`);
  }
  if (!exe) exe = mod.OVERLAY_EXE;
  if (!exe || !existsSync(exe)) throw new Error(`overlay 构建没有产出 exe: ${exe ?? "?"}`);
  return String(exe);
}

/** `ctrl+alt+q` → `Ctrl+Alt+Q`; the default stays `Ctrl+Space`. */
function hotkeyLabel(raw) {
  if (!raw) return "Ctrl+Space";
  const named = { ctrl: "Ctrl", alt: "Alt", shift: "Shift", win: "Win", space: "Space", enter: "Enter", esc: "Esc", tab: "Tab" };
  return String(raw)
    .split("+")
    .map((part) => {
      const key = part.trim().toLowerCase();
      if (named[key]) return named[key];
      if (/^f([1-9]|1[0-2])$/.test(key)) return `F${key.slice(1)}`;
      return key.length === 1 ? key.toUpperCase() : key.charAt(0).toUpperCase() + key.slice(1);
    })
    .join("+");
}

/** Spawn a short-lived child (the overlay exe in --check mode) and wait for its exit code. */
function runToExit(exe, args, timeoutMs = 20000) {
  return new Promise((resolvePromise) => {
    let settled = false;
    const finish = (value) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      resolvePromise(value);
    };
    const child = spawn(exe, args, { stdio: "ignore", windowsHide: true });
    const timer = setTimeout(() => {
      try {
        child.kill();
      } catch {
        /* already gone */
      }
      finish({ code: null, timedOut: true });
    }, timeoutMs);
    child.on("error", (error) => finish({ code: null, error }));
    child.on("close", (code, signal) => finish({ code, signal }));
  });
}

async function cmdOverlay(argv) {
  if (argv.includes("--help") || argv.includes("-h") || argv[0] === "help") {
    process.stdout.write(OVERLAY_USAGE);
    return EXIT_OK;
  }
  const { opts, pos } = parseCli(argv, {
    values: ["model", "hotkey", "max-width"],
    flags: ["check", "voice"],
  });
  if (pos.length) throw new UsageError(`overlay 不接收位置参数: ${pos.join(" ")}`);

  const exeArgs = [];
  if (opts.model !== undefined) {
    if (!String(opts.model).trim()) throw new UsageError("--model 需要一个模型 id");
    exeArgs.push("--model", String(opts.model));
  }
  if (opts.hotkey !== undefined) {
    if (!String(opts.hotkey).trim()) throw new UsageError("--hotkey 需要一个热键，例如 ctrl+space");
    exeArgs.push("--hotkey", String(opts.hotkey));
  }
  if (opts["max-width"] !== undefined) {
    exeArgs.push("--max-width", String(toInt(opts["max-width"], "max-width", 16, 8192)));
  }
  if (opts.voice) exeArgs.push("--voice");

  // Missing or stale exe: buildOverlay() compiles it (and skips when the exe is fresh).
  const fused = resolve(ROOT, "game", "bin", "DeepDive.Game.exe");
  const useFusion = !opts.check && existsSync(fused);
  const exe = useFusion ? fused : await resolveOverlayExe();
  if (useFusion && !exeArgs.length) exeArgs.push("--overlay");

  if (opts.check) {
    const temp = join(tmpdir(), `deepdive-overlay-config-${process.pid}-${Date.now()}.json`);
    try {
      const r = await runToExit(exe, ["--print-config", temp, ...exeArgs], 20000);
      if (r.error) throw new Error(`overlay --print-config 启动失败: ${errText(r.error)}`);
      if (r.timedOut) throw new Error("overlay --print-config 超时（20 s）");
      if (r.code !== 0) throw new Error(`overlay --print-config 退出码 ${r.code}`);
      if (!existsSync(temp)) throw new Error(`overlay --print-config 没有写出 ${temp}`);
      const raw = readFileSync(temp, "utf8").replace(/^\uFEFF/, "").trim();
      if (!raw) throw new Error("overlay --print-config 写出的配置是空的");
      try {
        console.log(JSON.stringify(JSON.parse(raw), null, 2));
      } catch {
        console.log(raw);
      }
      return EXIT_OK;
    } finally {
      try {
        if (existsSync(temp)) rmSync(temp, { force: true });
      } catch {
        /* temp file: best effort */
      }
    }
  }

  const child = spawn(exe, exeArgs, { detached: true, stdio: "ignore" });
  let spawnError = null;
  child.on("error", (error) => {
    spawnError = error;
  });
  child.unref();
  await new Promise((done) => setTimeout(done, 200));
  if (spawnError) throw new Error(`overlay 启动失败: ${errText(spawnError)}`);
  console.log(`DeepDive Overlay 已启动 — 按 ${hotkeyLabel(opts.hotkey)} 唤出`);
  return EXIT_OK;
}

// ---- game companion (the 6.3astra edition, merged in) ----------------------

async function cmdGame(argv) {
  if (argv.includes("--help") || argv.includes("-h")) {
    console.log(
      [
        "deepdive game — DeepDive 游戏搭档（统一版）",
        "",
        "用法:",
        "  deepdive game",
        "",
        "启动 game/bin/DeepDive.Game.exe：《酒鬼女神的酒诡》专用搭子 —— 窗口内虚拟指针、",
        "与桌面悬浮条共用独立指针和同一进程，Ctrl+G 切换模式。使用",
        "同一份 DSH opencode-go 凭据（deepseek-v4.1-flash）。",
        "没有 exe 时先跑 game/build.ps1 编译。",
      ].join("\n"),
    );
    return EXIT_OK;
  }
  const exe = resolve(ROOT, "game", "bin", "DeepDive.Game.exe");
  if (argv.length) throw new UsageError("game 不接受位置参数。");
  if (process.platform !== "win32") throw new Error("游戏搭档需要 Windows。");
  if (!existsSync(exe)) {
    execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-File", resolve(ROOT, "game", "build.ps1")],
      { stdio: "pipe", windowsHide: true, timeout: 60000 });
  }
  const child = spawn(exe, ["--game"], { detached: true, stdio: "ignore" });
  await new Promise((done, fail) => { child.once("spawn", done); child.once("error", fail); });
  child.unref();
  console.log("DeepDive 游戏搭档已启动（DeepDive.Game.exe）");
  return EXIT_OK;
}

// ---- entry -----------------------------------------------------------------

async function main(argv) {
  const [name, ...rest] = argv;
  if (!name) {
    process.stderr.write(USAGE);
    return EXIT_USAGE;
  }
  if (name === "--help" || name === "-h" || name === "help") {
    process.stdout.write(USAGE);
    return EXIT_OK;
  }
  if (name === "version" || name === "--version" || name === "-v") {
    console.log(`deepdive ${VERSION}`);
    return EXIT_OK;
  }
  try {
    switch (name) {
      case "doctor":
        return await cmdDoctor(rest);
      case "look":
        return await cmdLook(rest);
      case "act":
        return await cmdAct(rest);
      case "wait":
        return await cmdWait(rest);
      case "arm":
        return await cmdArm(rest);
      case "disarm":
        return await cmdDisarm(rest);
      case "bench":
        return await cmdBench(rest);
      case "install":
        return await cmdInstall(rest);
      case "overlay":
        return await cmdOverlay(rest);
      case "game":
        return await cmdGame(rest);
      default:
        throw new UsageError(`未知命令: ${name}`);
    }
  } catch (error) {
    if (error instanceof UsageError) {
      process.stderr.write(`deepdive: ${error.message}\n`);
      if (error.showUsage) process.stderr.write(`\n${USAGE}`);
      else process.stderr.write(`提示: deepdive act \x27[{"type":"move","x":100,"y":200}]\x27 或 @actions.json\n`);
      return EXIT_USAGE;
    }
    process.stderr.write(`deepdive: ${errText(error)}\n`);
    return EXIT_FAIL;
  }
}

process.exitCode = await main(process.argv.slice(2));
