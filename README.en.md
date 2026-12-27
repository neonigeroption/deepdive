<div align="center">

# DEEPDIVE

### Watch an AI play games — live.

A **self-hosted, model-agnostic** Skydive-style spectator studio: frames in, actions out,
and a web page where everyone can watch the AI play step by step.

[![CI](https://github.com/neonigeroption/deepdive/actions/workflows/ci.yml/badge.svg)](https://github.com/neonigeroption/deepdive/actions)
[![License: MIT](https://img.shields.io/badge/license-MIT-3ddc84.svg)](LICENSE)
[![Python](https://img.shields.io/badge/python-3.10%2B-58a6ff.svg)](https://www.python.org/)
[![Stars](https://img.shields.io/github/stars/neonigeroption/deepdive.svg?style=flat)](https://github.com/neonigeroption/deepdive/stargazers)

<img src="assets/demo.gif" width="420" alt="DeepDive's offline bot playing Snake">

<sub>That GIF is a real recording (`deepdive demo`, offline bot, 260 steps, score 14) — not an animation.</sub>

<p><img src="assets/demo-vlm.gif" width="300" alt="A vision model playing Snake through DeepDive's DSH allowance"></p>
<sub>And this one is <code>gemini-4-argon</code> via the DeepSeek Harness allowance: 22 steps, 2 points.</sub>

[中文](README.md) · [Quickstart](#quickstart) · [Add your own game](#add-your-own-game) · [Bring your own agent](#bring-your-own-agent)

</div>

---

## What is this

OpenAI's [Skydive](https://openai.com/index/meet-skydive/) is a computer-use agent inside the ChatGPT desktop
app: it **watches your screen live**, you can **talk over it**, and it **starts acting before you finish speaking**.
Its usage is shared with ChatGPT Work and Codex
(see the [help page](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)).

DeepDive keeps the same loop and puts a game in front of it:

| | Skydive | DeepDive |
| --- | --- | --- |
| Input | your screen (live video) | **rendered frames** of a game, or structured state |
| Output | mouse / keyboard actions | action keys (`up` `down` `left` `right` …) from a pluggable action space |
| Brain | closed cloud model | **whatever you want**: any OpenAI-compatible vision endpoint, local Ollama, an offline bot, or your own agent |
| Audience | just you | a **spectator studio**: live frame + thought stream + action log + score in one browser tab |
| Recording | none | GIF / MP4 with `--record` |
| Deployment | a desktop app | `pip install`, one command, runs locally |

**In one line**: `game frame → (vision LLM) → action → game`, plus a nice page that broadcasts it.

## Quickstart

```bash
pip install "deepdive-studio[all]"

deepdive demo                      # no key, no network: writes demo.gif
deepdive play snake --brain vlm    # → http://127.0.0.1:8000
```

From source:

```bash
git clone https://github.com/neonigeroption/deepdive
cd deepdive && pip install -e ".[all]"
```

`pillow` is the only hard dependency; FastAPI/uvicorn (studio), httpx (LLM calls) and imageio-ffmpeg (MP4)
are optional extras. `deepdive demo --brain heuristic` runs on `pillow` alone.

## The studio

<img src="assets/studio.png" width="900" alt="DeepDive Studio UI">

Left: the game frame the model sees (same bytes as `/api/frame.jpg`) and four HUD cards.
Right: the model's `thought` and a live action log (step, action, reason, score, latency).
Top: game, brain, model, LIVE pill, viewer count. Bottom: pick game/brain, start, stop.

## Four brains

| `--brain` | What the model gets | Needs a key | When to use |
| --- | --- | --- | --- |
| `heuristic` | nothing — local BFS / flood-fill / expectimax | ❌ | offline demo, baseline |
| `vlm` | one JPEG frame (data URL) + text state | ✅ | actual "look at the screen and play" |
| `text` | structured state + ASCII board | ✅ | cheap and fast; text-only models work |
| `external` | nothing — **your agent** feeds actions over HTTP | ❌ | bring your own policy |

```bash
deepdive play snake --brain text --model deepseek-v4.1-flash
deepdive play 2048 --brain heuristic --repeat           # auto-restart when it dies
deepdive play snake --brain vlm --record run.mp4
deepdive play snake --brain external                    # waits for POST /api/act
```

## Spend your DSH allowance

On a machine with **DeepSeek Harness (DSH)** installed, `deepdive` picks up that allowance automatically:

1. `$DSH_HOME/.credentials.yaml` → `refs.OPENCODE_GO_API_KEY`
2. `$DSH_HOME/profiles/*/cordis.patch.yml` → the `opencode-go` `baseURL` (and `x-opencode-session`)
3. a **vision-capable** model from that provider's catalogue (default `gemini-4-argon`)

```bash
deepdive doctor     # prints the resolved endpoint with the key masked
```

### Or any endpoint

```bash
export DEEPDIVE_API_BASE=https://api.openai.com/v1
export DEEPDIVE_API_KEY=sk-...
export DEEPDIVE_MODEL=gpt-4o-mini
deepdive play snake --brain vlm

deepdive play snake --brain vlm --base-url http://127.0.0.1:11434/v1 --model qwen2.5vl:7b
```

Order: explicit flags → `DEEPDIVE_*` → `OPENAI_*` → DSH allowance → local Ollama (`127.0.0.1:11434`).

## Add your own game

A game answers four questions: how to reset, how to advance, what the state is, what the frame looks like.

```python
from PIL import Image
from deepdive.games import Game, register

@register
class Pong(Game):
    id = "pong"
    title = "Pong"
    keys = ("up", "down")
    default_action = "up"
    prompt = "Keep the paddle under the ball. Actions: up, down. Answer with JSON."

    def reset(self): ...
    def apply(self, action: str): ...
    def state(self) -> dict: return {"ball": [x, y], "paddle": [px, py]}
    def text(self) -> str:    return f"ball=({x},{y}) paddle=({px},{py})"
    def render(self):         return Image.new("RGB", (480, 320), (0, 0, 0))
```

```bash
deepdive play pong --brain vlm
```

`snake.py` and `game2048.py` are the two reference implementations, and
`examples/catch_game.py` is a minimal third one you do **not** have to install — pass it with `--plugin`:

```bash
deepdive demo catch --plugin examples/catch_game.py
deepdive play catch --plugin examples/catch_game.py --brain vlm
```

## Bring your own agent

```bash
deepdive play snake --brain external
```

```python
import httpx, time

while True:
    state = httpx.get("http://127.0.0.1:8000/api/state").json()
    if state["done"]:
        break
    head, food = state["state"]["head"], state["state"]["food"]
    action = "up" if food[1] < head[1] else "down"
    httpx.post("http://127.0.0.1:8000/api/act", json={"action": action, "thought": "my agent"})
    time.sleep(0.1)
```

## Broadcast it

```bash
deepdive play snake --brain vlm --host 0.0.0.0 --port 8000
```

One WebSocket (`/ws`) fans out `hello`, `frame`, `decision`, `status`, `done`, `error`, `saved`.
Slow viewers are dropped rather than stalling the loop.

## Record

```bash
deepdive demo --out demo.gif
deepdive demo --out run.mp4 --stride 1
deepdive play snake --record run.gif --tick 0.05
```

## Skydive bridge (optional)

[`openai-skydive`](https://pypi.org/project/openai-skydive/)
([kevinjosethomas/skydive](https://github.com/kevinjosethomas/skydive)) is an unofficial Skydive WebRTC client.
DeepDive ships a bridge:

```bash
pip install openai-skydive
uv run openai-skydive login
deepdive skydive snake --steps 100
```

It streams `game.render()` as Skydive video and maps Skydive's `computer.press` commands
(`w/a/s/d`, `up/down/left/right`) to game actions, reporting `succeeded`/`failed` back.

## Architecture

```mermaid
flowchart LR
    G["Game: reset / apply / state / render"] -->|Observation| B["Brain: heuristic | vlm | text | external"]
    B -->|action + thought + latency| L["Session loop"]
    L --> G
    L --> H["Hub (fan-out, history)"]
    H -->|WebSocket /ws| U["Studio UI (browser)"]
    L --> R["Recorder (GIF / MP4)"]
    U -->|POST /api/start·stop·act| ST["Studio"]
    ST --> L
```

## Why not just use X?

A December 2026 scan of "AI plays a game while people watch" (stars are a snapshot):

| Project | ★ | What it is | What is missing |
| --- | ---: | --- | --- |
| [walidboulanouar/freefall](https://github.com/walidboulanouar/freefall) | 44.7k | macOS voice + screen desktop agent | no pluggable game API, no spectator page |
| [saadkamal/opensky](https://github.com/saadkamal/opensky) | 9.0k | cross-platform desktop agent | same |
| [MineDojo/Voyager](https://github.com/MineDojo/Voyager) | 7.4k | Minecraft lifelong-learning agent | not a screen→action loop |
| [fundotinc/joyride](https://github.com/fundotinc/joyride) | 974 | Android Skydive prototype | no spectator, no generic harness |
| [ThinkFlowLab/openSkydive](https://github.com/ThinkFlowLab/openSkydive) | 417 | any-model desktop agent | desktop agent, not a game studio |
| [OpenMOSS/MOSS-ZETA](https://github.com/OpenMOSS/MOSS-ZETA) | 130 | GTA V controller agent (8×H200) | hardware; livestreams on X |
| [kevinjosethomas/skydive](https://github.com/kevinjosethomas/skydive) | 8 | unofficial Skydive client | chatgpt.com bound; no UI, no recording |
| [badhope/melee](https://github.com/badhope/melee) | 3 | AI-game broadcast bus | no agent at all |
| **DeepDive** | — | **local game ↔ any vision model ↔ live studio** | — |

Nothing put all of it together — pluggable game API, model-agnostic frame loop, self-hosted spectator page,
zero-key offline demo, recording, and a Skydive bridge. DeepDive does.

## Development

```bash
pip install -e ".[dev]"
pytest -q
deepdive list
```

## Roadmap

- [ ] Pong / Tetris / Minesweeper (and a stress test of the game API)
- [ ] Window capture input (`mss` / `dxcam`) + real mouse/keyboard injection
- [ ] Viewer chat + OBS overlay
- [ ] Multi-agent races with a leaderboard
- [ ] `deepdive bench`: score and cost per point, heuristic vs VLMs
- [ ] Unified `frames + actions + thoughts` event log per session

## License

[MIT](LICENSE). Skydive is a trademark of its owner; this project is not affiliated with OpenAI.
