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

## The Skydive feel (overlay)

`deepdive overlay` is the **human front end** of DeepDive: a small always-running desktop bar with the same rhythm of use as Skydive.

![The DeepDive overlay bar](assets/overlay.png)

| You | It |
| --- | --- |
| Press **Ctrl+Alt+Space** (the primary chord; Microsoft Pinyin owns plain Ctrl+Space) | A command bar appears at the top centre of the screen (560×56 capsule + 40-high status pill, top-most, borderless, no taskbar entry) with the text box focused; press again to hide. Ctrl+Space is registered too when it is free |
| Type (or press 🎙 and speak), hit Enter | It **starts looking and acting right away**: screenshot → model answers with JSON → it executes the action list → screenshot again, until `done:true` |
| While it works | A **Skydive-look pointer of its own**: a 210×64 per-pixel transparent window with a tail-less `#4D6BFA` blue pointer, white edge and glow, plus a rounded `DeepDive` name tag; it appears when a task starts, glides to each action point in 0.28 s ease-in-out, and hides 3.5 s after the last action / 1.8 s after the run ends. **Normal clicks no longer move your physical mouse** |
| How it clicks | UIA patterns first (`Invoke` / `Toggle` / `SelectionItem` / `Expand`, `SetFocus` for Edit / Document) → `PostMessage` mouse messages → only then a brief real-pointer borrow (`SetCursorPos` + `SendInput`) that is restored at once; the result carries `[uia\|post\|real]`. `move` only moves the overlay's own pointer; `scroll` / `drag` try `PostMessage` first |
| Acting on controls | Each step it also gets a **control-tree digest** of the foreground window (≤40 lines), so it can click a button by name, fill a text box, bring a window to the front, launch a program or paste a block of text |
| Type another line while it works | That line is queued as a **mid-flight instruction** and injected into the next model step (`用户补充: …`) — no need to wait for it to stop |
| Press **Esc** / **Ctrl+Alt+Q** / the **停止** button | Esc stops a running task, or hides the idle bar; `Ctrl+Alt+Q` is the global panic key (polled every 50 ms); the stop button does the same |
| Move your own mouse | It **pauses** — the status line says `已暂停（检测到你动了鼠标）` — and resumes once your hand has been still for 700 ms (the test is whether you are moving it, not where it sits) |
| Zoom / move the bar | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` zoom the whole panel 0.7–1.6; drag the background to move it. Position and scale persist in `%USERPROFILE%\.deepdive\overlay-pos.txt` / `overlay-scale.txt` |
| It finishes | Status line: `完成: <its one-line summary>` |

![DeepDive's own pointer: a tail-less blue pointer with a DeepDive name tag](assets/cursor.png)

```powershell
node bin/deepdive.mjs overlay                                   # start (builds once if the exe is missing or stale, ~1 s)
node bin/deepdive.mjs overlay --check                           # print the resolved config JSON (API key masked), no window
node bin/deepdive.mjs overlay --model deepseek-v4.1-flash       # pick a model; also --hotkey ctrl+alt+space, --max-width N
```

**New in overlay 0.5.0**:

- **Skydive-look cursor companion** — a 210×64 DIP, `UpdateLayeredWindow` per-pixel transparent, click-through top-most window (`WS_EX_TRANSPARENT|WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW`): custom tail-less blue pointer (DeepSeek tint `#4D6BFA`, white edge at 0.62 α, black shadow + tint glow + two soft aura ellipses) and a rounded `DeepDive` name tag; the tip sits at window `(9,9)` and aligns to the target point, gliding in 0.28 s ease-in-out; it hides 3.5 s after the last action and 1.8 s after the run ends.
- **Truly independent pointer** — `VirtualClick` has three tiers: UIA `FromPoint` patterns `Invoke` / `Toggle` / `SelectionItem` / `Expand` (Edit / Document use `SetFocus`) → `PostMessage` mouse messages (`WM_MOUSEMOVE` → down/up → `WM_MOUSEMOVE`, double click uses `DBLCLK`) → a brief `SetCursorPos` + `SendInput` borrow that is restored immediately. `move` no longer touches the system cursor; `scroll` / `drag` try `PostMessage` first; the pause rule is “the user is moving the mouse → wait 700 ms of stillness”.
- **Skydive-style command bar** — 560×56 capsule (radius 28, `#272727` dark glass), caption `新任务` / `给正在跑的任务补充`, placeholder `Tell DeepDive what to do`, 17pt input, 38 round mic button, 38 white round stop button with a black rounded square, and a 40-high status pill below; top-centre 24 DIP below the work-area top, draggable with remembered position, zoomed 0.7–1.6 by `Ctrl+=` / `Ctrl+-` / `Ctrl+0` and remembered.
- **Hotkeys** — **Ctrl+Alt+Space** is primary (Microsoft Pinyin owns Ctrl+Space); Ctrl+Space is also registered when free; `--hotkey` overrides; `Ctrl+N` clears the input; `Esc` stops a task / hides the idle bar.
- **Robustness** — action failures come back as `动作 X 失败: …` without aborting, and three consecutive failing steps stop the run; a `focus_window` miss lists the visible window titles; `--act <file.json>` runs an action array through the same execution path (no model, no window, prints `ok:` / `fail:` per action).

