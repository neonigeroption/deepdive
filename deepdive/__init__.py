"""DeepDive — watch an AI play games, live.

A self-hosted, model-agnostic Skydive-style loop:

    game frame ──▶ brain (vision LLM / heuristic / external agent) ──▶ action ──▶ game

plus a spectator studio that streams every frame, decision and reasoning line to
any browser that opens the page.
"""
from __future__ import annotations

__version__ = "0.1.0"
__all__ = ["__version__"]
