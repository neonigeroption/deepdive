// lib/coords.js — pure image <-> screen mapping.
import assert from "node:assert/strict";
import test from "node:test";

import {
  MAX_ACTIONS_PER_CALL,
  assertActions,
  imageToScreen,
  scaleOf,
  screenToImage,
  toScreenActions,
} from "../lib/coords.js";

// 1600x900 screen shown as 1280x720 image -> scale 1.25 on both axes.
const MAIN = { screen: { x: 0, y: 0, w: 1600, h: 900 }, image: { w: 1280, h: 720 } };
// Second monitor at (1920, -200), 1:1 with the image.
const OFFSET = { screen: { x: 1920, y: -200, w: 1280, h: 720 }, image: { w: 1280, h: 720 } };
// A region of the main screen: offset (100, 50), 400x300 shown as 200x150 -> scale 2.
const REGION = { screen: { x: 100, y: 50, w: 400, h: 300 }, image: { w: 200, h: 150 } };

test("scaleOf is screen px per image px", () => {
  assert.equal(scaleOf(MAIN), 1.25);
  assert.equal(scaleOf(OFFSET), 1);
  assert.equal(scaleOf(REGION), 2);
  assert.throws(() => scaleOf({ screen: { x: 0, y: 0, w: 0, h: 10 }, image: { w: 10, h: 10 } }));
});

test("imageToScreen rounds to whole screen pixels", () => {
  assert.deepEqual(imageToScreen({ x: 0, y: 0 }, MAIN), { x: 0, y: 0 });
  assert.deepEqual(imageToScreen({ x: 3, y: 5 }, MAIN), { x: 4, y: 6 }); // 3.75 -> 4, 6.25 -> 6
  assert.deepEqual(imageToScreen({ x: 100, y: 40 }, MAIN), { x: 125, y: 50 });
  assert.deepEqual(imageToScreen({ x: 1280, y: 720 }, MAIN), { x: 1600, y: 900 });
  for (const p of [imageToScreen({ x: 7, y: 9 }, MAIN), imageToScreen({ x: 0, y: 1 }, REGION)]) {
    assert.ok(Number.isInteger(p.x) && Number.isInteger(p.y), "screen pixels are integers");
  }
});

test("screenToImage maps back, including fractional image coordinates", () => {
  assert.deepEqual(screenToImage({ x: 0, y: 0 }, MAIN), { x: 0, y: 0 });
  assert.deepEqual(screenToImage({ x: 125, y: 50 }, MAIN), { x: 100, y: 40 });
  assert.deepEqual(screenToImage({ x: 4, y: 6 }, MAIN), { x: 3.2, y: 4.8 });
  const back = screenToImage(imageToScreen({ x: 321, y: 123 }, MAIN), MAIN);
  assert.ok(Math.abs(back.x - 321) <= 0.5 && Math.abs(back.y - 123) <= 0.5, `round trip drifted: ${JSON.stringify(back)}`);
});

test("multi-monitor offsets are applied on both axes", () => {
  assert.deepEqual(imageToScreen({ x: 10, y: 20 }, OFFSET), { x: 1930, y: -180 });
  assert.deepEqual(screenToImage({ x: 1930, y: -180 }, OFFSET), { x: 10, y: 20 });
  assert.deepEqual(imageToScreen({ x: 0, y: 0 }, OFFSET), { x: 1920, y: -200 });
});

test("a region shot carries its own screen origin", () => {
  assert.deepEqual(imageToScreen({ x: 10, y: 10 }, REGION), { x: 120, y: 70 });
  assert.deepEqual(screenToImage({ x: 120, y: 70 }, REGION), { x: 10, y: 10 });
  assert.deepEqual(imageToScreen({ x: 199, y: 149 }, REGION), { x: 498, y: 348 });
});

test("the shot object is never mutated", () => {
  const shot = structuredClone(MAIN);
  Object.freeze(shot.screen);
  Object.freeze(shot.image);
  Object.freeze(shot);
  const before = JSON.stringify(MAIN);
  imageToScreen({ x: 12, y: 34 }, shot);
  screenToImage({ x: 12, y: 34 }, shot);
  scaleOf(shot);
  toScreenActions([{ type: "move", x: 12, y: 34 }], shot, "image");
  assert.equal(JSON.stringify(shot), before);
});

