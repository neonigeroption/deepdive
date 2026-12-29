// Build the DeepDive Overlay bar with the .NET Framework compiler that ships with
// Windows. No SDK, no NuGet, no network: csc.exe and Windows SDK metadata.
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readdirSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));

export const OVERLAY_SOURCE = join(here, "DeepDiveOverlay.cs");
export const OVERLAY_EXE = join(here, "bin", "DeepDive.exe");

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
 * UI Automation client assemblies (UIAutomationClient.dll / UIAutomationTypes.dll)
 * ship next to the WPF assemblies under Framework64\v4.0.30319\WPF on a stock
 * Windows; the GAC has them too (one folder per assembly). They are separate
 * documents, so the result is a list of /lib directories to search.
 */
export function findUiaDirs() {
  const root = windir();
  const direct = [
    join(root, "Microsoft.NET", "Framework64", "v4.0.30319", "WPF"),
    join(root, "Microsoft.NET", "Framework", "v4.0.30319", "WPF"),
  ].filter(
    (d) => existsSync(join(d, "UIAutomationClient.dll")) && existsSync(join(d, "UIAutomationTypes.dll")),
  );
  if (direct.length > 0) return direct.slice(0, 1);

  const dirs = [];
  for (const name of ["UIAutomationClient", "UIAutomationTypes"]) {
    const gac = join(root, "Microsoft.NET", "assembly", "GAC_MSIL", name);
    try {
      const versionDirs = readdirSync(gac)
        .map((v) => join(gac, v))
        .filter((d) => existsSync(join(d, name + ".dll")) || hasDllRecursive(d, name + ".dll"))
        .sort()
        .reverse();
      if (versionDirs.length > 0) {
        const hit = versionDirs.find((d) => existsSync(join(d, name + ".dll"))) ||
          findDllDir(versionDirs[0], name + ".dll");
        if (hit && !dirs.includes(hit)) dirs.push(hit);
      }
    } catch {
      // no GAC entry for this assembly
    }
  }
  return dirs.length > 0 ? dirs : null;
}

function hasDllRecursive(dir, file) {
  try {
    return readdirSync(dir).some((n) => n.toLowerCase() === file.toLowerCase());
  } catch {
    return false;
  }
}

function findDllDir(dir, file) {
  try {
    return readdirSync(dir).map((n) => join(dir, n)).find((p) => existsSync(join(p, file))) || null;
  } catch {
    return null;
  }
}

/** A checked-in Windows build can run on machines without the SDK.
 * A forced source build always goes through the same script as the release. */
export function buildOverlay({ force = false, quiet = false } = {}) {
  if (process.platform !== "win32") throw new Error("DeepDive needs Windows.");
  const sources = readdirSync(here).filter((file) => file.endsWith(".cs")).map((file) => join(here, file));
  const build = join(here, "build.ps1");
  const hasExe = existsSync(OVERLAY_EXE);
  const sdk = join(process.env["ProgramFiles(x86)"] || "C:\\Program Files (x86)", "Windows Kits", "10", "UnionMetadata");
  if (!force && hasExe && (!existsSync(sdk) ||
      [build,...sources].every((file) => statSync(file).mtimeMs <= statSync(OVERLAY_EXE).mtimeMs))) return OVERLAY_EXE;
  try {
    execFileSync("powershell.exe", ["-NoProfile","-NonInteractive","-File",build],
      {cwd:here,windowsHide:true,stdio:["ignore","pipe","pipe"],timeout:60000,encoding:"utf8"});
  } catch (error) {
    throw new Error("DeepDive build failed: " + (error.stderr || error.stdout || error.message));
  }
  if (!existsSync(OVERLAY_EXE)) throw new Error("Expected overlay/bin/DeepDive.exe");
  if (!quiet) console.log("built " + OVERLAY_EXE);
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
