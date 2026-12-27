// Image <-> screen coordinate mapping. Pure functions: no I/O, no module state.
//
// shot = { screen: { x, y, w, h }, image: { w, h } }   (screen rect in screen px, image size in image px)
// scale = screen px per image px:
//   screen_x = screen.x + image_x * scaleX     scaleX = screen.w / image.w
//   screen_y = screen.y + image_y * scaleY     scaleY = screen.h / image.h
// scaleX and scaleY are kept separate because the host resizes to an integer
// image height — on a window whose aspect is not exact they differ in the 4th decimal.

const MAX_ACTIONS = 64;
const COORD_TYPES = new Set(["move", "click", "drag", "scroll"]);

function typeName(value) {
  if (value === null) return "null";
  if (Array.isArray(value)) return "array";
  return typeof value;
}

function num(value) {
  const n = Number(value);
  return Number.isFinite(n) ? n : NaN;
}

function round2(n) {
  return Math.round(n * 100) / 100;
}

/** Validate + normalize a shot into the internal metric. */
function metric(shot) {
  if (!shot || typeof shot !== "object") throw new Error("shot is required (the screen rect + image size of a look)");
  const screen = shot.screen;
  const image = shot.image;
  if (!screen || typeof screen !== "object") throw new Error("shot.screen {x,y,w,h} is required");
  if (!image || typeof image !== "object") throw new Error("shot.image {w,h} is required");
  const x = num(screen.x);
  const y = num(screen.y);
  const w = num(screen.w);
  const h = num(screen.h);
  const iw = num(image.w);
  const ih = num(image.h);
  if (!Number.isFinite(x) || !Number.isFinite(y)) throw new Error("shot.screen.x/y must be numbers");
  if (!(w > 0) || !(h > 0)) throw new Error(`shot.screen.w/h must be positive (got ${screen.w}×${screen.h})`);
  if (!(iw > 0) || !(ih > 0)) throw new Error(`shot.image.w/h must be positive (got ${image.w}×${image.h})`);
  return { x, y, w, h, iw, ih, ax: w / iw, ay: h / ih };
}

/** A point is {x,y} or [x,y]. */
function point(value, label = "point") {
  if (Array.isArray(value) && value.length >= 2) {
    const x = num(value[0]);
    const y = num(value[1]);
    if (!Number.isFinite(x) || !Number.isFinite(y)) throw new Error(`${label} must be two numbers, got [${value[0]}, ${value[1]}]`);
    return { x, y };
  }
  if (value && typeof value === "object") {
    const x = num(value.x);
    const y = num(value.y);
    if (!Number.isFinite(x) || !Number.isFinite(y)) throw new Error(`${label} needs numeric x and y (got x=${value.x}, y=${value.y})`);
    return { x, y };
  }
  throw new Error(`${label} must be {x,y} or [x,y] (got ${typeName(value)})`);
}

/** A region is [x,y,w,h] in image space. */
function region(value) {
  if (!Array.isArray(value) || value.length !== 4) throw new Error("region must be [x, y, w, h]");
  const out = value.map((v) => num(v));
  if (out.some((v) => !Number.isFinite(v))) throw new Error("region must contain four numbers: [x, y, w, h]");
  if (!(out[2] > 0) || !(out[3] > 0)) throw new Error("region w/h must be positive");
  return out;
}

/** screen px per image px, x axis. */
export function scaleOf(shot) {
  return metric(shot).ax;
}

/** screen px per image px, y axis (throws the same way as scaleOf). */
export function scaleYOf(shot) {
  return metric(shot).ay;
}

/** Image px -> integer screen px. */
export function imageToScreen(pointValue, shot) {
  const m = metric(shot);
  const p = point(pointValue);
  return {
    x: Math.round(m.x + p.x * m.ax),
    y: Math.round(m.y + p.y * m.ay),
  };
}

/** Screen px -> float image px. */
export function screenToImage(pointValue, shot) {
  const m = metric(shot);
  const p = point(pointValue);
  return {
    x: round2((p.x - m.x) / m.ax),
    y: round2((p.y - m.y) / m.ay),
  };
}