test("toScreenActions converts x/y/from/to in image mode and leaves the input alone", () => {
  const actions = [
    { type: "move", x: 100, y: 40 },
    { type: "click", x: 100, y: 40, button: "left", count: 2 },
    { type: "drag", from: { x: 100, y: 40 }, to: [200, 80], duration_ms: 300 },
    { type: "scroll", dy: 2, x: 100, y: 40 },
  ];
  const snapshot = JSON.stringify(actions);
  const out = toScreenActions(actions, MAIN, "image");

  assert.equal(JSON.stringify(actions), snapshot, "input actions are untouched");
  assert.notEqual(out, actions);
  assert.deepEqual(out[0], { type: "move", x: 125, y: 50 });
  assert.deepEqual(out[1], { type: "click", x: 125, y: 50, button: "left", count: 2 });
  assert.deepEqual(out[2].from, { x: 125, y: 50 });
  assert.deepEqual(out[2].to, { x: 250, y: 100 });
  assert.equal(out[2].duration_ms, 300);
  assert.deepEqual(out[3], { type: "scroll", dy: 2, x: 125, y: 50 });
});

test("toScreenActions applies the region/monitor offset of the shot", () => {
  const region = toScreenActions([{ type: "move", x: 10, y: 10 }], REGION, "image");
  assert.deepEqual(region[0], { type: "move", x: 120, y: 70 });
  const monitor = toScreenActions([{ type: "move", x: 10, y: 20 }], OFFSET, "image");
  assert.deepEqual(monitor[0], { type: "move", x: 1930, y: -180 });
});

test("toScreenActions clamps image points into the image instead of jumping off screen", () => {
  const [high, low] = toScreenActions(
    [
      { type: "move", x: 99999, y: 99999 },
      { type: "move", x: -50, y: -50 },
    ],
    MAIN,
    "image",
  );
  assert.ok(high.x <= 1600 && high.y <= 900, `high point escaped the screen: ${JSON.stringify(high)}`);
  assert.ok(high.x >= 1599 && high.y >= 899, `high point did not reach the edge: ${JSON.stringify(high)}`);
  assert.deepEqual(low, { type: "move", x: 0, y: 0 });
});

test("toScreenActions leaves non-coordinate actions and unknown types alone", () => {
  const actions = [
    { type: "type", text: "hello 世界" },
    { type: "key", keys: ["ctrl", "shift", "s"] },
    { type: "wait", ms: 500 },
    { type: "not-a-real-action", x: 10, y: 10 },
  ];
  const out = toScreenActions(actions, MAIN, "image");
  assert.deepEqual(out[0], actions[0]);
  assert.deepEqual(out[1], actions[1]);
  assert.deepEqual(out[2], actions[2]);
  assert.deepEqual(out[3], actions[3]);
});

test("toScreenActions(unit='screen') copies without converting", () => {
  const actions = [{ type: "move", x: 100, y: 40 }];
  const out = toScreenActions(actions, MAIN, "screen");
  assert.deepEqual(out, actions);
  assert.notEqual(out[0], actions[0], "returns copies, not the same objects");
  assert.throws(() => toScreenActions("nope", MAIN, "image"));
});

test("assertActions accepts a sane batch and returns it", () => {
  const actions = [{ type: "move", x: 1, y: 2 }];
  assert.equal(assertActions(actions), actions);
  const many = Array.from({ length: MAX_ACTIONS_PER_CALL }, () => ({ type: "wait", ms: 1 }));
  assert.equal(assertActions(many), many, `exactly ${MAX_ACTIONS_PER_CALL} actions is fine`);
});

test("assertActions rejects a non-array", () => {
  for (const bad of [undefined, null, "move", 42, { type: "move" }]) {
    assert.throws(() => assertActions(bad), /array/i, `expected a throw for ${JSON.stringify(bad)}`);
  }
});

test("assertActions rejects an empty batch", () => {
  assert.throws(() => assertActions([]), /empty/i);
});

test("assertActions rejects more than 64 actions", () => {
  const tooMany = Array.from({ length: MAX_ACTIONS_PER_CALL + 1 }, () => ({ type: "wait", ms: 1 }));
  assert.throws(() => assertActions(tooMany), /64|at most/i);
});

test("assertActions rejects an action without a type", () => {
  assert.throws(() => assertActions([{ x: 1, y: 2 }]), /type/i);
  assert.throws(() => assertActions([{ type: "" }]), /type/i);
  assert.throws(() => assertActions([{ type: "   " }]), /type/i);
  assert.throws(() => assertActions([null]), /object/i);
  assert.throws(() => assertActions([{ type: "move", x: 1, y: 2 }, "wait"]), /object/i);
});
