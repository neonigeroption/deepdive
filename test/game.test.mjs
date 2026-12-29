import test from "node:test";
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const root = new URL("../", import.meta.url);
const source = (name) => readFileSync(new URL(name, root), "utf8");

test("game is bundled and the CLI documents game mode", () => {
  assert.ok(JSON.parse(source("package.json")).files.includes("game/"));
  const help = execFileSync(process.execPath,
    [fileURLToPath(new URL("bin/deepdive.mjs", root)), "game", "--help"], { encoding: "utf8" });
  assert.match(help, /Ctrl\+G/);
});

test("desktop and game share the layered cursor without a physical mouse fallback", () => {
  const overlay = source("overlay/DeepDiveOverlay.cs");
  assert.doesNotMatch(overlay, /SetCursorPos\s*\(|SendMouse\s*\(|RealClick\s*\(/);
  assert.match(source("game/AimMarker.cs"), /CursorCompanion\.Point/);
  for (const file of ["GameWindow", "CupInput", "Companion", "AimMarker"]) {
    assert.doesNotMatch(source("game/" + file + ".cs"), /SetCursorPos\s*\(|SendInput\s*\(|mouse_event\s*\(/);
  }
  assert.match(source("game/WindowShot.cs"), /CreateForWindow\(hwnd/);
  assert.doesNotMatch(source("game/WindowShot.cs"), /CopyFromScreen|IsBorderRequired\s*=\s*false/);
});
