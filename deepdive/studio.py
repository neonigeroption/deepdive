"""The studio: one live session at a time, restartable, recordable."""
from __future__ import annotations

import asyncio
from pathlib import Path
from typing import Any

from .brains import BRAIN_IDS, make_brain
from .brains.base import Brain
from .brains.external import ChannelBrain
from .games import REGISTRY, make_game
from .recorder import Recorder
from .session import Hub, Session


class Studio:
    """Glue between the HTTP API, the session loop and the recorder."""

    def __init__(
        self,
        *,
        game: str = "snake",
        brain: str = "heuristic",
        seed: int = 0,
        tick: float = 0.08,
        max_steps: int = 0,
        model: str | None = None,
        base_url: str | None = None,
        api_key: str | None = None,
        timeout: float = 120.0,
        record: str | Path | None = None,
        auto_restart: bool = False,
    ) -> None:
        self.game_id = game
        self.brain_name = brain
        self.seed = int(seed)
        self.tick = float(tick)
        self.max_steps = int(max_steps)
        self.model = model or ""
        self.base_url = base_url
        self.api_key = api_key
        self.timeout = timeout
        self.record_path = str(record) if record else None
        self.auto_restart = auto_restart

        self.hub = Hub()
        self.session: Session | None = None
        self.brain: Brain | None = None
        self.recorder: Recorder | None = None
        self._task: asyncio.Task[None] | None = None
        self._lock = asyncio.Lock()
        self._stop_requested = False

    # ------------------------------------------------------------------ state
    @property
    def running(self) -> bool:
        return self._task is not None and not self._task.done()

    def snapshot(self) -> dict[str, Any]:
        info = self.session.info() if self.session else {}
        info.update(
            {
                "type": "status",
                "game": self.game_id,
                "brain": getattr(self.brain, "id", self.brain_name),
                "model": getattr(self.brain, "model", "") or "",
                "running": self.running,
                "score": info.get("score", 0),
                "step": info.get("step", 0),
                "viewers": self.hub.viewers,
                "seed": self.seed,
                "recording": self.record_path,
                "auto_restart": self.auto_restart,
                "history": list(self.hub.history[-40:]),
            }
        )
        return info

    # ------------------------------------------------------------------- start
    async def start(
        self,
        *,
        game: str | None = None,
        brain: str | None = None,
        seed: int | None = None,
        model: str | None = None,
    ) -> dict[str, Any]:
        # validate before touching a running session
        if game and game.strip().lower() not in REGISTRY:
            raise KeyError(f"unknown game {game!r} (known: {', '.join(sorted(REGISTRY))})")
        if brain and brain.strip().lower() not in BRAIN_IDS:
            raise KeyError(f"unknown brain {brain!r} (known: {', '.join(BRAIN_IDS)})")
        async with self._lock:
            await self._cancel()
            if game:
                self.game_id = game.strip().lower()
            if brain:
                self.brain_name = brain.strip().lower()
            if seed is not None:
                self.seed = int(seed)
            if model:
                self.model = model
            self._stop_requested = False
            self._task = asyncio.create_task(self._controller(), name="deepdive-session")
        return self.snapshot()

    async def stop(self) -> dict[str, Any]:
        self._stop_requested = True
        async with self._lock:
            await self._cancel()
        await self.hub.publish({**self.snapshot(), "type": "status"})
        return self.snapshot()

    async def _cancel(self) -> None:
        task = self._task
        self._task = None
        if task and not task.done():
            task.cancel()
            try:
                await task
            except (asyncio.CancelledError, Exception):
                pass
        if self.brain is not None and not isinstance(self.brain, ChannelBrain):
            try:
                await self.brain.aclose()
            except Exception:
                pass
        self.brain = None

    # -------------------------------------------------------------------- loop
    def _build_brain(self) -> Brain:
        return make_brain(
            self.brain_name,
            model=self.model or None,
            base_url=self.base_url,
            api_key=self.api_key,
            timeout=self.timeout,
        )

    async def _controller(self) -> None:
        try:
            while True:
                game = make_game(self.game_id, seed=self.seed)
                brain = self._build_brain()
                self.brain = brain
                self.recorder = Recorder(self.record_path) if self.record_path else None
                session = Session(
                    game,
                    brain,
                    self.hub,
                    tick=self.tick,
                    max_steps=self.max_steps,
                    on_frame=self.recorder.add if self.recorder else None,
                )
                self.session = session
                await self.hub.publish({**session.info(), "running": True, "seed": self.seed})
                try:
                    await session.run()
                except asyncio.CancelledError:
                    raise
                except Exception as exc:  # a broken brain must not kill the studio
                    await self.hub.publish(
                        {"type": "error", "message": f"{type(exc).__name__}: {exc}"}
                    )
                finally:
                    if self.recorder is not None and len(self.recorder):
                        try:
                            saved = self.recorder.save()
                            await self.hub.publish({"type": "saved", "path": str(saved)})
                        except Exception as exc:
                            await self.hub.publish({"type": "error", "message": f"recording: {exc}"})
                if self._stop_requested or not self.auto_restart:
                    break
                self.seed += 1
                await asyncio.sleep(1.0)
        except asyncio.CancelledError:
            raise
        finally:
            self._task = None

    # ---------------------------------------------------------------- external
    def submit(self, action: str, thought: str = "") -> bool:
        brain = self.brain
        if isinstance(brain, ChannelBrain):
            brain.submit(action, thought)
            return True
        return False
