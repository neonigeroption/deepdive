"""Snake — the reference game plugin (24x24 grid, absolute directions)."""
from __future__ import annotations

import random
from typing import Any

from PIL import Image, ImageDraw, ImageFont

from .base import Game

DIRECTIONS: dict[str, tuple[int, int]] = {
    "up": (0, -1),
    "down": (0, 1),
    "left": (-1, 0),
    "right": (1, 0),
}
OPPOSITE = {"up": "down", "down": "up", "left": "right", "right": "left"}
WASD = {"w": "up", "s": "down", "a": "left", "d": "right"}

BG = (11, 15, 22)
GRID = (19, 27, 38)
TEXT = (201, 209, 217)
ACCENT = (126, 231, 135)
BODY_A = (35, 130, 66)
BODY_B = (63, 214, 106)
HEAD = (142, 246, 148)
FOOD = (255, 92, 92)


def _font(size: int) -> ImageFont.ImageFont:
    try:
        return ImageFont.load_default(size=size)
    except TypeError:  # Pillow < 10.1
        return ImageFont.load_default()


class Snake(Game):
    id = "snake"
    title = "Snake"
    summary = "24x24 snake. Eat the red fruit, never hit a wall or yourself. One step per action."
    keys = ("up", "down", "left", "right")
    default_action = "right"
    prompt = (
        "You are playing Snake on a 24x24 grid, rendered as an image.\n"
        "The lime head moves one cell per action. The red fruit is the food.\n"
        "Actions: 'up', 'down', 'left', 'right'. You may not reverse into your own neck.\n"
        "Eat as much fruit as possible; dying ends the game.\n"
        "Answer with JSON: {\"action\": \"<one of up|down|left|right>\", \"thought\": \"<8 words max>\"}."
    )

    def __init__(self, seed: int = 0, cols: int = 24, rows: int = 24, cell: int = 20) -> None:
        self.cols, self.rows = cols, rows
        self.cell = cell
        self.pad = 6
        self.header = 34
        self._font = _font(13)
        self._label = _font(15)
        self.body: list[tuple[int, int]] = []
        self.food: tuple[int, int] | None = None
        self.direction = "right"
        super().__init__(seed)
        self.reset()

    # -- state --------------------------------------------------------------
    def reset(self) -> None:
        self.rng = random.Random(self.seed)
        cx, cy = self.cols // 2, self.rows // 2
        self.body = [(cx - 2, cy), (cx - 1, cy), (cx, cy)]  # tail → head
        self.direction = "right"
        self.step_count = 0
        self.score = 0
        self.done = False
        self.food = self._spawn_food()

    def _free_cells(self) -> list[tuple[int, int]]:
        taken = set(self.body)
        return [
            (x, y)
            for y in range(self.rows)
            for x in range(self.cols)
            if (x, y) not in taken
        ]

    def _spawn_food(self) -> tuple[int, int] | None:
        free = self._free_cells()
        if not free:
            return None
        return self.rng.choice(free)

    def apply(self, action: str) -> None:
        if self.done:
            return
        key = self.normalize(action)
        if key == OPPOSITE.get(self.direction):
            key = self.direction  # never reverse into the neck
        self.direction = key
        dx, dy = DIRECTIONS[key]
        hx, hy = self.body[-1]
        nx, ny = hx + dx, hy + dy
        self.step_count += 1
        grows = (nx, ny) == self.food
        # the tail cell frees up on the same tick unless the snake grows
        occupied = set(self.body if grows else self.body[1:])
        inside = 0 <= nx < self.cols and 0 <= ny < self.rows
        if not inside or (nx, ny) in occupied:
            self.done = True
            return
        self.body = (self.body if grows else self.body[1:]) + [(nx, ny)]
        if grows:
            self.score += 1
            self.food = self._spawn_food()
            if self.food is None:  # filled the board — that is a win
                self.done = True

    def state(self) -> dict[str, Any]:
        return {
            "cols": self.cols,
            "rows": self.rows,
            "snake": [list(p) for p in self.body],
            "head": list(self.body[-1]),
            "food": list(self.food) if self.food else None,
            "direction": self.direction,
            "length": len(self.body),
        }

    def text(self) -> str:
        hx, hy = self.body[-1]
        fx, fy = self.food if self.food else (-1, -1)
        rows = []
        occupied = {p: "S" for p in self.body}
        occupied[self.body[-1]] = "H"
        if self.food:
            occupied[self.food] = "F"
        for y in range(self.rows):
            rows.append("".join(occupied.get((x, y), ".") for x in range(self.cols)))
        return (
            f"SNAKE {self.cols}x{self.rows} score={self.score} length={len(self.body)} "
            f"step={self.step_count} head=({hx},{hy}) moving={self.direction} food=({fx},{fy})\n"
            "board (H=head, S=body, F=food):\n" + "\n".join(rows)
        )

    def aliases(self) -> dict[str, str]:
        return dict(WASD)

    # -- drawing ------------------------------------------------------------
    def render(self) -> Image.Image:
        c, pad = self.cell, self.pad
        board_w, board_h = self.cols * c, self.rows * c
        w, h = board_w + pad * 2, board_h + self.header + pad
        img = Image.new("RGB", (w, h), BG)
        d = ImageDraw.Draw(img)

        d.rectangle([0, 0, w, self.header], fill=(15, 22, 32))
        d.text((pad + 2, 9), "SNAKE", font=self._label, fill=ACCENT)
        right = f"score {self.score}   len {len(self.body)}   step {self.step_count}"
        tw = d.textlength(right, font=self._font)
        d.text((w - pad - 2 - tw, 10), right, font=self._font, fill=TEXT)

        ox, oy = pad, self.header
        for gx in range(self.cols + 1):
            d.line([(ox + gx * c, oy), (ox + gx * c, oy + board_h)], fill=GRID)
        for gy in range(self.rows + 1):
            d.line([(ox, oy + gy * c), (ox + board_w, oy + gy * c)], fill=GRID)

        if self.food:
            fx, fy = self.food
            x0, y0 = ox + fx * c, oy + fy * c
            d.ellipse([x0 + 3, y0 + 3, x0 + c - 3, y0 + c - 3], fill=FOOD)
            d.ellipse([x0 + 6, y0 + 5, x0 + 9, y0 + 8], fill=(255, 180, 180))

        n = max(1, len(self.body) - 1)
        for i, (x, y) in enumerate(self.body):
            t = i / n
            colour = tuple(int(BODY_A[k] + (BODY_B[k] - BODY_A[k]) * t) for k in range(3))
            x0, y0 = ox + x * c, oy + y * c
            d.rounded_rectangle([x0 + 2, y0 + 2, x0 + c - 2, y0 + c - 2], radius=5, fill=colour)

        hx, hy = self.body[-1]
        x0, y0 = ox + hx * c, oy + hy * c
        d.rounded_rectangle([x0 + 1, y0 + 1, x0 + c - 1, y0 + c - 1], radius=6, fill=HEAD)
        dx, dy = DIRECTIONS[self.direction]
        for side in (-1, 1):
            ex = x0 + c / 2 + dx * 4 + (0 if dx else side * 4)
            ey = y0 + c / 2 + dy * 4 + (side * 4 if dx else 0)
            d.ellipse([ex - 1.6, ey - 1.6, ex + 1.6, ey + 1.6], fill=(10, 30, 16))

        d.rectangle([0, 0, w - 1, h - 1], outline=(30, 42, 58))
        return img
