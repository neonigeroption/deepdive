# DeepDive · Skydive for DeepSeek

Give a DeepSeek Harness (DSH) agent **eyes on the screen and its own mouse and keyboard**: watch in real time, act while you talk, stop at any moment.

[中文](README.md) · [Architecture](docs/architecture.md) · [Skydive parity](docs/skydive-parity.md) · [Contributing](CONTRIBUTING.md) · [MIT](LICENSE)

## Why

Skydive is the computer-use agent inside the ChatGPT desktop app: it watches the screen, works while you speak, and stops the moment you press **Stop**.
DeepDive brings the same capability to DeepSeek Harness — **isomorphic in behaviour, independent in code**.

Everything here is original work: no Skydive / `openai-skydive` code, protocol, interface or naming (`computer.press`, `send_result` and friends do not appear).

## Features

- **A resident native host** — one small C# program: Win32 `BitBlt` capture + `SendInput` input, ~26 KB, compiled by the `csc.exe` that ships with Windows. No SDK, no NuGet, no npm.
- **`deepdive_look`** — see what the model sees: a JPEG (scaled to `max_width`) plus screen/image sizes, the `scale` factor, cursor position and the foreground window title.
- **`deepdive_act`** — batch actions: `move` / `click` / `drag` / `scroll` / `type` / `key` / `wait`, up to 64 per call, with a `dry_run` validation pass.
- **`deepdive_wait`** — wait for the UI to change without spending tokens: no JPEG re-encoding, only a 96-px-wide pixel diff.
- **`deepdive_arm`** — two locks: nothing moves unless armed, arm carries a TTL (120 s by default), and **Ctrl+Alt+Q** disarms instantly.
- **Automatic coordinate mapping** — the model reads image coordinates; the plugin converts them back to screen pixels with the latest look's `screen` and image size.
- **`skip_if_unchanged`** — incremental looks: when nothing changed you get the text summary only.
- **Zero third-party dependencies** — Node ESM, `node --test` built in, host links only assemblies that ship with Windows.

## Quick start

```powershell
node host/build.mjs                          # build the native host (first run also builds it, ~1 s)
node bin/deepdive.mjs doctor                 # platform, csc, host startup, capture/coords/arm path
node bin/deepdive.mjs install --profile desktop
# restart DSH, then say: "look at my screen"
```

`install` does the two manual steps for you:

```powershell
dsh plugin --profile desktop add link:E:\path\to\deepdive-dsh
# then add "dsh-deepdive" to dsh.profile.bundles in that profile's package.json
```

The C# host is compiled on first use: if `host/bin/DeepDiveHost.exe` is missing or older than `host/DeepDiveHost.cs`, the plugin compiles it synchronously (about 1 second). The binary is git-ignored.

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
node bin/deepdive.mjs --help     # CLI: doctor / look / act / wait / arm / disarm / bench / install
```

Layout: `lib/` (plugin, bridge, coords, guard, pathing), `bin/deepdive.mjs` (standalone CLI), `host/` (C# host + build script), `test/`, `docs/`. Plugin config keys: `ttlMs`, `exe`, `requestTimeoutMs`; `DEEPDIVE_HOST_LOG=0` mutes the host stderr echo. See [CONTRIBUTING.md](CONTRIBUTING.md) for adding tools and action types.

## Known limitations

- **Windows only**: the native host needs .NET Framework 4.x `csc.exe` and Win32.
- **No recording or playback**: no GIF/MP4, no replay.
- **No voice**: speech input is DSH's own business; DeepDive only looks and acts.
- **Zero third-party npm packages**, and no assemblies beyond those Windows ships.
- **Images are downscaled** to `max_width` (1280 default); read coordinates on the image, act through `scale`.

## Links

- OpenAI Skydive product page: [openai.com/index/meet-skydive](https://openai.com/index/meet-skydive/) (background only)
- OpenAI Help Center: [Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows) (background only)

Field-level truth is [SPEC.md](SPEC.md). **This project has no affiliation with OpenAI**; Skydive is an OpenAI product name, mentioned here only for description.
