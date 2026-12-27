"""Brains: action parsing, offline bots, and the LLM endpoint resolution."""
from __future__ import annotations

import asyncio
import os
from pathlib import Path

import pytest

from deepdive.brains import make_brain
from deepdive.brains.heuristic import game2048_action, snake_action
from deepdive.brains.vlm import extract_action, text_of
from deepdive.games import make_game
from deepdive.llm import dsh_config, dsh_provider, resolve_llm


# ------------------------------------------------------------------ parsing
def test_extract_action_from_json():
    assert extract_action('{"action": "up", "thought": "eat"}', ("up", "down")) == "up"
    assert extract_action('sure: {"move":"LEFT"}', ("up", "down", "left", "right")) == "left"


def test_extract_action_from_words_and_aliases():
    assert extract_action("I will go left now", ("up", "down", "left", "right")) == "left"
    assert extract_action("press w", ("up", "down", "left", "right")) == "up"
    assert extract_action("support", ("up", "down", "left", "right")) is None
    assert extract_action("", ("up",)) is None


def test_text_of_handles_list_content():
    assert text_of([{"type": "text", "text": "hi"}]) == "hi"
    assert text_of(None) == ""
    assert text_of("x") == "x"


# ------------------------------------------------------------------- snake
def test_snake_heuristic_avoids_suicide():
    g = make_game("snake", seed=2)
    for _ in range(20):
        if g.done:
            break
        action, reason = snake_action(g.observe().state)
        assert action in g.keys
        assert reason
        g.apply(action)


def test_snake_heuristic_eats_food_offline():
    g = make_game("snake", seed=3)
    for _ in range(400):
        if g.done:
            break
        action, _ = snake_action(g.observe().state)
        g.apply(action)
    assert g.score >= 3, f"only scored {g.score}"


def test_2048_heuristic_plays_legal_moves():
    g = make_game("2048", seed=1)
    for _ in range(30):
        if g.done:
            break
        obs = g.observe()
        action, _ = game2048_action(obs.state, depth=2)
        assert action in obs.keys
        g.apply(action)
    assert g.score > 0


def test_heuristic_brain_is_async():
    brain = make_brain("heuristic")
    obs = make_game("snake", seed=0).observe()
    decision = asyncio.run(brain.act(obs))
    assert decision.action in obs.keys
    assert decision.source == "heuristic"
    assert decision.latency >= 0


def test_unknown_brain_raises():
    with pytest.raises(KeyError):
        make_brain("gpt-from-mars")


# --------------------------------------------------------------- resolution
def test_dsh_resolution_when_available(monkeypatch):
    creds = Path.home() / ".dsh" / ".credentials.yaml"
    if not creds.exists() or not dsh_provider():
        pytest.skip("no DSH credentials on this machine")
    monkeypatch.delenv("DEEPDIVE_API_BASE", raising=False)
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    cfg = resolve_llm()
    assert cfg.api_key and "…" in cfg.describe()["api_key"]
    assert cfg.base_url.startswith("http")
    assert cfg.describe()["api_key"] != cfg.api_key


def test_env_resolution(monkeypatch):
    monkeypatch.setenv("DEEPDIVE_API_BASE", "http://127.0.0.1:9/v1")
    monkeypatch.setenv("DEEPDIVE_API_KEY", "sk-test")
    monkeypatch.setenv("DEEPDIVE_MODEL", "demo-vlm")
    cfg = resolve_llm()
    assert cfg.source == "env"
    assert cfg.base_url == "http://127.0.0.1:9/v1"
    assert cfg.model == "demo-vlm"
    assert cfg.api_key == "sk-test"


def test_dsh_provider_reads_vision_models():
    provider = dsh_provider()
    if not provider:
        pytest.skip("no DSH profile on this machine")
    assert provider["base_url"].startswith("http")
    assert isinstance(provider["vision_models"], list)
