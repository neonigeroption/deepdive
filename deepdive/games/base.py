"""The game plugin interface.

A game is a tiny state machine.  It has to answer four questions:

* ``reset()``  — start a fresh round.
* ``apply(key)`` — advance one step with one action key.
* ``render()`` — draw the frame the brain (and the audience) sees.
* ``state()`` / ``text()`` — give a JSON snapshot and a compact text view.

Everything else (turning frames into actions, streaming, recording) belongs to
the brains and the studio, never to the game.
"""
from __future__ import annotations

import io
import random
from abc import ABC, abstractmethod
from dataclasses import dataclass
from typing import Any

from PIL import Image


@dataclass(frozen=True)
class Observation:
    """One frozen look at the game: frame + structured state + wording."""

    game: str
    step: int
    score: int
    done: bool
    keys: tuple[str, ...]
    prompt: str
    state: dict[str, Any]
    text: str
    frame: Image.Image

    def jpeg(self, quality: int = 80) -> bytes:
        buf = io.BytesIO()
        self.frame.convert("RGB").save(buf, format="JPEG", quality=quality)
        return buf.getvalue()


class Game(ABC):
    """Base class for every playable environment."""

    id: str = ""
    title: str = ""
    summary: str = ""
    keys: tuple[str, ...] = ()
    prompt: str = ""
    default_action: str = ""

    def __init__(self, seed: int = 0) -> None:
        self.seed = int(seed)
        self.step_count = 0
        self.score = 0
        self.done = False
        self.rng = random.Random(self.seed)

    # -- the four methods a plugin implements -------------------------------
    @abstractmethod
    def reset(self) -> None:
        """Start a new round (also callable mid-session)."""

    @abstractmethod
    def apply(self, action: str) -> None:
        """Advance one step with ``action`` (one of ``self.keys``)."""

    @abstractmethod
    def state(self) -> dict[str, Any]:
        """JSON-serialisable snapshot."""

    @abstractmethod
    def text(self) -> str:
        """Compact human/model readable description of the current state."""

    @abstractmethod
    def render(self) -> Image.Image:
        """Draw the frame (RGB PIL image)."""

    # -- helpers ------------------------------------------------------------
    def observe(self) -> Observation:
        return Observation(
            game=self.id,
            step=self.step_count,
            score=self.score,
            done=self.done,
            keys=self.keys,
            prompt=self.prompt,
            state=self.state(),
            text=self.text(),
            frame=self.render(),
        )

    def normalize(self, action: str) -> str:
        """Map sloppy model output onto a legal key (or the default)."""
        if not action:
            return self.default_action
        a = str(action).strip().lower()
        a = a.strip("`'\".,!?[](){}<>")
        if a in self.keys:
            return a
        for key in self.keys:
            if a.endswith(key) or a.startswith(key):
                return key
        alias = self.aliases()
        if a in alias:
            return alias[a]
        return self.default_action

    def aliases(self) -> dict[str, str]:
        return {}
