"""Game plugins: rules, determinism, rendering."""
from __future__ import annotations

from deepdive.games import list_games, make_game, register, Game
from deepdive.games.game2048 import move_grid, slide
from deepdive.games.snake import Snake


def test_registry_has_two_games():
    ids = {g["id"] for g in list_games()}
    assert {"snake", "2048"} <= ids
    assert make_game("2048").id == "2048"


def test_snake_reset_render_and_text():
    g = Snake(seed=1)
    obs = g.observe()
    assert obs.frame.size[0] > 400 and obs.frame.size[1] > 400
    assert obs.state["length"] == 3
    assert "SNAKE" in obs.text and "F" in obs.text
    assert obs.keys == ("up", "down", "left", "right")
    assert obs.jpeg()[:2] == b"\xff\xd8"  # JPEG magic


def test_snake_eats_food():
    g = Snake(seed=0)
    hx, hy = g.body[-1]
    g.food = (hx + 1, hy)
    g.apply("right")
    assert g.score == 1
    assert len(g.body) == 4


def test_snake_cannot_reverse():
    g = Snake(seed=0)
    assert g.direction == "right"
    g.apply("left")  # ignored, keeps right
    assert not g.done
    assert g.direction == "right"


def test_snake_dies_on_wall():
    g = Snake(seed=0)
    for _ in range(30):
        g.apply("right")
    assert g.done
    assert g.score == 0


def test_snake_wasd_alias():
    g = Snake(seed=0)
    g.apply("d")
    assert g.direction == "right"
    g.apply("w")
    assert g.direction == "up"


def test_snake_deterministic():
    a, b = Snake(seed=7), Snake(seed=7)
    for _ in range(15):
        a.apply("down")
        b.apply("down")
    assert a.state() == b.state()
    assert b.observe().frame.tobytes() == a.observe().frame.tobytes()


def test_slide_merges_once():
    assert slide([2, 2, 2, 2]) == ([4, 4, 0, 0], 8)
    assert slide([4, 4, 8, 0]) == ([8, 8, 0, 0], 8)
    assert slide([2, 0, 2, 2]) == ([4, 2, 0, 0], 4)
    assert slide([0, 0, 0, 0]) == ([0, 0, 0, 0], 0)


def test_move_grid_directions():
    grid = [
        [2, 2, 0, 0],
        [0, 0, 0, 0],
        [0, 0, 0, 0],
        [0, 0, 0, 0],
    ]
    left, pts, changed = move_grid(grid, "left")
    assert changed and pts == 4 and left[0][0] == 4
    right, pts, changed = move_grid(grid, "right")
    assert changed and right[0][3] == 4
    down, pts, changed = move_grid(grid, "down")
    assert changed and pts == 0 and down[3][0] == 2
    up, pts, changed = move_grid(grid, "up")
    assert not changed and pts == 0


def test_2048_reset_and_legal_moves():
    g = make_game("2048", seed=3)
    obs = g.observe()
    tiles = [v for row in obs.state["grid"] for v in row if v]
    assert len(tiles) == 2
    assert obs.state["moves"]
    assert obs.frame.size[0] > 300
    assert "2048" in obs.text
    g.apply(obs.state["moves"][0])
    assert g.step_count == 1


def test_normalize_maps_model_output():
    g = make_game("snake")
    assert g.normalize("UP") == "up"
    assert g.normalize("arrowup") == "up"
    assert g.normalize("w") == "up"
    assert g.normalize("nonsense") in g.keys


def test_custom_game_plugin_can_register():
    @register
    class Tiny(Game):
        id = "tiny"
        title = "Tiny"
        keys = ("n",)
        prompt = "press n"
        default_action = "n"

        def reset(self):
            self.n = 0

        def apply(self, action):
            self.n += 1
            self.step_count += 1
            self.score = self.n

        def state(self):
            return {"n": self.n}

        def text(self):
            return f"n={self.n}"

        def render(self):
            from PIL import Image

            return Image.new("RGB", (120, 60), (0, 0, 0))

    g = make_game("tiny")
    g.reset()
    g.apply("n")
    assert g.observe().score == 1
