"""`deepdive` — the command line.

    deepdive list
    deepdive play snake --brain vlm          # open the spectator studio
    deepdive demo snake --out demo.gif       # offline, no API key
    deepdive skydive snake                   # bridge to ChatGPT Skydive (optional)
    deepdive doctor                          # what will it spend?
"""
from __future__ import annotations

import argparse
import asyncio
import json
import sys
import threading
import time
import webbrowser
from pathlib import Path

from . import __version__

BRAINS = ("heuristic", "vlm", "text", "external")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="deepdive", description="Watch an AI play games — live.")
    p.add_argument("--version", action="version", version=f"deepdive {__version__}")
    sub = p.add_subparsers(dest="cmd", required=True)

    list_p = sub.add_parser("list", help="list games and brains")
    list_p.add_argument("--plugin", default=None, help="extra game plugin file(s) to include")

    def brain_args(sp: argparse.ArgumentParser) -> None:
        sp.add_argument("--brain", default="heuristic", choices=BRAINS,
                        help="who plays: heuristic | vlm (image) | text (state) | external (HTTP)")
        sp.add_argument("--model", default=None, help="model id (default: auto from DSH / env)")
        sp.add_argument("--base-url", default=None, help="OpenAI-compatible base URL, e.g. http://localhost:11434/v1")
        sp.add_argument("--api-key", default=None, help="API key (or read DEEPDIVE_API_KEY / DSH credentials)")
        sp.add_argument("--seed", type=int, default=0, help="game seed")
        sp.add_argument("--plugin", default=None,
                        help="extra game plugin file(s), comma separated: examples/catch_game.py")

    play = sub.add_parser("play", help="start the spectator studio in a browser")
    play.add_argument("game", nargs="?", default="snake")
    brain_args(play)
    play.add_argument("--steps", type=int, default=0, help="stop after N steps (0 = until game over)")
    play.add_argument("--tick", type=float, default=0.08, help="seconds between steps (heuristic)")
    play.add_argument("--host", default="127.0.0.1")
    play.add_argument("--port", type=int, default=8000)
    play.add_argument("--record", default=None, help="write the session to out.gif / out.mp4")
    play.add_argument("--no-open", action="store_true", help="do not open the browser")
    play.add_argument("--loop", "--repeat", dest="loop", action="store_true",
                      help="start a new round when the game ends")

    demo = sub.add_parser("demo", help="run headless and save a recording (works offline)")
    demo.add_argument("game", nargs="?", default="snake")
    brain_args(demo)
    demo.add_argument("--steps", type=int, default=200)
    demo.add_argument("--out", default="demo.gif")
    demo.add_argument("--width", type=int, default=440)
    demo.add_argument("--stride", type=int, default=2, help="keep every Nth frame (GIF size control)")

    sky = sub.add_parser("skydive", help="let ChatGPT Skydive play a DeepDive game (needs openai-skydive)")
    sky.add_argument("game", nargs="?", default="snake")
    sky.add_argument("--seed", type=int, default=0)
    sky.add_argument("--steps", type=int, default=200)
    sky.add_argument("--timeout", type=float, default=600.0)
    sky.add_argument("--fps", type=int, default=20)

    sub.add_parser("doctor", help="show the resolved model endpoint and what is installed")
    return p


# --------------------------------------------------------------------- list
def cmd_list(_: argparse.Namespace) -> int:
    from .brains import BRAIN_IDS
    from .games import list_games

    print("games:")
    for g in list_games():
        print(f"  {g['id']:<10} {g['title']:<10} keys={','.join(g['keys'])}")
        print(f"  {'':<10} {g['summary']}")
    print("\nbrains:")
    for b in BRAIN_IDS:
        print(f"  {b}")
    return 0


# --------------------------------------------------------------------- play
def cmd_play(args: argparse.Namespace) -> int:
    import uvicorn

    from .server import create_app
    from .studio import Studio

    studio = Studio(
        game=args.game,
        brain=args.brain,
        seed=args.seed,
        tick=args.tick,
        max_steps=args.steps,
        model=args.model,
        base_url=args.base_url,
        api_key=args.api_key,
        record=args.record,
        auto_restart=args.loop,
    )
    app = None  # built inside _serve_with_lifespan so the session starts on uvicorn's loop
    url = f"http://{args.host}:{args.port}"
    print(f"DeepDive Studio → {url}")
    print(f"  game={args.game}  brain={args.brain}  seed={args.seed}  tick={args.tick}s")
    if args.record:
        print(f"  recording → {args.record}")
    if not args.no_open:
        threading.Timer(1.2, lambda: webbrowser.open(url)).start()
    return _serve_with_lifespan(studio, args, uvicorn, url)


