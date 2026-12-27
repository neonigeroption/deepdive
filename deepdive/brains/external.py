"""External-agent brain: your own agent drives the game over HTTP.

While a session uses this brain the studio exposes::

    GET  /api/state   -> the current Observation as JSON (+ the last frame URL)
    POST /api/act     -> {"action": "up"}  (or {"thought": "...", "action": "..."})

One action per step.  If nothing arrives within ``timeout`` seconds the brain
keeps waiting (``timeout=0``) or repeats the last action (``timeout>0``).
"""
from __future__ import annotations

import asyncio
import time

from ..games.base import Observation
from .base import Brain, Decision


class ChannelBrain(Brain):
    id = "external"
    title = "External agent"
    model = "http"

    def __init__(self, timeout: float = 0.0) -> None:
        self._queue: asyncio.Queue[tuple[str, str]] = asyncio.Queue()
        self._last = ""
        self.timeout = timeout

    def submit(self, action: str, thought: str = "") -> None:
        self._queue.put_nowait((action, thought))

    @property
    def waiting(self) -> int:
        return self._queue.qsize()

    async def act(self, obs: Observation) -> Decision:
        t0 = time.perf_counter()
        try:
            if self.timeout > 0:
                action, thought = await asyncio.wait_for(self._queue.get(), self.timeout)
            else:
                action, thought = await self._queue.get()
        except asyncio.TimeoutError:
            held = self._last or (obs.keys[0] if obs.keys else "")
            return Decision(
                action=held,
                thought="external agent silent — holding the last action",
                latency=time.perf_counter() - t0,
                source="external:timeout",
            )
        self._last = action
        return Decision(
            action=action,
            thought=thought or f"external agent chose {action}",
            latency=time.perf_counter() - t0,
            model="external agent",
            source="external",
        )
