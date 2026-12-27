// Locate the native DeepDive host executable, building it on demand.
// build.mjs is imported statically: it has no import-time side effects (its CLI
// entry point is guarded by a process.argv[1] check), so importing it here costs
// nothing until a build is actually needed.
import { existsSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { buildHost, HOST_EXE, HOST_SOURCE } from "../host/build.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const root = dirname(here);

/** Absolute path of the host build script (host/build.mjs). */
export function buildScriptPath() {
  return join(root, "host", "build.mjs");
}

/** Absolute path of the C# host source (host/DeepDiveHost.cs). */
export function hostSourcePath() {
  return HOST_SOURCE || join(root, "host", "DeepDiveHost.cs");
}

/** Conventional output path of the compiled host. */
function exePath() {
  return HOST_EXE || join(root, "host", "bin", "DeepDiveHost.exe");
}

/** True when the exe exists and is at least as new as its source. */
function isFresh(exe, source) {
  if (!existsSync(exe)) return false;
  try {
    return statSync(exe).mtimeMs >= statSync(source).mtimeMs;
  } catch {
    // No source to compare against: trust the existing binary.
    return true;
  }
}

/**
 * Absolute path to host/bin/DeepDiveHost.exe.
 * With `build` (the default) the exe is compiled through host/build.mjs when it
 * is missing or older than DeepDiveHost.cs. The compile is synchronous (~1 s on
 * the first call of a process) and happens here, on demand, never at import.
 */
export function hostExe({ build = true } = {}) {
  const exe = exePath();
  const source = hostSourcePath();
  if (!build) return exe;
  if (isFresh(exe, source)) return exe;
  if (process.platform !== "win32") {
    if (existsSync(exe)) return exe;
    throw new Error(
      "DeepDiveHost.exe is missing and this is not Windows: the host needs the .NET Framework csc.exe that ships with Windows 10/11.",
    );
  }
  const built = buildHost({ quiet: true });
  return built || exe;
}
