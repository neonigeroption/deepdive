"""Offline bots — no key, no network, deterministic.

They exist for three reasons: a zero-cost demo (`deepdive demo`), a fallback when
the vision endpoint is slow or down, and a baseline to compare a model against.
"""
from __future__ import annotations

import asyncio
import time
from collections import deque
from typing import Any

from ..games.base import Observation
from ..games.game2048 import SIZE, move_grid
from .base import Brain, Decision

DIRS = {"up": (0, -1), "down": (0, 1), "left": (-1, 0), "right": (1, 0)}
OPPOSITE = {"up": "down", "down": "up", "left": "right", "right": "left"}


# --------------------------------------------------------------------- snake
def _snake_step(
    body: list[tuple[int, int]], action: str, food: tuple[int, int] | None, cols: int, rows: int
) -> tuple[list[tuple[int, int]], bool] | None:
    dx, dy = DIRS[action]
    hx, hy = body[-1]
    nx, ny = hx + dx, hy + dy
    if not (0 <= nx < cols and 0 <= ny < rows):
        return None
    grows = (nx, ny) == food
    occupied = set(body if grows else body[1:])
    if (nx, ny) in occupied:
        return None
    new_body = (body if grows else body[1:]) + [(nx, ny)]
    return new_body, grows


def _free_space(body: list[tuple[int, int]], cols: int, rows: int) -> int:
    blocked = set(body[:-1])
    start = body[-1]
    seen = {start}
    stack = [start]
    count = 0
    while stack:
        x, y = stack.pop()
        for dx, dy in DIRS.values():
            n = (x + dx, y + dy)
            if 0 <= n[0] < cols and 0 <= n[1] < rows and n not in blocked and n not in seen:
                seen.add(n)
                stack.append(n)
                count += 1
    return count


def _bfs(head: tuple[int, int], goal: tuple[int, int],
         blocked: set[tuple[int, int]], cols: int, rows: int) -> int | None:
    if head == goal:
        return 0
    seen = {head}
    q = deque([(head, 0)])
    while q:
        (x, y), dist = q.popleft()
        for dx, dy in DIRS.values():
            n = (x + dx, y + dy)
            if not (0 <= n[0] < cols and 0 <= n[1] < rows) or n in blocked or n in seen:
                continue
            if n == goal:
                return dist + 1
            seen.add(n)
            q.append((n, dist + 1))
    return None


def snake_action(state: dict[str, Any]) -> tuple[str, str]:
    """Best next move for a snake state. Returns (action, one-line reason)."""
    cols, rows = state["cols"], state["rows"]
    body = [tuple(p) for p in state["snake"]]
    food = tuple(state["food"]) if state["food"] else None
    direction = state["direction"]
    length = len(body)

    candidates = []
    for action in ("up", "down", "left", "right"):
        if action == OPPOSITE[direction]:
            continue
        step = _snake_step(body, action, food, cols, rows)
        if step is None:
            continue
        new_body, grows = step
        space = _free_space(new_body, cols, rows)
        dist = None
        if food is not None and not grows:
            dist = _bfs(new_body[-1], food, set(new_body[:-1]), cols, rows)
        if grows:
            value = 10000.0 + space * 2
            reason = f"eat food, {space} free cells left"
        elif dist is not None and space >= length:
            value = 5000.0 - dist * 4 + space * 2
            reason = f"food in {dist} steps, {space} free cells, tail safe"
        elif dist is not None:
            value = 1500.0 - dist * 4 + space * 2
            reason = f"food in {dist} steps, but only {space} free cells"
        else:
            value = space * 10.0
            reason = f"no path to food, keep {space} free cells"
        if space < length * 0.6:
            value -= 800.0  # do not walk into a dead end
        candidates.append((value, action, reason, space))

    if not candidates:
        return direction, "trapped — holding direction"
    candidates.sort(reverse=True)
    _, action, reason, _ = candidates[0]
    return action, reason


