"""Brain registry — ``--brain heuristic | vlm | text | external``."""
from __future__ import annotations

from .base import Brain, Decision
from .external import ChannelBrain
from .heuristic import HeuristicBrain
from .vlm import VlmBrain

BRAIN_IDS = ("heuristic", "vlm", "text", "external")


def make_brain(
    name: str,
    *,
    model: str | None = None,
    base_url: str | None = None,
    api_key: str | None = None,
    timeout: float = 120.0,
    reasoning_effort: str = "",
) -> Brain:
    """Build a brain by name, resolving the LLM endpoint lazily."""
    key = name.strip().lower()
    if key in ("heuristic", "bot", "offline"):
        return HeuristicBrain()
    if key == "external":
        return ChannelBrain()
    if key in ("vlm", "vision", "llm"):
        from ..llm import resolve_llm

        cfg = resolve_llm(model=model, base_url=base_url, api_key=api_key)
        return VlmBrain(cfg, modality="image", timeout=timeout, reasoning_effort=reasoning_effort)
    if key == "text":
        from ..llm import resolve_llm

        cfg = resolve_llm(model=model, base_url=base_url, api_key=api_key)
        return VlmBrain(cfg, modality="text", timeout=timeout, reasoning_effort=reasoning_effort)
    raise KeyError(f"unknown brain {name!r} (try: {', '.join(BRAIN_IDS)})")


__all__ = ["Brain", "Decision", "HeuristicBrain", "VlmBrain", "ChannelBrain", "make_brain", "BRAIN_IDS"]
