"""2048 — a second reference plugin, to show the game API is not snake-shaped."""
from __future__ import annotations

import random
from typing import Any

from PIL import Image, ImageDraw, ImageFont

from .base import Game

SIZE = 4
BG = (14, 18, 26)
BOARD = (28, 36, 50)
TEXT = (201, 209, 217)
ACCENT = (242, 190, 84)
TILE_COLOURS = {
    0: (26, 33, 45),
    2: (58, 74, 96),
    4: (74, 96, 124),
    8: (242, 148, 76),
    16: (236, 118, 66),
    32: (230, 90, 78),
    64: (214, 62, 62),
    128: (236, 200, 84),
    256: (240, 186, 60),
    512: (242, 172, 44),
    1024: (244, 158, 30),
    2048: (246, 144, 16),
}


def _font(size: int) -> ImageFont.ImageFont:
    try:
        return ImageFont.load_default(size=size)
    except TypeError:
        return ImageFont.load_default()


def slide(row: list[int]) -> tuple[list[int], int]:
    """Collapse one line to the left. Returns (new row, points gained)."""
    tiles = [v for v in row if v]
    out: list[int] = []
    gained = 0
    i = 0
    while i < len(tiles):
        if i + 1 < len(tiles) and tiles[i] == tiles[i + 1]:
            merged = tiles[i] * 2
            gained += merged
            out.append(merged)
            i += 2
        else:
            out.append(tiles[i])
            i += 1
    out += [0] * (SIZE - len(out))
    return out, gained


def _transpose(g: list[list[int]]) -> list[list[int]]:
    return [list(col) for col in zip(*g)]


def move_grid(grid: list[list[int]], direction: str) -> tuple[list[list[int]], int, bool]:
    """Apply one move. Returns (new grid, points, changed)."""
    g = [row[:] for row in grid]
    if direction == "left":
        rows = [slide(r) for r in g]
        new = [r for r, _ in rows]
        pts = sum(p for _, p in rows)
    elif direction == "right":
        rows = [slide(list(reversed(r))) for r in g]
        new = [list(reversed(r)) for r, _ in rows]
        pts = sum(p for _, p in rows)
    elif direction == "up":
        cols = [slide([g[r][c] for r in range(SIZE)]) for c in range(SIZE)]
        new = _transpose([c for c, _ in cols])
        pts = sum(p for _, p in cols)
    elif direction == "down":
        cols = [slide([g[SIZE - 1 - r][c] for r in range(SIZE)]) for c in range(SIZE)]
        new = _transpose([list(reversed(c)) for c, _ in cols])
        pts = sum(p for _, p in cols)
    else:
        return g, 0, False
    return new, pts, new != grid


class Game2048(Game):
    id = "2048"
    title = "2048"
    summary = "4x4 2048. Merge equal tiles; the board is full when it is full. One slide per action."
    keys = ("up", "down", "left", "right")
    default_action = "left"
    prompt = (
        "You are playing 2048 on a 4x4 board, rendered as an image.\n"
        "Each action slides every tile in one direction; equal tiles merge and add to the score.\n"
        "Actions: 'up', 'down', 'left', 'right'. A slide that changes nothing does not spawn a tile.\n"
        "Keep the big tile in a corner and keep the board open.\n"
        "Answer with JSON: {\"action\": \"<one of up|down|left|right>\", \"thought\": \"<8 words max>\"}."
    )

    def __init__(self, seed: int = 0, cell: int = 96, gap: int = 10) -> None:
        self.cell, self.gap = cell, gap
        self.header = 34
        self._font = _font(13)
        self._label = _font(15)
        self._tiles_font = [_font(30), _font(26), _font(20)]
        self.grid: list[list[int]] = [[0] * SIZE for _ in range(SIZE)]
        super().__init__(seed)
        self.reset()

    # -- state --------------------------------------------------------------
    def reset(self) -> None:
        self.rng = random.Random(self.seed)
        self.grid = [[0] * SIZE for _ in range(SIZE)]
        self.step_count = 0
        self.score = 0
        self.done = False
        self._spawn()
        self._spawn()

    def _spawn(self) -> bool:
        empty = [(r, c) for r in range(SIZE) for c in range(SIZE) if not self.grid[r][c]]
        if not empty:
            return False
        r, c = self.rng.choice(empty)
        self.grid[r][c] = 4 if self.rng.random() < 0.1 else 2
        return True

    def apply(self, action: str) -> None:
        if self.done:
            return
        self.step_count += 1
        new, pts, changed = move_grid(self.grid, self.normalize(action))
        if changed:
            self.grid = new
            self.score += pts
            self._spawn()
        if not any(self._moves(self.grid)):
            self.done = True

    @staticmethod
    def _moves(grid: list[list[int]]) -> list[str]:
        return [d for d in ("up", "down", "left", "right") if move_grid(grid, d)[2]]

    def state(self) -> dict[str, Any]:
        return {
            "grid": [row[:] for row in self.grid],
            "score": self.score,
            "moves": self._moves(self.grid),
            "max": max(max(row) for row in self.grid),
        }

    def text(self) -> str:
        rows = "\n".join(" ".join(f"{v:>4}" if v else "   ." for v in row) for row in self.grid)
        return (
            f"2048 4x4 score={self.score} step={self.step_count} "
            f"legal={','.join(self._moves(self.grid)) or 'none'}\n{rows}"
        )

    # -- drawing ------------------------------------------------------------
    def render(self) -> Image.Image:
        c, gap = self.cell, self.gap
        pad = 14
        board = SIZE * c + (SIZE + 1) * gap
        w = board + pad * 2
        h = board + pad * 2 + self.header
        img = Image.new("RGB", (w, h), BG)
        d = ImageDraw.Draw(img)

        d.rectangle([0, 0, w, self.header], fill=(15, 22, 32))
        d.text((pad, 9), "2048", font=self._label, fill=ACCENT)
        right = f"score {self.score}   step {self.step_count}"
        tw = d.textlength(right, font=self._font)
        d.text((w - pad - tw, 10), right, font=self._font, fill=TEXT)

        x0 = pad
        y0 = self.header + pad
        d.rounded_rectangle([x0 - 4, y0 - 4, x0 + board + 4, y0 + board + 4], radius=12, fill=BOARD)
        for r in range(SIZE):
            for col in range(SIZE):
                value = self.grid[r][col]
                tx = x0 + gap + col * (c + gap)
                ty = y0 + gap + r * (c + gap)
                d.rounded_rectangle(
                    [tx, ty, tx + c, ty + c], radius=8, fill=TILE_COLOURS.get(value, (246, 128, 12))
                )
                if value:
                    font = self._tiles_font[0] if value < 100 else (
                        self._tiles_font[1] if value < 1000 else self._tiles_font[2]
                    )
                    label = str(value)
                    tw = d.textlength(label, font=font)
                    colour = (20, 24, 32) if value >= 128 else (235, 240, 248)
                    d.text((tx + (c - tw) / 2, ty + (c - 26) / 2), label, font=font, fill=colour)

        d.rectangle([0, 0, w - 1, h - 1], outline=(30, 42, 58))
        return img