# ---------------------------------------------------------------------- 2048
def _evaluate(grid: list[list[int]]) -> float:
    empty = sum(1 for row in grid for v in row if v == 0)
    smoothness = 0
    monotonicity = 0
    for r in range(SIZE):
        for c in range(SIZE):
            v = grid[r][c]
            if not v:
                continue
            if c + 1 < SIZE and grid[r][c + 1]:
                smoothness += abs(v - grid[r][c + 1])
            if r + 1 < SIZE and grid[r + 1][c]:
                smoothness += abs(v - grid[r + 1][c])
            if c + 1 < SIZE and v > grid[r][c + 1]:
                monotonicity += v - grid[r][c + 1]
            if r + 1 < SIZE and v > grid[r + 1][c]:
                monotonicity += v - grid[r + 1][c]
    peak = max(max(row) for row in grid)
    return empty * 2.7 - smoothness * 0.1 - monotonicity * 0.5 + peak * 0.1


def _expectimax(grid: list[list[int]], depth: int, player: bool) -> float:
    if depth <= 0:
        return _evaluate(grid)
    if player:
        best = float("-inf")
        for action in ("up", "down", "left", "right"):
            new, points, changed = move_grid(grid, action)
            if changed:
                best = max(best, points * 0.1 + _expectimax(new, depth - 1, False))
        return best if best > float("-inf") else _evaluate(grid)
    empties = [(r, c) for r in range(SIZE) for c in range(SIZE) if not grid[r][c]]
    if not empties:
        return _evaluate(grid)
    total = 0.0
    for r, c in empties:
        g2 = [row[:] for row in grid]
        g2[r][c] = 2
        total += 0.9 * _expectimax(g2, depth - 1, True)
        g4 = [row[:] for row in grid]
        g4[r][c] = 4
        total += 0.1 * _expectimax(g4, depth - 1, True)
    return total / len(empties)


def game2048_action(state: dict[str, Any], depth: int = 3) -> tuple[str, str]:
    grid = state["grid"]
    best_value, best_action = float("-inf"), state.get("moves", ["left"])[0] if state.get("moves") else "left"
    for action in ("up", "down", "left", "right"):
        new, points, changed = move_grid(grid, action)
        if not changed:
            continue
        value = points * 0.1 + _expectimax(new, depth - 1, False)
        if value > best_value:
            best_value, best_action = value, action
    empties = sum(1 for row in grid for v in row if v == 0)
    return best_action, f"expectimax says {best_action} (value {best_value:.0f}, {empties} empty)"


# --------------------------------------------------------------------- catch
def catch_action(state: dict[str, Any]) -> tuple[str, str]:
    """The bundled example game: slide the basket under the ball."""
    basket = state["basket"]
    ball = state["ball"][0]
    if ball < basket:
        return "left", f"ball in column {ball}, basket at {basket} → left"
    if ball > basket:
        return "right", f"ball in column {ball}, basket at {basket} → right"
    return "stay", "basket is aligned — wait for the catch"


# --------------------------------------------------------------------- brain
class HeuristicBrain(Brain):
    """Depth-limited search: BFS/flood-fill for snake, expectimax for 2048."""

    id = "heuristic"
    title = "Heuristic bot"
    model = "builtin"

    def __init__(self, name: str = "") -> None:
        self._name = name

    def _think(self, obs: Observation) -> Decision:
        t0 = time.perf_counter()
        if obs.game == "snake":
            action, reason = snake_action(obs.state)
        elif obs.game == "2048":
            action, reason = game2048_action(obs.state)
        elif obs.game == "catch":
            action, reason = catch_action(obs.state)
        else:  # unknown game → stay legal
            action, reason = obs.keys[0] if obs.keys else "", "no heuristic for this game"
        return Decision(
            action=action,
            thought=reason,
            latency=time.perf_counter() - t0,
            model="heuristic",
            source="heuristic",
        )

    async def act(self, obs: Observation) -> Decision:
        return await asyncio.to_thread(self._think, obs)
