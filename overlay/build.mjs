// Build the DeepDive Overlay bar with the .NET Framework compiler that ships with
// Windows. No SDK, no NuGet, no network: csc.exe + four framework assemblies.
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readdirSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));

export const OVERLAY_SOURCE = join(here, "DeepDiveOverlay.cs");
export const OVERLAY_EXE = join(here, "bin", "DeepDiveOverlay.exe");

function windir() {
  return process.env.WINDIR || process.env.SystemRoot || "C:\\Windows";
}

export function findCsc() {
  const root = windir();
  const candidates = [
    join(root, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe"),
    join(root, "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe"),
  ];
  return candidates.find((p) => existsSync(p)) || null;
}

/**
 * System.Speech.dll is only in the GAC on a stock Windows (not next to csc.exe),
 * so the compiler needs its directory on the /lib search path. Returns the
 * directory holding the newest registered copy, or null.
 */
export function findSpeechDir() {
  const root = windir();
  const direct = [
    join(root, "Microsoft.NET", "Framework64", "v4.0.30319"),
    join(root, "Microsoft.NET", "Framework", "v4.0.30319"),
  ].filter((d) => existsSync(join(d, "System.Speech.dll")));
  if (direct.length > 0) return direct[0];
  const gac = join(root, "Microsoft.NET", "assembly", "GAC_MSIL", "System.Speech");
  try {
    const dirs = readdirSync(gac)
      .map((name) => join(gac, name))
      .filter((d) => existsSync(join(d, "System.Speech.dll")))
      .sort()
      .reverse();
    if (dirs.length > 0) return dirs[0];
  } catch {
    // no GAC entry
  }
  return null;
}

/**
 * Compile DeepDiveOverlay.cs into overlay/bin/DeepDiveOverlay.exe when it is
 * missing or older than its source. Synchronous: the first call pays ~1 s.
 */
export function buildOverlay({ force = false, quiet = false } = {}) {
  if (process.platform !== "win32") {
    throw new Error("DeepDiveOverlay needs Windows (the .NET Framework csc.exe is a Windows component).");
  }
  if (
    !force &&
    existsSync(OVERLAY_EXE) &&
    statSync(OVERLAY_EXE).mtimeMs >= statSync(OVERLAY_SOURCE).mtimeMs
  ) {
    return OVERLAY_EXE;
  }
  const csc = findCsc();
  if (!csc) {
    throw new Error(
      "csc.exe not found — install .NET Framework 4.x (it is part of Windows 10/11) or build with the dotnet SDK.",
    );
  }
  mkdirSync(join(here, "bin"), { recursive: true });
  const speechDir = findSpeechDir();
  if (!speechDir) {
    throw new Error(
      "System.Speech.dll not found — it ships with .NET Framework 4.x (GAC_MSIL\\System.Speech). " +
        "Install the Desktop profile of .NET Framework 4.8.",
    );
  }
  const args = [
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:anycpu",
    "/utf8output",
    // The source carries Chinese UI strings; tell csc the file is UTF-8 even
    // when it has no BOM (the default ANSI code page would mangle them).
    "/codepage:65001",
    "/lib:" + speechDir,
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Speech.dll",
    "/out:bin\\DeepDiveOverlay.exe",
    "DeepDiveOverlay.cs",
  ];
  try {
    execFileSync(csc, args, { cwd: here, stdio: ["ignore", "pipe", "pipe"], encoding: "utf8" });
  } catch (error) {
    // csc reports diagnostics on stdout, not stderr; /utf8output keeps them readable.
    const text = [error?.stdout, error?.stderr]
      .map((s) => (s == null ? "" : String(s).trim()))
      .filter(Boolean)
      .join("\n");
    throw new Error("csc failed:\n" + (text || String(error)));
  }
  if (!existsSync(OVERLAY_EXE)) throw new Error("csc reported success but produced no exe");
  if (!quiet) {
    const kb = Math.round(statSync(OVERLAY_EXE).size / 1024);
    console.log(`built ${OVERLAY_EXE} (${kb} KB)`);
  }
  return OVERLAY_EXE;
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  try {
    buildOverlay({
      force: process.argv.includes("--force"),
      quiet: process.argv.includes("--quiet"),
    });
  } catch (error) {
    console.error(String(error.message || error));
    process.exit(1);
  }
}
