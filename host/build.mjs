// Build the native host with the .NET Framework compiler that ships with Windows.
// No SDK, no NuGet, no network: csc.exe + three framework assemblies.
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));

export const HOST_SOURCE = join(here, "DeepDiveHost.cs");
export const HOST_EXE = join(here, "bin", "DeepDiveHost.exe");

export function findCsc() {
  const windir = process.env.WINDIR || process.env.SystemRoot || "C:\\Windows";
  const candidates = [
    join(windir, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe"),
    join(windir, "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe"),
  ];
  return candidates.find((p) => existsSync(p)) || null;
}

/**
 * Compile DeepDiveHost.cs into host/bin/DeepDiveHost.exe when it is missing
 * or older than its source. Synchronous: the first tool call pays ~1 s.
 */
export function buildHost({ force = false, quiet = false } = {}) {
  if (process.platform !== "win32") {
    throw new Error("DeepDiveHost needs Windows (the .NET Framework csc.exe is a Windows component).");
  }
  if (
    !force &&
    existsSync(HOST_EXE) &&
    statSync(HOST_EXE).mtimeMs >= statSync(HOST_SOURCE).mtimeMs
  ) {
    return HOST_EXE;
  }
  const csc = findCsc();
  if (!csc) {
    throw new Error(
      "csc.exe not found — install .NET Framework 4.x (it is part of Windows 10/11) or build with the dotnet SDK.",
    );
  }
  mkdirSync(join(here, "bin"), { recursive: true });
  const args = [
    "/nologo",
    "/target:exe",
    "/optimize+",
    "/platform:anycpu",
    "/utf8output",
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    "/r:System.Web.Extensions.dll",
    "/out:bin\\DeepDiveHost.exe",
    "DeepDiveHost.cs",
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
  if (!existsSync(HOST_EXE)) throw new Error("csc reported success but produced no exe");
  if (!quiet) {
    const kb = Math.round(statSync(HOST_EXE).size / 1024);
    console.log(`built ${HOST_EXE} (${kb} KB)`);
  }
  return HOST_EXE;
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  try {
    buildHost({ force: process.argv.includes("--force") });
  } catch (error) {
    console.error(String(error.message || error));
    process.exit(1);
  }
}
