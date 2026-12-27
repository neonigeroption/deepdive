#!/usr/bin/env node
// Run every test/*.test.mjs in one `node --test` invocation.
//
// A bare `node --test` would also pick up test/fake-host.mjs (Node treats every
// file under a `test/` directory as a test file) — and that script waits on
// stdin forever. So the file list is built here, explicitly, and works the same
// on Node 20 through 24 and on Windows.
import { spawnSync } from "node:child_process";
import { readdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = dirname(dirname(fileURLToPath(import.meta.url)));
const dir = join(root, "test");
const files = readdirSync(dir)
  .filter((name) => name.endsWith(".test.mjs"))
  .sort()
  .map((name) => join(dir, name));

if (files.length === 0) {
  console.error("no test/*.test.mjs files found");
  process.exit(2);
}

const result = spawnSync(process.execPath, ["--test", ...files], { stdio: "inherit" });
process.exit(result.status ?? 1);
