# DeepDive

[中文](README.md) · [Download for Windows x64](https://github.com/neonigeroption/deepdive/releases/download/v0.9.0/DeepDive.exe)

One floating assistant for Windows. Open **DeepDive.exe** with your DSH OpenCode Go settings. Press **Ctrl+Alt+Space** to summon the bar, and **Ctrl+G** to choose text only, a visible window, or a display. Text and the selected imagery are sent to your configured provider.

Use **Ctrl+1** to ask, **Ctrl+2** for visual guidance, and **Ctrl+3** for actions. Enter sends a request. Ctrl+N clears the conversation. Ctrl+Alt+Q stops a task. The assistant draws a separate pointer using the Windows arrow theme. Some applications ignore window messages or change focus themselves. No game-specific installer or configuration is needed.

## Building the desktop assistant

Build with Windows SDK and .NET Framework 4.8. Run .\overlay\build.ps1, then .\overlay\build.ps1 -Test. The optional -Live switch exercises controls in a local test window. The -Benchmark switch measures window capture independently of model calls. See [details](docs/overlay.md).

## Optional DeepSeek Harness plugin

The low-level armed DSH host below can control the real system pointer and keyboard.
## Tools

| Tool | Arguments | Returns |
| --- | --- | --- |
| `deepdive_look` | `monitor?` `region?` `max_width?` (1280) `quality?` (80) `skip_if_unchanged?` | text summary (look number, screen→image sizes, coordinate mapping, cursor in image coordinates, foreground window, changed?, elapsed) + one `image` attachment — text only when skipped |
| `deepdive_act` | `actions[]` (image coordinates) `unit?` `"image"`\|`"screen"` `dry_run?` | `performed`, per-action result and readable errors (`not_armed` tells the model to arm first), cursor after the run, `armed`, elapsed |
| `deepdive_wait` | `timeout_ms?` (8000) `interval_ms?` (120) `min_changed_percent?` (0.4) `region?` `monitor?` | changed?, waited ms, diff percent |
| `deepdive_arm` | `armed?` (true) `ttl_ms?` (120000) | `armed` / `ttl_ms` / `hotkey` / ms left |

Coordinate rule, with the two axes kept apart (`scaleX = screen.w / image.w`, `scaleY = screen.h / image.h`; the host's `scale` field is `scaleX`):

```
screen_x = screen.x + image_x × scaleX
screen_y = screen.y + image_y × scaleY
```

The digest prints both formulas; the mapping belongs to the look it came from.

## Safety

| Layer | Behaviour |
| --- | --- |
| Armed only | An unarmed `act` is refused by the host with `kind: "not_armed"` |
| Panic key | **Ctrl+Alt+Q** disarms at once (host thread polls every 50 ms, only while armed) |
| TTL | 120 s by default (`ttl_ms` accepts 1000–3600000); every successful `act` renews it |
| Expiry | The host disarms itself and emits `{"event":"disarmed","reason":"ttl"}`; the hotkey emits `reason: "hotkey"` |
| Dry run | `deepdive_act {dry_run:true}` validates arguments and produces no input; allowed while unarmed |
| Host-side check | Even if the plugin is bypassed, the host keeps its own `armed` flag and checks it on every non-dry `act` |

## Architecture

```mermaid
flowchart LR
  M["model / DSH agent"] --> T["DSH tools<br/>lib/index.js<br/>look · act · wait · arm"]
  T --> C["lib/coords.js<br/>image ↔ screen"]
  T --> G["lib/guard.js<br/>arm / TTL state"]
  T --> B["HostBridge<br/>lib/bridge.js<br/>NDJSON over stdio"]
  B --> H["DeepDiveHost.exe<br/>BitBlt → JPEG<br/>SendInput input<br/>pixel diff · panic thread"]
  H --> S["screen + mouse & keyboard"]
```

Protocol field tables, both request lifecycles, the arm and bridge state machines and why `wait` samples at 96 px live in [docs/architecture.md](docs/architecture.md).

## FAQ (short)

- **Black or failed capture** — lock screen, UAC-elevated windows and the secure desktop are a different desktop; unlock and bring the window to the foreground. The same applies to input (UIPI).
- **Non-ASCII paths** — fine: everything runs through `execFile` + UTF-8, no shell string building.
- **Multiple monitors** — `monitor` (omitted or `-2` = primary, `-1` = whole virtual desktop, `>= 0` = `screens[i]` from `hello`) or `region: [x, y, w, h]` in screen pixels; `region` wins when both are given.

## Development

```powershell
node --test test/                # unit tests (the integration test skips itself off Windows)
node host/build.mjs --force      # force a rebuild after editing DeepDiveHost.cs
node bin/deepdive.mjs --help     # CLI: overlay / doctor / look / act / wait / arm / disarm / bench / install
```


## Known limitations

- **Windows only**: the native host needs .NET Framework 4.x `csc.exe` and Win32.
- **No recording or playback**: no GIF/MP4, no replay.
- **Fixed command-bar theme**: DeepSeek tint `#4D6BFA`, no theme/skin switch; zoom 0.7–1.6 and a draggable, remembered position.
- **Zero third-party npm packages**, and no assemblies beyond those Windows ships.
- **Images are downscaled** to `max_width` (1280 default); read coordinates on the image, act through `scale`.

## Links
