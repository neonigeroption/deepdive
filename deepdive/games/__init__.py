"""Built-in games and the plugin registry."""
from __future__ import annotations

from .base import Game, Observation
from .game2048 import Game2048
from .snake import Snake

BUILTIN: tuple[type[Game], ...] = (Snake, Game2048)
REGISTRY: dict[str, type[Game]] = {cls.id: cls for cls in BUILTIN}


def register(cls: type[Game]) -> type[Game]:
    """Decorator: make a Game subclass importable by ``deepdive play <id>``."""
    if not cls.id:
        raise ValueError(f"{cls.__name__} needs an id")
    REGISTRY[cls.id] = cls
    return cls


def make_game(game_id: str, seed: int = 0) -> Game:
    key = game_id.strip().lower()
    if key not in REGISTRY:
        known = ", ".join(sorted(REGISTRY))
        raise KeyError(f"unknown game {game_id!r} (try: {known})")
    return REGISTRY[key](seed=seed)


def list_games() -> list[dict[str, object]]:
    return [
        {"id": cls.id, "title": cls.title, "summary": cls.summary, "keys": list(cls.keys)}
        for cls in REGISTRY.values()
    ]


__all__ = ["Game", "Observation", "register", "make_game", "list_games", "REGISTRY"]
