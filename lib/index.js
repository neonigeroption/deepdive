// DeepDive — DSH plugin that gives an agent screen vision and its own mouse/keyboard.
// Tools: deepdive_look / deepdive_act / deepdive_wait / deepdive_arm.
// No @deepseek-ai/* import: linked installs cannot resolve them, so the tool
// wrapper below is written by hand and returns the registry-ready shape.
import { Buffer } from "node:buffer";
import { mkdirSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { HostBridge, HostError } from "./bridge.js";
import { assertActions, scaleOf, screenToImage, toScreenActions } from "./coords.js";
import { Guard } from "./guard.js";

export const name = "deepdive";
export const inject = ["tools", "systemPrompt"];

const DEFAULT_TTL_MS = 120000;
const HOTKEY = "ctrl+alt+q";

export const GUIDANCE = `DeepDive（你的眼睛和手，Windows 桌面）:

1. 先看再说 — 描述屏幕之前先 deepdive_look。没看过就不要断言屏幕上有什么。
2. 坐标 100% 用最近一次 look 打的 image 坐标 — deepdive_act 里的 x / y / from / to 全是那一次 digest 印出来的 image px；插件用那一次的 screen rect 换算成屏幕像素。窗口一动就重新 look、重新取坐标，不要凭记忆点坐标、不要用旧 look 的坐标。
3. 动之前必须 deepdive_arm — 没 arm 时 deepdive_act 会被拒（not_armed）。一批动作前 arm 一次即可：默认 TTL 120 秒，每成功执行一个动作都会续期。用户只要按 Ctrl+Alt+Q 就会立刻解除武装、所有动作立刻停手 —— 那是用户的紧急刹车，绝不要去绕过它或偷偷重新 arm 覆盖它。
4. 做完就等 — 动作之后 deepdive_wait 等界面变化（别写死 sleep），再 deepdive_look 确认结果；UI 是异步的，刚点完的下一秒常常还没变。
5. region 是屏幕像素 — deepdive_look / deepdive_wait 的 region 是 [x,y,w,h] 的 SCREEN px，不是 image px。monitor: 省略或 -2 = 主屏，-1 = 整个虚拟桌面，>=0 = 第 N 块屏。
6. 拿不准就再看一眼 — 找不到目标时用更小的 region + 更大的 max_width 再看一眼，而不是猜坐标。
7. 一次最多 64 个动作。不确定坐标时先用 dry_run:true 校验再真跑；错误会在 errors[] 里逐条回报。`;

// ---- module state (one engine per host process) ---------------------------
let bridge = null; // lazily created singleton
let lastShot = null; // { screen:{x,y,w,h}, image:{w,h}, look }  — the mapping used by deepdive_act
let attachmentsSvc = null; // ctx.get("attachments") when available
let guard = new Guard({ ttlMs: DEFAULT_TTL_MS });
let bridgeExe = null;
let bridgeTimeoutMs = 20000;

function toNumber(value, fallback = 0) {
  const n = Number(value);
  return Number.isFinite(n) ? n : fallback;
}

function round2(n) {
  return Math.round(n * 100) / 100;
}

/** Plain decimal for scales and coordinates in digests (no exponent, no noise). */
function fmt(n) {
  const v = Number(n);
  if (!Number.isFinite(v)) return "?";
  return String(Math.round(v * 1e6) / 1e6);
}

function throwIfAborted(exec) {
  if (exec && exec.signal && exec.signal.aborted) {
    throw new Error("deepdive: the call was aborted");
  }
}

function ensureBridge() {
  if (bridge) return bridge;
  const b = new HostBridge({ exe: bridgeExe ?? undefined, requestTimeoutMs: bridgeTimeoutMs });
  b.onEvent((event) => {
    // {event:"disarmed",reason:"hotkey"|"ttl"} — the host dropped arming (panic key or TTL).
    guard.applyHostEvent(event);
  });
  bridge = b;
  return b;
}

function resolveAttachments(ctx) {
  try {
    if (ctx && typeof ctx.get === "function") {
      const svc = ctx.get("attachments");
      if (svc && typeof svc.saveImage === "function") {
        attachmentsSvc = svc;
        return svc;
      }
    }
  } catch {
    // the attachments service is optional
  }
  return attachmentsSvc;
}

/** The one wrapper we need: registry-ready tool shape, no external schema library. */
function defineTool(options) {
  const tool = {
    name: options.name,
    description: options.description,
    parameters: options.parameters ?? { type: "object", properties: {} },
    output: {
      schema: options.output?.schema ?? { type: "object" },
      render(args, value) {
        if (typeof options.output?.render === "function") return options.output.render(args, value);
        return [{ type: "text", text: typeof value === "string" ? value : JSON.stringify(value) }];
      },
    },
    execute: options.execute,
  };
  if (Number.isFinite(options.timeoutMs) && options.timeoutMs > 0) tool.timeoutMs = options.timeoutMs;
  if (typeof options.isConcurrencySafe === "function") {
    tool.isConcurrencySafe = (args) => options.isConcurrencySafe(args);
  }
  return tool;
}

// ---- digest text (the part the model reads) -------------------------------

function foregroundText(foreground) {
  if (!foreground || typeof foreground !== "object") return "(unknown)";
  const title = typeof foreground.title === "string" && foreground.title ? foreground.title : "(no title)";
  const proc = typeof foreground.process === "string" && foreground.process ? foreground.process : "?";
  const pid = toNumber(foreground.pid, 0);
  return `"${title}" (${proc}, pid ${pid})`;
}

function lookDigest(v) {
  const s = v.screen;
  const lines = [
    `DeepDive look #${v.look} · screen ${s.w}×${s.h} @ (${s.x},${s.y}) → image ${v.image.w}×${v.image.h} · scale ${fmt(v.scaleX)} screen px per image px (x), ${fmt(v.scaleY)} (y)`,
    `坐标用本次 look 的 IMAGE px: screen_x = ${s.x} + image_x × ${fmt(v.scaleX)} ; screen_y = ${s.y} + image_y × ${fmt(v.scaleY)}`,
    `cursor image (${v.cursor.ix}, ${v.cursor.iy}) = screen (${v.cursor.x}, ${v.cursor.y}) · foreground: ${foregroundText(v.foreground)}`,
    `changed=${v.changed}${v.skipped ? " (skipped: unchanged since the last look, no new frame)" : ""} · armed=${v.armed} · ${v.ms} ms`,
  ];
  if (!v.attachment && v.imagePath) lines.push(`frame 已写入文件（未挂 attachments 服务）: ${v.imagePath}`);
  if (!v.attachment && !v.imagePath && !v.skipped) lines.push("frame 没有拿到（host 返回的 jpeg 为空）");
  return lines.join("\n");
}

function actDigest(v) {
  const c = v.cursor;
  const where = c.ix === null || c.iy === null ? "image (no look yet)" : `image (${c.ix}, ${c.iy})`;
  const lines = [
    `DeepDive act · performed ${v.performed}/${v.total} (unit=${v.unit}, dry_run=${v.dry_run}) · cursor screen (${c.x}, ${c.y}) = ${where} · armed=${v.armed} · ${v.ms} ms`,
  ];
  if (v.errors.length > 0) lines.push(`errors: ${v.errors.join(" | ")}`);
  lines.push(
    v.armed
      ? "→ deepdive_look 确认结果（坐标变了就重新取 image px）"
      : "→ 已不是 armed 状态：下一批动作前重新 deepdive_arm（用户按 Ctrl+Alt+Q 可随时停手）",
  );
  return lines.join("\n");
}

function waitDigest(v) {
  return v.changed
    ? `DeepDive wait · changed=true · waited ${v.waited_ms} ms · diff ${v.diff_percent}% → 现在 deepdive_look 看一眼新界面`
    : `DeepDive wait · changed=false · waited ${v.waited_ms} ms · diff ${v.diff_percent}% → 界面没动；换个 timeout 再等，或者直接 deepdive_look 确认`;
}

function armDigest(v) {
  if (!v.armed) return `DeepDive disarmed · deepdive_act 会被拒（not_armed），要用先 deepdive_arm`;
  return `DeepDive armed · TTL ${v.ttl_ms} ms（还剩 ${v.armed_ms_left} ms）· 用户按 ${v.hotkey} 立刻解除武装并让所有动作停手`;
}

// ---- tool schemas ---------------------------------------------------------

const lookSchema = {
  type: "object",
  properties: {
    monitor: {
      type: "integer",
      description: "which screen: -2 or omitted = primary, -1 = the whole virtual desktop, >=0 = screens[i]",
    },
    region: {
      type: "array",
      items: { type: "integer" },
      description: "[x, y, w, h] in SCREEN pixels (not image px) — crops the capture to that rectangle",
    },
    max_width: { type: "integer", description: "longest image edge in px, 64..4096 (default 1280)" },
    quality: { type: "integer", description: "JPEG quality 30..95 (default 80)" },
    skip_if_unchanged: {
      type: "boolean",
      description: "when true and the screen did not change since the last look, return the digest only (no image)",
    },
  },
  additionalProperties: false,
};

const actSchema = {
  type: "object",
  properties: {
    actions: {
      type: "array",
      description:
        "1..64 actions, executed in order. Coordinates are IMAGE pixels from the digest of the most recent deepdive_look (or SCREEN pixels if unit=\"screen\").",
      items: {
        type: "object",
        properties: {
          type: { type: "string", enum: ["move", "click", "drag", "scroll", "type", "key", "wait"] },
          x: { type: "number", description: "image px — move/click target (optional for scroll: move the cursor there first)" },
          y: { type: "number", description: "image px — move/click target" },
          from: {
            oneOf: [
              {
                type: "object",
                properties: { x: { type: "number" }, y: { type: "number" } },
                required: ["x", "y"],
                additionalProperties: false,
              },
              { type: "array", items: { type: "number" } },
            ],
            description: "drag start, {x,y} or [x,y] in image px",
          },
          to: {
            oneOf: [
              {
                type: "object",
                properties: { x: { type: "number" }, y: { type: "number" } },
                required: ["x", "y"],
                additionalProperties: false,
              },
              { type: "array", items: { type: "number" } },
            ],
            description: "drag end, {x,y} or [x,y] in image px",
          },
          button: { type: "string", enum: ["left", "right", "middle"] },
          count: { type: "integer", description: "click count 1..5 (default 1)" },
          duration_ms: { type: "integer", description: "drag duration 20..5000 ms (default 300)" },
          dy: { type: "integer", description: "scroll: positive = up" },
          dx: { type: "integer", description: "scroll: positive = right" },
          text: { type: "string", description: "type: unicode text; \\n presses Enter (max 20000 chars)" },
          keys: {
            type: "array",
            items: { type: "string" },
            description: 'key: chord, pressed in order and released in reverse, e.g. ["ctrl","shift","s"] (max 6)',
          },
          ms: { type: "integer", description: "wait: 0..15000 ms" },
        },
        required: ["type"],
        additionalProperties: true,
      },
    },
    unit: {
      type: "string",
      enum: ["image", "screen"],
      description:
        'coordinate space of `actions`: "image" (default) = image px of the last deepdive_look, converted for you; "screen" = raw screen px, sent as-is',
    },
    dry_run: { type: "boolean", description: "validate and count the actions without touching the mouse or keyboard" },
  },
  required: ["actions"],
  additionalProperties: false,
};

const waitSchema = {
  type: "object",
  properties: {
    timeout_ms: { type: "integer", description: "how long to wait for a change, 20..120000 (default 8000)" },
    interval_ms: { type: "integer", description: "sampling interval, 20..2000 (default 120)" },
    min_changed_percent: { type: "number", description: "how much of the region must differ to count as changed (default 0.4)" },
    region: { type: "array", items: { type: "integer" }, description: "[x, y, w, h] in SCREEN pixels (not image px)" },
    monitor: { type: "integer", description: "-2/omitted = primary, -1 = virtual desktop, >=0 = screens[i]" },
  },
  additionalProperties: false,
};

const armSchema = {
  type: "object",
  properties: {
    armed: { type: "boolean", description: "true (default) arms input; false disarms immediately" },
    ttl_ms: { type: "integer", description: "arming lifetime in ms, 1000..3600000 (default 120000)" },
  },
  additionalProperties: false,
};

const lookOutputSchema = {
  type: "object",
  properties: {
    look: { type: "integer" },
    changed: { type: "boolean" },
    skipped: { type: "boolean" },
    scale: { type: "number" },
    digest: { type: "string" },
  },
  additionalProperties: true,
};

const actOutputSchema = {
  type: "object",
  properties: {
    performed: { type: "integer" },
    errors: { type: "array", items: { type: "string" } },
    armed: { type: "boolean" },
    ms: { type: "number" },
    digest: { type: "string" },
  },
  additionalProperties: true,
};

const waitOutputSchema = {
  type: "object",
  properties: {
    changed: { type: "boolean" },
    waited_ms: { type: "integer" },
    diff_percent: { type: "number" },
    digest: { type: "string" },
  },
  additionalProperties: true,
};

const armOutputSchema = {
  type: "object",
  properties: {
    armed: { type: "boolean" },
    ttl_ms: { type: "integer" },
    hotkey: { type: "string" },
    digest: { type: "string" },
  },
  additionalProperties: true,
};

function textOnly(value) {
  const text = typeof value?.digest === "string" ? value.digest : String(value);
  return [{ type: "text", text }];
}

// ---- tools ----------------------------------------------------------------

function makeTools(ctx) {
  const look = defineTool({
    name: "deepdive_look",
    description:
      "Look at the Windows desktop through a screenshot. Returns a text digest — look #, screen rect → image size, the exact scale in screen px per image px, the cursor in image px, the foreground window, the changed flag and the elapsed ms — plus the JPEG frame itself. " +
      "Every coordinate you pass to deepdive_act is an IMAGE pixel taken from this look's digest (the plugin converts it to screen px using that look's screen rect). " +
      "`region` is [x, y, w, h] in SCREEN pixels, NOT image pixels. Call this before describing the screen and again after acting.",
    parameters: lookSchema,
    output: {
      schema: lookOutputSchema,
      render: (args, value) => {
        const parts = [{ type: "text", text: typeof value?.digest === "string" ? value.digest : String(value) }];
        const att = value?.attachment;
        if (att && att.attachmentId) {
          parts.push({
            type: "image",
            attachment: {
              attachmentId: att.attachmentId,
              mediaType: att.mediaType,
              bytes: att.bytes,
              width: att.width,
              height: att.height,
            },
          });
        } else if (value?.imagePath) {
          parts.push({ type: "text", text: `（没有 attachment 引用；截图文件在 ${value.imagePath}）` });
        }
        return parts;
      },
    },
    timeoutMs: 60000,
    isConcurrencySafe: () => false,
    execute: async (args, exec) => {
      const a = args ?? {};
      throwIfAborted(exec);
      const hostArgs = {};
      for (const key of ["monitor", "region", "max_width", "quality", "skip_if_unchanged"]) {
        if (a[key] !== undefined && a[key] !== null) hostArgs[key] = a[key];
      }
      const r = await ensureBridge().request("look", hostArgs, { timeoutMs: 45000 });

      const screen = {
        x: toNumber(r?.screen?.x, 0),
        y: toNumber(r?.screen?.y, 0),
        w: toNumber(r?.screen?.w, 0),
        h: toNumber(r?.screen?.h, 0),
      };
      const image = { w: toNumber(r?.image?.w, 0), h: toNumber(r?.image?.h, 0) };
      const look = toNumber(r?.look, 0);
      // Remember the mapping for deepdive_act (screen rect + image size + look id).
      lastShot = { screen, image, look };
      const scaleX = screen.w > 0 && image.w > 0 ? scaleOf(lastShot) : 0;
      const scaleY = screen.h > 0 && image.h > 0 ? screen.h / image.h : 0;

      // ---- the frame -------------------------------------------------------
      const b64 = typeof r?.image?.jpeg === "string" ? r.image.jpeg : "";
      const skipped = r?.skipped === true;
      let attachment = null;
      let imagePath = null;
      if (b64 && !skipped) {
        const data = Buffer.from(b64, "base64");
        const svc = resolveAttachments(ctx);
        if (svc) {
          try {
            const ref = await svc.saveImage({ data, mediaType: "image/jpeg", name: `deepdive-look-${look}.jpg` });
            attachment = {
              attachmentId: ref?.attachmentId ?? null,
              mediaType: ref?.mediaType ?? "image/jpeg",
              bytes: toNumber(ref?.bytes, data.length),
              width: toNumber(ref?.width, image.w),
              height: toNumber(ref?.height, image.h),
            };
          } catch {
            attachment = null;
          }
        }
        if (!attachment) {
          try {
            const dir = join(tmpdir(), "deepdive");
            mkdirSync(dir, { recursive: true });
            imagePath = join(dir, `look-${look || Date.now()}.jpg`);
            writeFileSync(imagePath, data);
          } catch {
            imagePath = null;
          }
        }
      }

      // ---- cursor: screen + the same point in image px ----------------------
      const cursorScreen = { x: toNumber(r?.cursor?.x, 0), y: toNumber(r?.cursor?.y, 0) };
      const mapped = scaleX > 0 ? screenToImage(cursorScreen, lastShot) : null;
      const value = {
        look,
        changed: r?.changed === true,
        skipped,
        screen,
        image: { w: image.w, h: image.h, bytes: toNumber(r?.image?.bytes, attachment?.bytes ?? 0) },
        scale: scaleX,
        scaleX,
        scaleY,
        cursor: {
          x: cursorScreen.x,
          y: cursorScreen.y,
          ix: Number.isFinite(Number(r?.cursor?.ix)) ? Number(r.cursor.ix) : (mapped?.x ?? null),
          iy: Number.isFinite(Number(r?.cursor?.iy)) ? Number(r.cursor.iy) : (mapped?.y ?? null),
        },
        foreground: r?.foreground ?? null,
        armed: r?.armed === true,
        ms: toNumber(r?.ms, 0),
        attachment,
        imagePath,
        digest: "",
      };
      value.digest = lookDigest(value);
      return value;
    },
  });

  const act = defineTool({
    name: "deepdive_act",
    description:
      "Move the mouse / click / drag / scroll / type / press keys on the Windows desktop. " +
      "Coordinates in `actions` are IMAGE pixels from the digest of the most recent deepdive_look (unit defaults to \"image\"); the plugin converts them to screen px with that look's screen rect. " +
      "You must call deepdive_arm before a real (non dry_run) batch, otherwise the action is rejected. " +
      "The user can stop everything instantly with Ctrl+Alt+Q. Returns performed count, per-action errors, the cursor afterwards, the armed state and the elapsed ms. " +
      "After acting, call deepdive_wait and then deepdive_look again to confirm what happened.",
    parameters: actSchema,
    output: {
      schema: actOutputSchema,
      render: (args, value) => textOnly(value),
    },
    timeoutMs: 180000,
    isConcurrencySafe: () => false,
    execute: async (args, exec) => {
      const a = args ?? {};
      throwIfAborted(exec);
      const unit = a.unit === "screen" ? "screen" : "image";
      assertActions(a.actions);
      if (unit === "image" && !lastShot) {
        throw new Error(
          'deepdive_act has no coordinate mapping yet: call deepdive_look first and take the image px from its digest (or pass unit:"screen" to send raw screen pixels)',
        );
      }
      const screenActions = toScreenActions(a.actions, unit === "image" ? lastShot : null, unit);
      const hostArgs = { actions: screenActions };
      if (a.dry_run === true) hostArgs.dry_run = true;

      const waitBudget = a.actions.reduce((sum, item) => {
        if (item && typeof item === "object" && String(item.type).toLowerCase() === "wait") {
          return sum + Math.max(0, toNumber(item.ms, 0));
        }
        return sum;
      }, 0);
      const timeoutMs = Math.min(180000, 15000 + waitBudget);

      let r;
      try {
        r = await ensureBridge().request("act", hostArgs, { timeoutMs });
      } catch (err) {
        if (err instanceof HostError && err.kind === "not_armed") {
          guard.disarm();
          throw new HostError(
            `not armed: call deepdive_arm first (armed:true), then send these actions again — the user can also stop everything instantly with ${HOTKEY}.`,
            "not_armed",
          );
        }
        throw err;
      }

      const cursorScreen = { x: toNumber(r?.cursor?.x, 0), y: toNumber(r?.cursor?.y, 0) };
      const mapped = lastShot ? screenToImage(cursorScreen, lastShot) : null;
      const value = {
        performed: toNumber(r?.performed, 0),
        total: a.actions.length,
        dry_run: r?.dry_run === true,
        errors: Array.isArray(r?.errors) ? r.errors.map((e) => String(e)) : [],
        cursor: {
          x: cursorScreen.x,
          y: cursorScreen.y,
          ix: mapped ? round2(mapped.x) : null,
          iy: mapped ? round2(mapped.y) : null,
        },
        armed: r?.armed === true,
        ms: toNumber(r?.ms, 0),
        unit,
        look: lastShot?.look ?? null,
        digest: "",
      };
      if (value.armed) guard.arm(guard.ttlMs);
      else guard.disarm();
      value.digest = actDigest(value);
      return value;
    },
  });

  const wait = defineTool({
    name: "deepdive_wait",
    description:
      "Wait until the screen (or a region of it) actually changes — a real wait, not a blind sleep. " +
      "Use it after deepdive_act to let the UI settle, then deepdive_look to see the new state. " +
      "Returns whether it changed, how long it waited and the changed percentage. `region` is [x, y, w, h] in SCREEN pixels.",
    parameters: waitSchema,
    output: {
      schema: waitOutputSchema,
      render: (args, value) => textOnly(value),
    },
    timeoutMs: 150000,
    isConcurrencySafe: () => false,
    execute: async (args, exec) => {
      const a = args ?? {};
      throwIfAborted(exec);
      const hostArgs = {};
      for (const key of ["timeout_ms", "interval_ms", "min_changed_percent", "region", "monitor"]) {
        if (a[key] !== undefined && a[key] !== null) hostArgs[key] = a[key];
      }
      const requested = toNumber(a.timeout_ms, 8000);
      const timeoutMs = Math.min(140000, Math.max(8000, requested) + 15000);
      const r = await ensureBridge().request("wait", hostArgs, { timeoutMs });
      const value = {
        changed: r?.changed === true,
        waited_ms: toNumber(r?.waited_ms, 0),
        diff_percent: toNumber(r?.diff_percent, 0),
        digest: "",
      };
      value.digest = waitDigest(value);
      return value;
    },
  });

  const arm = defineTool({
    name: "deepdive_arm",
    description:
      "Arm or disarm DeepDive input. Armed actions are accepted by deepdive_act only while armed. " +
      "The TTL (default 120000 ms) expires on its own and every performed action refreshes it. " +
      `The user can disarm at any moment with ${HOTKEY} — that is their emergency stop. ` +
      "Pass { armed: false } to disarm immediately.",
    parameters: armSchema,
    output: {
      schema: armOutputSchema,
      render: (args, value) => textOnly(value),
    },
    timeoutMs: 20000,
    isConcurrencySafe: () => false,
    execute: async (args, exec) => {
      const a = args ?? {};
      throwIfAborted(exec);
      const armed = a.armed !== false;
      const hostArgs = { armed };
      if (a.ttl_ms !== undefined && a.ttl_ms !== null) hostArgs.ttl_ms = a.ttl_ms;
      const r = await ensureBridge().request("arm", hostArgs, { timeoutMs: 10000 });
      const value = {
        armed: r?.armed === true,
        ttl_ms: toNumber(r?.ttl_ms, 0),
        hotkey: typeof r?.hotkey === "string" ? r.hotkey : HOTKEY,
        armed_ms_left: toNumber(r?.armed_ms_left, 0),
        digest: "",
      };
      if (value.armed) guard.arm(value.ttl_ms > 0 ? value.ttl_ms : guard.ttlMs);
      else guard.disarm();
      value.digest = armDigest(value);
      return value;
    },
  });

  return [look, act, wait, arm];
}

// ---- plugin entry ---------------------------------------------------------

export function apply(ctx, config = {}) {
  const cfg = config ?? {};
  if (Number.isFinite(Number(cfg.ttlMs)) && Number(cfg.ttlMs) > 0) {
    guard = new Guard({ ttlMs: Number(cfg.ttlMs) });
  }
  if (typeof cfg.exe === "string" && cfg.exe) bridgeExe = cfg.exe;
  if (Number.isFinite(Number(cfg.requestTimeoutMs)) && Number(cfg.requestTimeoutMs) > 0) {
    bridgeTimeoutMs = Number(cfg.requestTimeoutMs);
  }

  // attachments may be mounted later: read it now, and again once injected.
  resolveAttachments(ctx);
  if (typeof ctx.inject === "function") {
    try {
      ctx.inject(["attachments"], (scoped) => {
        resolveAttachments(scoped);
      });
    } catch {
      // optional service — the temp-file fallback covers its absence
    }
  }

  for (const tool of makeTools(ctx)) ctx.tools.register(tool);

  if (ctx.systemPrompt && typeof ctx.systemPrompt.section === "function") {
    ctx.systemPrompt.section({ name: "plugin:deepdive", order: 300, text: GUIDANCE });
  }

  if (typeof ctx.effect === "function") {
    ctx.effect(
      () => () => {
        const running = bridge;
        bridge = null;
        return running ? running.close() : undefined;
      },
      "deepdive: host",
    );
  }
}