def _serve_with_lifespan(studio, args, uvicorn, url: str) -> int:
    from contextlib import asynccontextmanager

    from .server import create_app

    @asynccontextmanager
    async def lifespan(app):
        await studio.start(game=args.game, brain=args.brain, seed=args.seed, model=args.model)
        try:
            yield
        finally:
            await studio.stop()

    app = create_app(studio, lifespan=lifespan)
    try:
        uvicorn.run(app, host=args.host, port=args.port, log_level="warning")
    except KeyboardInterrupt:  # pragma: no cover
        pass
    return 0


# --------------------------------------------------------------------- demo
async def _run_demo(args: argparse.Namespace) -> int:
    from .brains import make_brain
    from .games import make_game
    from .recorder import Recorder
    from .session import Hub, Session

    game = make_game(args.game, seed=args.seed)
    brain = make_brain(
        args.brain, model=args.model, base_url=args.base_url, api_key=args.api_key
    )
    recorder = Recorder(args.out, width=args.width, stride=getattr(args, "stride", 1))
    session = Session(game, brain, Hub(), tick=0.0, max_steps=args.steps, on_frame=recorder.add)
    t0 = time.perf_counter()
    await session.run()
    out = recorder.save()
    print(
        f"game={game.id} brain={brain.id} model={getattr(brain, 'model', '')} "
        f"score={game.score} steps={session.steps} frames={len(recorder)} "
        f"elapsed={time.perf_counter() - t0:.1f}s → {out}"
    )
    return 0


def cmd_demo(args: argparse.Namespace) -> int:
    return asyncio.run(_run_demo(args))


# ------------------------------------------------------------------ skydive
def cmd_skydive(args: argparse.Namespace) -> int:
    from .skydive_bridge import run_bridge

    try:
        asyncio.run(run_bridge(args.game, seed=args.seed, steps=args.steps,
                               timeout=args.timeout, fps=args.fps))
    except ImportError as exc:
        print(
            "the Skydive bridge needs the unofficial client:\n"
            "    pip install openai-skydive\n"
            f"({exc})",
            file=sys.stderr,
        )
        return 2
    return 0


# ------------------------------------------------------------------- doctor
def cmd_doctor(_: argparse.Namespace) -> int:
    from . import llm
    from .llm import LlmConfig

    print(f"deepdive {__version__}")
    print(f"python {sys.version.split()[0]}")
    for mod in ("PIL", "fastapi", "uvicorn", "httpx", "imageio_ffmpeg", "skydive"):
        try:
            __import__(mod)
            print(f"  module {mod:<15} ok")
        except Exception:
            print(f"  module {mod:<15} missing")
    print(f"dsh home: {llm.dsh_home()} (exists={llm.dsh_home().exists()})")
    refs = llm._read_refs(llm.dsh_home() / ".credentials.yaml")
    print(f"  credential refs: {', '.join(refs) or 'none'}")
    provider = llm.dsh_provider() or {}
    print(f"  dsh provider models: {len(provider.get('models') or [])}, vision: {provider.get('vision_models')}")
    for label, cfg in (
        ("DEEPDIVE/OPENAI env", _try(lambda: llm.resolve_llm()) if _env_has_llm() else None),
        ("DSH allowance", llm.dsh_config()),
    ):
        if cfg is None:
            print(f"  {label}: not configured")
        else:
            print(f"  {label}: " + json.dumps(cfg.describe(), ensure_ascii=False))
    return 0


def _env_has_llm() -> bool:
    import os

    return bool(os.environ.get("DEEPDIVE_API_BASE") or os.environ.get("OPENAI_BASE_URL"))


def _try(fn):
    try:
        return fn()
    except Exception:
        return None


def _load_plugins(spec: str | None) -> None:
    """Import user plugin files so their ``@register`` Game classes show up."""
    if not spec:
        return
    import importlib.util

    for item in [s.strip() for s in spec.replace(";", ",").split(",") if s.strip()]:
        path = Path(item).expanduser()
        if path.is_dir():
            path = path / "__init__.py"
        if not path.is_file():
            raise SystemExit(f"plugin not found: {path}")
        module_spec = importlib.util.spec_from_file_location(f"deepdive_plugin_{path.stem}", path)
        if module_spec is None or module_spec.loader is None:
            raise SystemExit(f"cannot load plugin: {path}")
        module = importlib.util.module_from_spec(module_spec)
        sys.modules[module_spec.name] = module
        module_spec.loader.exec_module(module)


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    _load_plugins(getattr(args, "plugin", None))
    handlers = {
        "list": cmd_list,
        "play": cmd_play,
        "demo": cmd_demo,
        "skydive": cmd_skydive,
        "doctor": cmd_doctor,
    }
    return handlers[args.cmd](args)


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
