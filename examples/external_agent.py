"""Bring your own agent.

    deepdive play snake --brain external --port 8000
    python examples/external_agent.py

The agent polls /api/state and posts one action per step. Replace ``choose``
with anything: a search, a scripted policy, another model.
"""
from __future__ import annotations

import json
import time
import urllib.request

BASE = "http://127.0.0.1:8000"
DIRS = {"up": (0, -1), "down": (0, 1), "left": (-1, 0), "right": (1, 0)}
OPPOSITE = {"up": "down", "down": "up", "left": "right", "right": "left"}


def get(path: str) -> dict:
    with urllib.request.urlopen(BASE + path, timeout=5) as r:
        return json.loads(r.read())


def post(path: str, payload: dict) -> dict:
    req = urllib.request.Request(
        BASE + path,
        data=json.dumps(payload).encode(),
        headers={"content-type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=5) as r:
        return json.loads(r.read())


def choose(state: dict) -> str:
    """Greedy: move toward the food, never reverse, avoid walls."""
    board = state["state"]
    head = tuple(board["head"])
    food = tuple(board["food"]) if board["food"] else head
    current = board["direction"]
    body = {tuple(p) for p in board["snake"][:-1]}
    cols, rows = board["cols"], board["rows"]

    best, best_dist = current, 10**9
    for action, (dx, dy) in DIRS.items():
        if action == OPPOSITE[current]:
            continue
        nx, ny = head[0] + dx, head[1] + dy
        if not (0 <= nx < cols and 0 <= ny < rows) or (nx, ny) in body:
            continue
        dist = abs(nx - food[0]) + abs(ny - food[1])
        if dist < best_dist:
            best, best_dist = action, dist
    return best


def main() -> None:
    time.sleep(1.0)  # let the studio boot
    while True:
        state = get("/api/state")
        if state.get("done"):
            print("game over, score", state.get("score"))
            return
        action = choose(state)
        print(f"step {state['step']:>4}  score {state['score']:>3}  -> {action}")
        post("/api/act", {"action": action, "thought": "greedy toward food"})
        time.sleep(0.05)


if __name__ == "__main__":
    main()
