"""The conductor: one game, one brain, one loop, many viewers."""
from __future__ import annotations

import asyncio
import base64
import time
from typing import Any, Callable

from .brains.base import Brain
from .games.base import Game, Observation


class Hub:
    """Fan-out of JSON events to every connected spectator."""

    def __init__(self, history: int = 300) -> None:
        self._subs: set[asyncio.Queue[dict[str, Any]]] = set()
        self.history: list[dict[str, Any]] = []
        self.max_history = history

    # -- subscribers --------------------------------------------------------
    def subscribe(self) -> asyncio.Queue[dict[str, Any]]:
        queue: asyncio.Queue[dict[str, Any]] = asyncio.Queue(maxsize=64)
        self._subs.add(queue)
        return queue

    def unsubscribe(self, queue: asyncio.Queue[dict[str, Any]]) -> None:
        self._subs.discard(queue)

    @property
    def viewers(self) -> int:
        return len(self._subs)

    # -- publishing ---------------------------------------------------------
    async def publish(self, event: dict[str, Any]) -> None:
        if event.get("type") != "frame":
            self.history.append(event)
            if len(self.history) > self.max_history:
                del self.history[: len(self.history) - self.max_history]
        for queue in list(self._subs):
            try:
                queue.put_nowait(event)
            except asyncio.QueueFull:
                pass  # a slow viewer never stalls the game

    def clear(self) -> None:
        self.history.clear()


class Session:
    """Runs one game with one brain and publishes every step."""

    def __init__(
        self,
        game: Game,
        brain: Brain,
        hub: Hub,
        *,
        tick: float = 0.08,
        max_steps: int = 0,
        on_frame: Callable[[bytes, Observation], None] | None = None,
    ) -> None:
        self.game = game
        self.brain = brain
        self.hub = hub
        self.tick = max(0.0, float(tick))
        self.max_steps = int(max_steps)
        self.on_frame = on_frame

        self.last_frame: bytes | None = None
        self.last_obs: Observation | None = None
        self.decision_count = 0
        self.started = time.perf_counter()
        self.finished = False
        self.reason = ""
        self.steps = 0

    # -- helpers ------------------------------------------------------------
    @property
    def running(self) -> bool:
        return not self.finished

    def frame_event(self, jpeg: bytes, obs: Observation) -> dict[str, Any]:
        return {
            "type": "frame",
            "jpeg": "data:image/jpeg;base64," + base64.b64encode(jpeg).decode("ascii"),
            "step": obs.step,
            "score": obs.score,
            "done": obs.done,
        }

    async def publish_frame(self, obs: Observation) -> bytes:
        jpeg = obs.jpeg()
        self.last_frame = jpeg
        if self.on_frame is not None:
            self.on_frame(jpeg, obs)
        await self.hub.publish(self.frame_event(jpeg, obs))
        return jpeg

    def info(self) -> dict[str, Any]:
        obs = self.last_obs
        return {
            "type": "status",
            "game": self.game.id,
            "game_title": self.game.title,
            "brain": self.brain.id,
            "model": getattr(self.brain, "model", "") or self.brain.id,
            "running": not self.finished,
            "done": bool(obs.done) if obs else False,
            "score": obs.score if obs else 0,
            "step": obs.step if obs else 0,
            "elapsed": round(time.perf_counter() - self.started, 1),
            "viewers": self.hub.viewers,
            "summary": self.game.summary,
            "keys": list(self.game.keys),
            "prompt": self.game.prompt,
        }

    # -- the loop -----------------------------------------------------------
    async def run(self) -> None:
        game = self.game
        obs = game.observe()
        self.last_obs = obs
        await self.hub.publish({**self.info(), "running": True})
        try:
            while True:
                await self.publish_frame(obs)
                if obs.done:
                    self.reason = "game-over"
                    break
                if self.max_steps and obs.step >= self.max_steps:
                    self.reason = "step-limit"
                    break

                decision = await self.brain.act(obs)
                action = game.normalize(decision.action)
                game.apply(action)
                obs = game.observe()
                self.last_obs = obs
                self.steps = obs.step
                self.decision_count += 1

                await self.hub.publish(
                    {
                        "type": "decision",
                        "step": obs.step,
                        "action": action,
                        "thought": decision.thought,
                        "latency": round(decision.latency, 3),
                        "model": decision.model or getattr(self.brain, "model", ""),
                        "source": decision.source,
                        "usage": decision.usage,
                        "score": obs.score,
                        "done": obs.done,
                    }
                )
                if self.tick:
                    await asyncio.sleep(self.tick)
            await self.publish_frame(obs)
        finally:
            self.finished = True
            await self.hub.publish(
                {
                    "type": "done",
                    "reason": self.reason or "stopped",
                    "score": obs.score,
                    "step": obs.step,
                    "elapsed": round(time.perf_counter() - self.started, 1),
                }
            )
            await self.brain.aclose()
