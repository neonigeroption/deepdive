# Contributing

Thanks for wanting to make DeepDive better. Two kinds of contributions are especially valuable:
**games** and **brains**.

## Setup

```bash
git clone https://github.com/neonigeroption/deepdive
cd deepdive
pip install -e ".[dev]"
pytest -q
deepdive list
```

Python 3.10+. No key is needed for `deepdive demo --brain heuristic`.

## Adding a game

Subclass `deepdive.games.base.Game`, decorate with `@register`:

```python
from deepdive.games import Game, register

@register
class Minesweeper(Game):
    id = "minesweeper"
    title = "Minesweeper"
    summary = "9x9 board, 10 mines."
    keys = ("open", "flag")
    default_action = "open"
    prompt = "..."            # rules + the JSON answer format

    def reset(self): ...
    def apply(self, action: str): ...
    def state(self) -> dict: ...
    def text(self) -> str: ...
    def render(self): return Image.new("RGB", (480, 480))
```

Checklist:

- `apply()` must ignore/repair illegal actions itself — the loop never validates them for you.
- `reset()` must be deterministic given `self.seed` (same seed → same frames).
- `state()` must be JSON-serialisable; `text()` must be short (it goes into prompts).
- `render()` must return an RGB `PIL.Image` of a **stable size** (the recorder assumes it).
- `default_action` must be a legal key (it is what a broken model call falls back to).
- Add a test that plays ~50 steps with the heuristic (or asserts `state()` shape).

Put it in `deepdive/games/<name>.py` and import it in `deepdive/games/__init__.py`.

## Adding a brain

Subclass `deepdive.brains.base.Brain`:

```python
class MyBrain(Brain):
    id = "mine"
    title = "My brain"
    model = "paper-title"

    async def act(self, obs) -> Decision:
        return Decision(action=..., thought="...", latency=..., source="mine")
```

- Never raise for network errors — return a legal fallback action and set `source="…:error"`.
- Keep `thought` short (it is streamed to the UI and shown in the log).
- Add it to `make_brain()` in `deepdive/brains/__init__.py` and to `BRAIN_IDS`.
- If it hits an HTTP endpoint, build it on `httpx.AsyncClient` so it can be tested against a local mock
  (see `tests/test_session.py::mock_llm`).

## Changing the studio

`deepdive/web/index.html` is a single file with inline CSS/JS — no CDN, no build step. Keep it that way.
Server contract: `deepdive/server.py`; events: see `docs/architecture.md`.

## What we look for in a PR

- A sentence in the README if it is user-facing.
- A test that would fail before your change.
- No secrets in logs: never print a key; use `LlmConfig.describe()`.
- `pytest -q` green.

## Reporting bugs

Attach the output of `deepdive doctor` (the key is masked) and the command you ran.
