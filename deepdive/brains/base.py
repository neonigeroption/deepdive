"""The brain interface: turn one Observation into one action."""
from __future__ import annotations

from abc import ABC, abstractmethod
from dataclasses import dataclass, field
from typing import Any

from ..games.base import Observation


@dataclass
class Decision:
    """What a brain decided, plus how it decided (shown in the studio)."""

    action: str
    thought: str = ""
    latency: float = 0.0
    usage: dict[str, Any] = field(default_factory=dict)
    model: str = ""
    source: str = ""

    def to_dict(self) -> dict[str, Any]:
        return {
            "action": self.action,
            "thought": self.thought,
            "latency": round(self.latency, 3),
            "usage": self.usage,
            "model": self.model,
            "source": self.source,
        }


class Brain(ABC):
    id: str = ""
    title: str = ""
    model: str = ""
    #: some brains (the external channel) may want to be told about a finished game
    needs_frames: bool = True

    @abstractmethod
    async def act(self, obs: Observation) -> Decision:
        """Choose an action key for this observation."""

    async def aclose(self) -> None:  # pragma: no cover - default no-op
        return None
