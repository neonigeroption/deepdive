"""Bridge a DeepDive game to ChatGPT's Skydive (optional).

``pip install openai-skydive`` then::

    deepdive skydive snake --steps 200

Skydive gets a live H.264 video of our game over WebRTC, and its
``computer.press`` commands come back as snake moves.  This is the open
counterpart of the example in kevinjosethomas/skydive, wired to a game we can
also watch in the DeepDive studio.
"""
from __future__ import annotations

import asyncio
from typing import Any, Mapping

from .games import make_game

KEY_MAP: dict[str, str] = {
    "w": "up",
    "s": "down",
    "a": "left",
    "d": "right",
    "up": "up",
    "down": "down",
    "left": "left",
    "right": "right",
    "arrowup": "up",
    "arrowdown": "down",
    "arrowleft": "left",
    "arrowright": "right",
}


def _key(command: Mapping[str, Any]) -> str:
    """Normalise a Skydive ``computer.press`` command to a bare key name."""
    value = command.get("key") or command.get("character")
    if isinstance(value, str):
        return value.lower().removeprefix("arrow").strip("_").strip()
    return ""


async def run_bridge(
    game_id: str = "snake",
    *,
    seed: int = 0,
    steps: int = 200,
    timeout: float = 600.0,
    fps: int = 20,
) -> int:
    """Let Skydive play; returns the number of accepted actions."""
    try:
        from skydive import ActionSpace, SkydiveSession, VideoInput, signaler
    except ImportError as exc:  # pragma: no cover - optional dependency
        raise ImportError("install the bridge with: pip install openai-skydive") from exc
    try:
        import av
    except ImportError as exc:  # pragma: no cover
        raise ImportError("openai-skydive needs PyAV: pip install av") from exc

    game = make_game(game_id, seed=seed)
    accepted = {"n": 0}

    def parse(command: Mapping[str, Any]) -> str | None:
        return KEY_MAP.get(_key(command))

    actions = ActionSpace({"computer.press": parse})

    async def frames():
        while not game.done:
            yield av.VideoFrame.from_image(game.render().convert("RGB"))
            await asyncio.sleep(1.0 / max(1, fps))

    done = asyncio.Event()

    async def consume(session) -> None:
        async for event in session.events():
            action = event.action
            if action is None:
                continue
            ok = (not game.done) and action in game.keys
            if ok:
                game.apply(action)
                accepted["n"] += 1
                print(f"[skydive] {accepted['n']:>3} {action:<5} score={game.score}", flush=True)
            session.send_result(
                event.update.command_id,
                "succeeded" if ok else "failed",
                code=None if ok else "invalid_command",
            )
            if game.done or accepted["n"] >= steps:
                done.set()
                return

    context = f"DeepDive game '{game.title}': {game.summary} A game loop supplies the video; you only send key presses."
    async with SkydiveSession(
        signaler(context=context),
        actions,
        video=VideoInput(frames(), fps=fps),
        instruction=game.prompt,
    ) as session:
        listener = asyncio.create_task(consume(session))
        try:
            await asyncio.wait_for(done.wait(), timeout)
        except asyncio.TimeoutError:
            print(f"[skydive] timed out after {timeout:.0f}s", flush=True)
        finally:
            listener.cancel()
            await asyncio.gather(listener, return_exceptions=True)

    print(f"[skydive] finished: score={game.score} actions={accepted['n']} steps={game.step_count}", flush=True)
    return accepted["n"]