**Since 0.4.0**:

- **UI Automation** — every step also carries a digest of the foreground window's control tree (control type / name / screen bounds, ≤40 lines, ≤1600 chars), plus five action types: `click_text` (find a control by name/role, then click), `set_text` (`ValuePattern`, falling back to Ctrl+A + typing), `focus_window` (restore + foreground), `launch` (`Process.Start`, falling back to Win+R), `paste` (STA-thread clipboard + Ctrl+V).
- **Action speed** — `DEEPDIVE_ACTION_SPEED=deliberate|balanced|fast` (default `balanced`): 180 / 80 / 25 ms between actions, click down→up 40 / 15 / 5 ms.
- **Custom instructions** — `%USERPROFILE%\.deepdive\instructions.md` (UTF-8, ≤2000 chars), **re-read at each task start** and appended to the system prompt.
- **Debugging** — `--uia-dump <file>` writes the foreground window's UI digest as JSON (`{"window":…,"lines":[…]}`) without a screenshot or a model call; `--print-config` also reports `action_speed` and `instructions_path`.

```powershell
# dump the control tree only — no screenshot, no model call
.\overlay\bin\DeepDiveOverlay.exe --uia-dump ui.json

# no window, no model: run an action array (screen pixels) through the same execution path
.\overlay\bin\DeepDiveOverlay.exe --act actions.json
```

**This is the default front end.** It works the way Skydive does: press the hotkey, talk and it starts working, add a line mid-flight, stop at any moment, pause the moment you touch the mouse.
**The DSH tools (`deepdive_look` / `deepdive_act` / `deepdive_wait` / `deepdive_arm`) are the programming interface for agents; the overlay is the path for people.**
Both read the same DSH credentials (`opencode-go` baseURL + API key): the overlay posts straight to `POST {baseURL}/chat/completions` and does not go through a DSH session.

Window, hotkeys, the loop protocol (the JSON the model returns), **the cursor companion and independent pointer (0.5.0)**, command-bar metrics, UI Automation, action speed / custom instructions, pause and stop paths, config resolution order and limits: [docs/overlay.md](docs/overlay.md).
The overlay code is original to this repository as well — no Skydive code (see [docs/skydive-parity.md](docs/skydive-parity.md)).

## Quick start

```powershell
node host/build.mjs                          # build the native host (first run also builds it, ~1 s)
node bin/deepdive.mjs doctor                 # platform, csc, host startup, capture/coords/arm path
node bin/deepdive.mjs install --profile desktop
node bin/deepdive.mjs overlay                # the desktop bar (Skydive feel): press Ctrl+Alt+Space, speak or type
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
node bin/deepdive.mjs --help     # CLI: overlay / doctor / look / act / wait / arm / disarm / bench / install
node overlay/build.mjs --force   # force-rebuild the overlay after editing DeepDiveOverlay.cs
```

Layout: `lib/` (plugin, bridge, coords, guard, pathing), `bin/deepdive.mjs` (standalone CLI), `host/` (C# host + build script), `overlay/` (C# desktop bar + build script), `test/`, `docs/`. Plugin config keys: `ttlMs`, `exe`, `requestTimeoutMs`; `DEEPDIVE_HOST_LOG=0` mutes the host stderr echo. See [CONTRIBUTING.md](CONTRIBUTING.md) for adding tools and action types.

## Known limitations

- **Windows only**: the native host needs .NET Framework 4.x `csc.exe` and Win32.
- **No recording or playback**: no GIF/MP4, no replay.
- **Voice is best-effort**: the overlay's 🎙 uses Windows' built-in `System.Speech` (zh-CN preferred, else the default device language); with no recogniser the status line says `本机没有可用的语音识别`. The DSH tools (`look`/`act`/`wait`/`arm`) do not touch the microphone — speech can still come from DSH's own voice input.
- **UIA reads the foreground window only**: the digest is capped at 40 lines / 1600 chars and 400 descendants, then truncated (`…（已截断）`); if UIA fails the whole section is one `[UI] (不可用: …)` line. Canvas, custom-drawn and game UIs have no named controls — pixel coordinates remain the fallback.
- **The independent pointer has three tiers**: UIA patterns cover a plain left click only; right/multi-click or pattern-less controls fall to `PostMessage`, and when window messages are not accepted it briefly borrows the real pointer and restores it at once.
- **Fixed command-bar theme**: DeepSeek tint `#4D6BFA`, no theme/skin switch; zoom 0.7–1.6 and a draggable, remembered position.
- **Zero third-party npm packages**, and no assemblies beyond those Windows ships.
- **Images are downscaled** to `max_width` (1280 default); read coordinates on the image, act through `scale`.

## Links

- OpenAI Skydive product page: [openai.com/index/meet-skydive](https://openai.com/index/meet-skydive/) (background only)
- OpenAI Help Center: [Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows) (background only)

Field-level truth is [SPEC.md](SPEC.md). **This project has no affiliation with OpenAI**; Skydive is an OpenAI product name, mentioned here only for description.
