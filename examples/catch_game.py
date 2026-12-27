"""A tiny custom game plugin: catch the falling balls.

Run it with::

    python examples/catch_game.py                                  # self-test
    deepdive demo catch --plugin examples/catch_game.py            # offline recording
    deepdive play catch --plugin examples/catch_game.py --brain vlm

To make it a built-in instead, drop the class into ``deepdive/games/catch.py`` and
add ``from .catch import Catch`` to ``deepdive/games/__init__.py``.
"""
from __future__ import annotations

import random

from PIL import Image, ImageDraw

from deepdive.games import Game, register

COLS, ROWS = 7, 10
CELL = 40


@register
class Catch(Game):
    id = "catch"
    title = "Catch"
    summary = "A ball falls down one of 7 columns. Move the basket under it and catch it."
    keys = ("left", "right", "stay")
    default_action = "stay"
    prompt = (
        "You are playing Catch on a 7x10 grid, rendered as an image.\n"
        "The yellow ball falls one row every action; the cyan basket is on the bottom row.\n"
        "Actions: 'left', 'right', 'stay'. Catching the ball scores 1; a miss ends the game.\n"
        'Answer with JSON: {"action": "<left|right|stay>", "thought": "<8 words max>"}.'
    )

    def __init__(self, seed: int = 0) -> None:
        self.basket = COLS // 2
        self.ball_x = 0
        self.ball_y = 0
        super().__init__(seed)
        self.reset()

    def reset(self) -> None:
        self.rng = random.Random(self.seed)
        self.basket = COLS // 2
        self.ball_x = self.rng.randrange(COLS)
        self.ball_y = 0
        self.step_count = 0
        self.score = 0
        self.done = False

    def apply(self, action: str) -> None:
        if self.done:
            return
        key = self.normalize(action)
        self.step_count += 1
        if key == "left":
            self.basket = max(0, self.basket - 1)
        elif key == "right":
            self.basket = min(COLS - 1, self.basket + 1)
        self.ball_y += 1
        if self.ball_y >= ROWS - 1:
            if self.ball_x == self.basket:
                self.score += 1
                self.ball_y = 0
                self.ball_x = self.rng.randrange(COLS)
            else:
                self.done = True

    def state(self) -> dict:
        return {"basket": self.basket, "ball": [self.ball_x, self.ball_y], "cols": COLS, "rows": ROWS}

    def text(self) -> str:
        return f"CATCH {COLS}x{ROWS} score={self.score} basket={self.basket} ball=({self.ball_x},{self.ball_y})"

    def render(self) -> Image.Image:
        img = Image.new("RGB", (COLS * CELL, ROWS * CELL), (11, 15, 22))
        d = ImageDraw.Draw(img)
        bx = self.ball_x * CELL + CELL // 2
        by = self.ball_y * CELL + CELL // 2
        d.ellipse([bx - 12, by - 12, bx + 12, by + 12], fill=(242, 190, 84))
        x0 = self.basket * CELL + 4
        y0 = (ROWS - 1) * CELL + 18
        d.rounded_rectangle([x0, y0, x0 + CELL - 8, y0 + 14], radius=5, fill=(61, 220, 132))
        return img


if __name__ == "__main__":  # self-test
    g = Catch(seed=1)
    while not g.done and g.step_count < 60:
        ball = g.ball_x
        g.apply("left" if ball < g.basket else "right" if ball > g.basket else "stay")
    print("score", g.score, "steps", g.step_count, "frame", g.render().size)