/** Clamp an image-space point inside the image (0..w-1, 0..h-1). */
export function clampPoint(pointValue, shot) {
  const m = metric(shot);
  const p = point(pointValue);
  return {
    x: Math.min(Math.max(p.x, 0), Math.max(0, m.iw - 1)),
    y: Math.min(Math.max(p.y, 0), Math.max(0, m.ih - 1)),
  };
}

/** [x,y,w,h] in image space -> [x,y,w,h] in screen px, clamped to the screen rect. */
export function regionToScreen(regionValue, shot) {
  const m = metric(shot);
  const r = region(regionValue);
  const x0 = m.x + r[0] * m.ax;
  const y0 = m.y + r[1] * m.ay;
  const x1 = x0 + r[2] * m.ax;
  const y1 = y0 + r[3] * m.ay;
  const left = Math.max(Math.min(x0, x1), m.x);
  const top = Math.max(Math.min(y0, y1), m.y);
  const right = Math.min(Math.max(x0, x1), m.x + m.w);
  const bottom = Math.min(Math.max(y0, y1), m.y + m.h);
  return [
    Math.round(left),
    Math.round(top),
    Math.max(1, Math.round(right - left)),
    Math.max(1, Math.round(bottom - top)),
  ];
}

/**
 * Validate the action list a model handed us. Throws a readable Error;
 * returns the same array when it is fine.
 */
export function assertActions(actions) {
  if (!Array.isArray(actions)) {
    throw new Error(`actions must be a non-empty array of action objects (got ${typeName(actions)})`);
  }
  if (actions.length === 0) {
    throw new Error("actions is empty: give at least one action");
  }
  if (actions.length > MAX_ACTIONS) {
    throw new Error(`actions has ${actions.length} entries; at most ${MAX_ACTIONS} are allowed per call — split the batch`);
  }
  for (let i = 0; i < actions.length; i++) {
    const a = actions[i];
    if (!a || typeof a !== "object" || Array.isArray(a)) {
      throw new Error(`actions[${i}] must be an object (got ${typeName(a)})`);
    }
    if (typeof a.type !== "string" || a.type.trim() === "") {
      throw new Error(`actions[${i}] has no "type" (expected move|click|drag|scroll|type|key|wait)`);
    }
  }
  return actions;
}

function deepCopy(value) {
  if (typeof structuredClone === "function") {
    try {
      return structuredClone(value);
    } catch {
      // fall through to the JSON copy
    }
  }
  return JSON.parse(JSON.stringify(value));
}

function has(object, key) {
  return Object.prototype.hasOwnProperty.call(object, key);
}

function imagePointToScreen(imagePoint, m) {
  const cx = Math.min(Math.max(imagePoint.x, 0), Math.max(0, m.iw));
  const cy = Math.min(Math.max(imagePoint.y, 0), Math.max(0, m.ih));
  return {
    x: Math.round(m.x + cx * m.ax),
    y: Math.round(m.y + cy * m.ay),
  };
}

function convertAction(action, m) {
  if (!action || typeof action !== "object" || Array.isArray(action)) return deepCopy(action);
  const out = { ...action };
  const type = typeof action.type === "string" ? action.type.trim().toLowerCase() : "";
  // Unknown types are handed to the host untouched — it produces the error message.
  if (!COORD_TYPES.has(type)) return out;

  if (has(action, "x") || has(action, "y")) {
    const p = imagePointToScreen(point({ x: action.x, y: action.y }, `${type}.x/y`), m);
    if (has(action, "x")) out.x = p.x;
    if (has(action, "y")) out.y = p.y;
  }
  if (has(action, "from")) {
    out.from = imagePointToScreen(point(action.from, `${type}.from`), m);
  }
  if (has(action, "to")) {
    out.to = imagePointToScreen(point(action.to, `${type}.to`), m);
  }
  return out;
}

/**
 * Convert every coordinate field (x, y, from, to) of a batch to screen px.
 * unit "screen" -> deep copy, unchanged. unit "image" (default) -> converted
 * against `shot`. The input array and its actions are never mutated.
 */
export function toScreenActions(actions, shot, unit = "image") {
  if (!Array.isArray(actions)) {
    throw new Error(`actions must be an array (got ${typeName(actions)})`);
  }
  if (unit === "screen") return actions.map((a) => deepCopy(a));
  const m = metric(shot);
  return actions.map((a) => convertAction(a, m));
}

export const MAX_ACTIONS_PER_CALL = MAX_ACTIONS;
