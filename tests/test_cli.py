"""CLI: parser, plugin loading, doctor and list."""
from __future__ import annotations

from pathlib import Path

from deepdive import cli
from deepdive.games import REGISTRY

ROOT = Path(__file__).resolve().parent.parent


def test_parser_defaults():
    args = cli.build_parser().parse_args(["play"])
    assert args.game == "snake"
    assert args.brain == "heuristic"
    assert args.port == 8000
    assert args.loop is False


def test_repeat_is_an_alias_for_loop():
    args = cli.build_parser().parse_args(["play", "--repeat"])
    assert args.loop is True


def test_plugin_loading_registers_the_catch_game(capsys):
    cli.main(["list", "--plugin", str(ROOT / "examples" / "catch_game.py")])
    out = capsys.readouterr().out
    assert "catch" in out
    assert "catch" in REGISTRY


def test_plugin_loading_missing_file_exits():
    try:
        cli._load_plugins("definitely-not-here.py")
        raise AssertionError("expected SystemExit")
    except SystemExit as exc:
        assert "not found" in str(exc)


def test_list_mentions_games_and_brains(capsys):
    assert cli.main(["list"]) == 0
    out = capsys.readouterr().out
    for word in ("snake", "2048", "heuristic", "vlm", "external"):
        assert word in out


def test_doctor_runs(capsys):
    assert cli.main(["doctor"]) == 0
    out = capsys.readouterr().out
    assert "deepdive" in out
    # the key must never be printed in clear
    assert "OPENCODE_GO_API_KEY" in out or "not configured" in out
