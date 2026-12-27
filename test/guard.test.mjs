// lib/guard.js — arm / TTL bookkeeping, no timers, expiry computed on read.
import assert from "node:assert/strict";
import test from "node:test";

import { Guard } from "../lib/guard.js";

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

test("a fresh guard is disarmed with nothing left", () => {
  const guard = new Guard({ ttlMs: 1000 });
  assert.equal(guard.armed, false);
  assert.equal(guard.remainingMs(), 0);
});

test("arm() opens the window for the configured TTL", () => {
  const guard = new Guard({ ttlMs: 1000 });
  assert.equal(guard.arm(), true);
  assert.equal(guard.armed, true);
  const left = guard.remainingMs();
  assert.ok(left > 0 && left <= 1000, `remaining should be inside the TTL window, got ${left}`);
});

test("arm(ttlMs) overrides the configured TTL", () => {
  const guard = new Guard({ ttlMs: 60000 });
  guard.arm(250);
  const left = guard.remainingMs();
  assert.ok(left > 0 && left <= 250, `expected <= 250 ms left, got ${left}`);
});

test("disarm() drops the window immediately", () => {
  const guard = new Guard({ ttlMs: 60000 });
  guard.arm();
  assert.equal(guard.armed, true);
  guard.disarm();
  assert.equal(guard.armed, false);
  assert.equal(guard.remainingMs(), 0);
});

test("remainingMs(now) counts down against an injected clock", () => {
  const guard = new Guard({ ttlMs: 60000 });
  guard.arm(5000);
  const now = Date.now();
  const left = guard.remainingMs(now);
  assert.ok(left > 4900 && left <= 5000, `expected ~5000 ms left, got ${left}`);
  assert.ok(guard.remainingMs(now + 2000) <= 3000, "two seconds of fake time burn two seconds of TTL");
  assert.ok(guard.remainingMs(now + 4999) >= 0);
  assert.equal(guard.remainingMs(now + 5001), 0, "past the deadline nothing is left");
  assert.equal(guard.remainingMs(now + 999999), 0);
});

test("the TTL expiry also closes the armed flag (real clock)", async () => {
  const guard = new Guard({ ttlMs: 30 });
  guard.arm();
  assert.equal(guard.armed, true);
  await delay(120);
  assert.equal(guard.armed, false, "the window closed on its own");
  assert.equal(guard.remainingMs(), 0);
  guard.arm();
  assert.equal(guard.armed, true, "re-arming after expiry works");
});

test("applyHostEvent({event:'disarmed'}) disarms whatever the reason", () => {
  for (const reason of ["hotkey", "ttl"]) {
    const guard = new Guard({ ttlMs: 60000 });
    guard.arm();
    assert.equal(guard.applyHostEvent({ event: "disarmed", reason, hotkey: "ctrl+alt+q" }), true);
    assert.equal(guard.armed, false, `reason=${reason} must disarm`);
    assert.equal(guard.remainingMs(), 0);
  }
});

test("applyHostEvent ignores events that are not a disarm", () => {
  const guard = new Guard({ ttlMs: 60000 });
  guard.arm();
  assert.equal(guard.applyHostEvent({ event: "looked", look: 7 }), false);
  assert.equal(guard.applyHostEvent({}), false);
  assert.equal(guard.applyHostEvent(null), false);
  assert.equal(guard.applyHostEvent(undefined), false);
  assert.equal(guard.armed, true, "unrelated events leave the window open");
  assert.ok(guard.remainingMs() > 0);
});
