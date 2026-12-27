"""Vision-LLM brain: one frame in, one action out.

Works with any OpenAI-compatible ``/v1/chat/completions`` endpoint that accepts
``image_url`` data URLs: OpenAI, OpenRouter, vLLM, LM Studio, Ollama, and the
DeepSeek Harness (DSH) allowance that ``deepdive.llm.resolve_llm`` picks up.
"""
from __future__ import annotations

import base64
import io
import json
import re
import time
from typing import Any

from ..games.base import Observation
from ..llm import LlmConfig
from .base import Brain, Decision

ALIASES = {
    "w": "up", "s": "down", "a": "left", "d": "right",
    "north": "up", "south": "down", "west": "left", "east": "right",
    "arrowup": "up", "arrowdown": "down", "arrowleft": "left", "arrowright": "right",
    "↑": "up", "↓": "down", "←": "left", "→": "right",
}
SYSTEM_HEADER = (
    "You are DeepDive, an agent that plays a game from live frames. "
    "You see exactly one frame per step and must pick exactly one action."
)


def text_of(content: Any) -> str:
    """Normalise the many shapes of ``message.content``."""
    if content is None:
        return ""
    if isinstance(content, str):
        return content
    if isinstance(content, list):
        parts = []
        for item in content:
            if isinstance(item, dict) and item.get("type") in ("text", "output_text"):
                parts.append(str(item.get("text", "")))
        return "\n".join(parts)
    return str(content)


def extract_action(text: str, keys: tuple[str, ...], aliases: dict[str, str] | None = None) -> str | None:
    """Pull one action out of free-form model output (JSON first, then keywords)."""
    if not text:
        return None
    for match in re.finditer(r"\{[^{}]*\}", text):
        try:
            obj = json.loads(match.group(0))
        except Exception:
            continue
        if isinstance(obj, dict):
            for field in ("action", "move", "key", "cmd"):
                value = obj.get(field)
                if isinstance(value, str) and value.strip().lower() in keys:
                    return value.strip().lower()
    low = text.lower()
    hits = []
    for key in keys:
        found = re.search(rf"(?<![a-z]){re.escape(key)}(?![a-z])", low)
        if found:
            hits.append((found.start(), key))
    if hits:
        return sorted(hits)[0][1]
    for alias, key in (aliases or ALIASES).items():
        if key in keys and re.search(rf"(?<![a-z]){re.escape(alias)}(?![a-z])", low):
            return key
    return None


class VlmBrain(Brain):
    """OpenAI-compatible chat-completions brain (image or text modality)."""

    def __init__(
        self,
        config: LlmConfig,
        *,
        modality: str = "image",
        history: int = 6,
        temperature: float = 0.0,
        max_tokens: int = 96,
        timeout: float = 120.0,
        reasoning_effort: str = "",
        image_width: int = 512,
        extra_body: dict[str, Any] | None = None,
    ) -> None:
        import httpx  # imported lazily so `deepdive demo` needs no HTTP stack

        self.config = config
        self.id = "vlm" if modality == "image" else "text"
        self.title = "Vision LLM" if modality == "image" else "Text LLM"
        self.model = config.model
        self.modality = modality
        self.history_len = history
        self.temperature = temperature
        self.max_tokens = max_tokens
        self.image_width = image_width
        self.reasoning_effort = reasoning_effort
        self.extra_body = extra_body or {}
        self._notes: list[str] = []
        self.last_response = ""
        self._client = httpx.AsyncClient(
            base_url=config.base_url,
            timeout=timeout,
            headers={
                "Authorization": f"Bearer {config.api_key or 'local'}",
                "Content-Type": "application/json",
                "User-Agent": "deepdive/0.1",
                **config.headers,
            },
        )

    # ------------------------------------------------------------------ prompt
    def _messages(self, obs: Observation) -> list[dict[str, Any]]:
        system = f"{SYSTEM_HEADER}\n\n{obs.prompt}\n\n" \
                 "Reply with ONE JSON object and nothing else: " \
                 '{"action": "...", "thought": "<12 words max>"}.'
        lines = [f"step {obs.step} | score {obs.score} | keys: {', '.join(obs.keys)}",
                 obs.text]
        if self._notes:
            lines.append("recent history:\n" + "\n".join(self._notes[-self.history_len:]))
        text = "\n\n".join(lines)

        if self.modality == "image":
            jpeg = self._frame_jpeg(obs)
            content: Any = [
                {"type": "text", "text": text},
                {"type": "image_url", "image_url": {"url": "data:image/jpeg;base64," + jpeg}},
            ]
        else:
            content = text
        return [
            {"role": "system", "content": system},
            {"role": "user", "content": content},
        ]

    def _frame_jpeg(self, obs: Observation) -> str:
        img = obs.frame.convert("RGB")
        if img.width > self.image_width:
            ratio = self.image_width / img.width
            img = img.resize((self.image_width, max(1, int(img.height * ratio))))
        buf = io.BytesIO()
        img.save(buf, format="JPEG", quality=80)
        return base64.b64encode(buf.getvalue()).decode("ascii")

    # ------------------------------------------------------------------- think
    async def act(self, obs: Observation) -> Decision:
        t0 = time.perf_counter()
        payload: dict[str, Any] = {
            "model": self.config.model,
            "messages": self._messages(obs),
            "temperature": self.temperature,
            "max_tokens": self.max_tokens,
            "stream": False,
        }
        if self.reasoning_effort:
            payload["reasoning_effort"] = self.reasoning_effort
        if self.extra_body:
            payload.update(self.extra_body)

        try:
            response = await self._client.post("/chat/completions", json=payload)
            response.raise_for_status()
            data = response.json()
        except Exception as exc:  # never kill the session over one bad call
            note = self._remember(f"[call failed] {type(exc).__name__}: {str(exc)[:140]}")
            return Decision(
                action=self._fallback(obs),
                thought=note,
                latency=time.perf_counter() - t0,
                model=self.config.model,
                source="vlm:error",
            )

        choice = (data.get("choices") or [{}])[0]
        message = choice.get("message") or {}
        text = text_of(message.get("content")) or text_of(message.get("reasoning_content"))
        self.last_response = text
        action = extract_action(text, obs.keys) or (obs.keys[0] if obs.keys else "")
        thought = self._thought(text)
        self._notes.append(f"step {obs.step}: pressed {action} (score {obs.score})")

        usage = data.get("usage") or {}
        compact = {
            "prompt_tokens": usage.get("prompt_tokens"),
            "completion_tokens": usage.get("completion_tokens"),
        }
        return Decision(
            action=action,
            thought=thought,
            latency=time.perf_counter() - t0,
            usage=compact,
            model=data.get("model") or self.config.model,
            source="vlm",
        )

    def _remember(self, note: str) -> str:
        self._notes.append(note)
        return note

    @staticmethod
    def _thought(text: str) -> str:
        if not text:
            return ""
        for match in re.finditer(r"\{[^{}]*\}", text):
            try:
                obj = json.loads(match.group(0))
            except Exception:
                continue
            if isinstance(obj, dict) and obj.get("thought"):
                return str(obj["thought"]).strip()[:200]
        return " ".join(text.split())[:200]

    @staticmethod
    def _fallback(obs: Observation) -> str:
        return obs.keys[0] if obs.keys else ""

    async def aclose(self) -> None:
        await self._client.aclose()
