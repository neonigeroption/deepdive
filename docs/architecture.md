# Architecture

```
 deepdive/
 ├─ games/        plugins:  base.py · snake.py · game2048.py
 ├─ brains/       base.py · heuristic.py · vlm.py (image + text) · external.py
 ├─ session.py    Hub (fan-out) + Session (the one loop)
 ├─ studio.py     Studio: start/stop/auto-restart/record, owns the Brain
 ├─ server.py     FastAPI: /, /ws, /api/*  +  web/index.html (single file, no CDN)
 ├─ recorder.py   GIF (Pillow) / MP4 (imageio-ffmpeg)
 ├─ llm.py        endpoint resolution (flags → env → DSH → Ollama)
 ├─ skydive_bridge.py
 └─ cli.py
```

## The loop

```
Session.run():
  obs = game.observe()                    # frame + state + text
  publish status
  while True:
      publish frame(obs)                  # JPEG → base64 → Hub → every WS
      if obs.done:                break    # game over
      if max_steps and obs.step >= max_steps: break
      decision = await brain.act(obs)     # heuristic | vlm | text | external
      game.apply(game.normalize(decision.action))
      obs = game.observe()
      publish decision(action, thought, latency, usage, score)
      await asyncio.sleep(tick)           # pacing; 0 for recordings
  publish frame(obs)
  publish done
```

### Why the game advances per *action*, not per *wall-clock tick*

A vision model needs 1–5 s per step. If snake moved on a timer the model would be dead before it answered.
So **one step = one action**: the frame the model sees is exactly the frame it acted on, and latency only
affects pacing. This is also what makes a session reproducible from an action log.

`tick` (seconds between steps) is purely presentation: `0.08` for the heuristic bot, `0` for rendering
a recording as fast as possible. The brain's own latency is measured separately and shown in the log.

## Observation

`Game.observe()` returns a frozen `Observation`:

| field | type | used by |
| --- | --- | --- |
| `frame` | `PIL.Image` (RGB) | `vlm` brain, `/api/frame.jpg`, recorder |
| `state` | JSON-able dict | `heuristic`, `text` brain, UI, external agents |
| `text` | short human/LLM readable string (board, score, legal moves) | `text` + `vlm` prompt, `/api/state` |
| `keys` | tuple of legal action keys | parsing model output, `normalize` |
| `prompt` | game rules + answer format | every LLM brain |
| `step`, `score`, `done` | ints/bool | everything |

`Game.normalize(action)` is the guard rail between "what a model typed" and "a legal key":
exact match → suffix/prefix match → game aliases (`w/a/s/d`) → `default_action`.

## Brains

`Brain.act(obs) -> Decision(action, thought, latency, usage, model, source)`.

- `HeuristicBrain` — runs the search in `asyncio.to_thread`, ~2 ms per move:
  BFS to food + flood-fill safety (snake); depth-limited expectimax (2048).
- `VlmBrain` — one `/chat/completions` POST with a `data:image/jpeg;base64,…` URL plus the text state
  and the last `history` decisions. Parses JSON first, then keywords, then `w/a/s/d`; a failed call
  returns a legal fallback action with `source="vlm:error"` instead of raising.
- `VlmBrain(modality="text")` — same but no image (cheap models, ASCII board).
- `ChannelBrain` — `await queue.get()`; the studio fills the queue from `POST /api/act`.

Brains never touch the game. Games never call a model. The session is the only place they meet.

## Hub & WebSocket

`Hub` is a set of bounded `asyncio.Queue`s (64 events each). `publish` does `put_nowait` and **drops**
when a viewer is slow — a laggy browser never slows the game. Non-frame events are kept in a ring buffer
(300) so `hello` can replay the recent history to a late joiner, and `frame` is stored separately as
`Session.last_frame` for `/api/frame.jpg`.

Event types: `hello`, `status`, `frame`, `decision`, `done`, `error`, `saved`.

## Studio

One session at a time. `start(game, brain, seed, model)` validates names, cancels the previous controller
task, then spawns `_controller()` on the server's loop. `_controller` builds `game + brain` per round,
runs `Session`, saves the recording when the round ends, and — with `--repeat` — bumps `seed` and starts
another round. `stop()` cancels the task and marks `_stop_requested`.

Only the studio holds a reference to the `Brain`, which is how `POST /api/act` reaches a `ChannelBrain`.

## HTTP API

| method | path | body / notes |
| --- | --- | --- |
| GET | `/` | the studio page |
| GET | `/api/status` | snapshot: game, brain, model, running, score, step, viewers, history |
| GET | `/api/games` | the registry (`id`, `title`, `summary`, `keys`) |
| GET | `/api/state` | last `Observation` + `frame: "/api/frame.jpg"` (404 before the first step) |
| GET | `/api/frame.jpg` | last JPEG |
| POST | `/api/start` | `{game, brain, seed?, model?}` → 400 on unknown game/brain |
| POST | `/api/stop` | — |
| POST | `/api/act` | `{action, thought?}` → `{queued: true}` (external brain only) |
| WS | `/ws` | `hello` + live events |

## Endpoint resolution (`llm.py`)

1. CLI flags → 2. `DEEPDIVE_API_BASE/API_KEY/MODEL` → 3. `OPENAI_BASE_URL/OPENAI_API_KEY`
→ 4. DSH: `$DSH_HOME/.credentials.yaml` `refs.OPENCODE_GO_API_KEY` + the `opencode-go` block in
`$DSH_HOME/profiles/*/cordis.patch.yml` (`baseURL`, `x-opencode-session`, model catalogue; picks a model
that declares `image` input, default `gemini-4-argon`) → 5. Ollama at `127.0.0.1:11434`.

`LlmConfig.describe()` masks the key (`oc_sk_…(51 chars)`) — it is what `deepdive doctor` prints.

## Recording

`Recorder.add(jpeg, obs)` is the `Session.on_frame` callback. Frames are downscaled to `width` once
(consistent size), `stride` keeps every Nth frame, and `save()` writes:

- `.gif` — quantized to `gif_colors` (no dithering: much smaller), per-frame duration from the real
  timestamps clamped to 20–1000 ms, `optimize=True` **without** disposal=2 (that one flag is the
  difference between 550 KB and 2.4 MB for the same demo);
- `.mp4/.webm/.mov` — `imageio_ffmpeg.write_frames`, fps from measured frame spacing.

## Plugins from the CLI

`deepdive play <game> --plugin examples/catch_game.py` imports the file by path, so any `@register`
`Game` subclass in it joins the registry for that process. No packaging step needed.

## Testing

`pytest -q` (40 tests) covers: snake/2048 rules and determinism, render size + JPEG magic, alias
normalisation, plugin registration, action parsing (JSON / keyword / wasd / false positives), heuristic
scores, endpoint resolution (env + DSH), a mocked vision endpoint (asserts the image data URL is sent and
the action parsed), a broken endpoint (must not raise), session event ordering, hub queue caps, GIF/MP4
output, the real HTTP API, external `/api/act`, a live WebSocket stream, and the CLI surface.
