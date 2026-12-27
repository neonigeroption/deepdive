"""Resolve an OpenAI-compatible chat endpoint — including the DSH allowance.

Resolution order (first hit wins):

1. explicit arguments
2. ``DEEPDIVE_API_BASE`` / ``DEEPDIVE_API_KEY`` / ``DEEPDIVE_MODEL``
3. ``OPENAI_BASE_URL`` / ``OPENAI_API_KEY``
4. DeepSeek Harness (DSH) — ``$DSH_HOME/.credentials.yaml`` holds
   ``refs.OPENCODE_GO_API_KEY`` and the active profile's ``cordis.patch.yml``
   holds the matching ``baseURL``.  This is how ``deepdive`` spends the same
   allowance DSH itself uses, without any extra key.
5. local Ollama at ``http://127.0.0.1:11434/v1`` when it answers.

Nothing here ever prints a key: ``LlmConfig.describe()`` is masked.
"""
from __future__ import annotations

import os
import re
from dataclasses import dataclass, field
from pathlib import Path

DEFAULT_DSH_PROVIDER = "opencode-go"
DEFAULT_DSH_MODEL = "gemini-4-argon"
OLLAMA_BASE = "http://127.0.0.1:11434/v1"


@dataclass
class LlmConfig:
    base_url: str
    api_key: str = ""
    model: str = ""
    headers: dict[str, str] = field(default_factory=dict)
    source: str = "env"

    def describe(self) -> dict[str, str]:
        masked = ""
        if self.api_key:
            masked = self.api_key[:6] + "…" + f"({len(self.api_key)} chars)"
        return {
            "source": self.source,
            "base_url": self.base_url,
            "model": self.model,
            "api_key": masked or "(none)",
        }


# ----------------------------------------------------------------- DSH probe
def dsh_home() -> Path:
    env = os.environ.get("DSH_HOME")
    return Path(env) if env else Path.home() / ".dsh"


def _read_refs(path: Path) -> dict[str, str]:
    """Read the flat ``refs:`` mapping of a credentials file (no YAML dependency)."""
    try:
        text = path.read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return {}
    refs: dict[str, str] = {}
    inside = False
    for line in text.splitlines():
        if re.match(r"^refs:\s*$", line):
            inside = True
            continue
        if inside:
            if not line.strip():
                continue
            if not line.startswith((" ", "\t")):
                break
            m = re.match(r"^\s+([A-Za-z0-9_]+):\s*(.+?)\s*$", line)
            if m:
                refs[m.group(1)] = m.group(2).strip("'\"")
    return refs


def _block(text: str, key: str) -> str:
    """Return the indented YAML block that belongs to ``key:``."""
    lines = text.splitlines()
    for i, line in enumerate(lines):
        if line.strip() == f"{key}:":
            base = len(line) - len(line.lstrip())
            out: list[str] = []
            for nxt in lines[i + 1:]:
                if not nxt.strip():
                    continue
                if len(nxt) - len(nxt.lstrip()) <= base:
                    break
                out.append(nxt)
            return "\n".join(out)
    return ""


def dsh_provider(provider: str = DEFAULT_DSH_PROVIDER) -> dict[str, object] | None:
    """Read baseURL / headers / vision models for one DSH provider."""
    profiles = dsh_home() / "profiles"
    if not profiles.is_dir():
        return None
    for patch in sorted(profiles.glob("*/cordis.patch.yml")):
        text = patch.read_text(encoding="utf-8", errors="ignore")
        block = _block(text, provider)
        if not block:
            continue
        base = re.search(r"^\s*baseURL:\s*(\S+)", block, re.M)
        if not base:
            continue
        headers: dict[str, str] = {}
        session = re.search(r"x-opencode-session:\s*(\S+)", block)
        if session:
            headers["x-opencode-session"] = session.group(1)
        models: list[str] = []
        vision: list[str] = []
        models_block = _block(block, "models")
        for chunk in re.split(r"^\s*-\s+id:\s*", models_block, flags=re.M)[1:]:
            mid = chunk.splitlines()[0].strip()
            models.append(mid)
            if re.search(r"^\s*-\s*image\s*$", chunk, re.M):
                vision.append(mid)
        return {
            "base_url": base.group(1),
            "headers": headers,
            "models": models,
            "vision_models": vision,
            "profile": str(patch),
        }
    return None


def dsh_config(model: str = "", provider_name: str = DEFAULT_DSH_PROVIDER) -> LlmConfig | None:
    """Use the DSH allowance: the provider's api key ref + its baseURL."""
    refs = _read_refs(dsh_home() / ".credentials.yaml")
    key_name = provider_name.upper().replace("-", "_") + "_API_KEY"
    key = refs.get(key_name, "")
    provider = dsh_provider(provider_name) or {}
    base = str(provider.get("base_url") or "")
    if not key or not base:
        return None
    vision = list(provider.get("vision_models") or [])
    chosen = model or (DEFAULT_DSH_MODEL if not vision or DEFAULT_DSH_MODEL in vision else vision[0])
    return LlmConfig(
        base_url=base,
        api_key=key,
        model=chosen,
        headers=dict(provider.get("headers") or {}),
        source="dsh",
    )


# ----------------------------------------------------------------- resolution
def resolve_llm(
    model: str | None = None,
    base_url: str | None = None,
    api_key: str | None = None,
    provider: str = DEFAULT_DSH_PROVIDER,
) -> LlmConfig:
    env = os.environ
    base = base_url or env.get("DEEPDIVE_API_BASE") or env.get("OPENAI_BASE_URL")
    key = api_key or env.get("DEEPDIVE_API_KEY") or env.get("OPENAI_API_KEY")
    mdl = model or env.get("DEEPDIVE_MODEL")

    if base and key:
        return LlmConfig(base_url=base.rstrip("/"), api_key=key, model=mdl or DEFAULT_DSH_MODEL,
                         source="env")

    dsh = dsh_config(mdl or "", provider)
    if dsh:
        return dsh

    if base:  # a keyless local endpoint (Ollama, vLLM, LM Studio)
        return LlmConfig(base_url=base.rstrip("/"), api_key=key or "local", model=mdl or "", source="env")

    if _ollama_alive():
        return LlmConfig(base_url=OLLAMA_BASE, api_key="ollama", model=mdl or "", source="ollama")

    raise RuntimeError(
        "no vision endpoint configured. Set DEEPDIVE_API_BASE + DEEPDIVE_API_KEY + DEEPDIVE_MODEL, "
        "log into DSH so ~/.dsh/.credentials.yaml has refs.OPENCODE_GO_API_KEY, "
        "or run a local OpenAI-compatible server."
    )


def _ollama_alive() -> bool:
    import urllib.request

    try:
        with urllib.request.urlopen(OLLAMA_BASE + "/models", timeout=1.5) as r:
            return r.status == 200
    except Exception:
        return False
