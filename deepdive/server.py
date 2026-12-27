"""The spectator server — one page, one WebSocket, a few POSTs.

``fastapi`` is imported at module level on purpose: every endpoint below uses
lazy annotations (``from __future__ import annotations``), and FastAPI resolves
them against this module's globals.
"""
from __future__ import annotations

from pathlib import Path
from typing import Any

from fastapi import Body, FastAPI, WebSocket, WebSocketDisconnect
from fastapi.responses import HTMLResponse, JSONResponse, Response

from . import __version__
from .studio import Studio

WEB_DIR = Path(__file__).parent / "web"


def create_app(studio: Studio, lifespan=None):
    app = FastAPI(title="DeepDive Studio", version=__version__, lifespan=lifespan)

    @app.get("/", response_class=HTMLResponse)
    async def index() -> str:
        return (WEB_DIR / "index.html").read_text(encoding="utf-8")

    @app.get("/api/status")
    async def status() -> JSONResponse:
        return JSONResponse(studio.snapshot())

    @app.get("/api/games")
    async def games() -> JSONResponse:
        from .games import list_games

        return JSONResponse(list_games())

    @app.get("/api/state")
    async def state() -> JSONResponse:
        session = studio.session
        if session is None or session.last_obs is None:
            return JSONResponse({"error": "no session"}, status_code=404)
        obs = session.last_obs
        return JSONResponse(
            {
                "game": obs.game,
                "step": obs.step,
                "score": obs.score,
                "done": obs.done,
                "keys": list(obs.keys),
                "prompt": obs.prompt,
                "text": obs.text,
                "state": obs.state,
                "frame": "/api/frame.jpg",
            }
        )

    @app.get("/api/frame.jpg")
    async def frame() -> Response:
        session = studio.session
        if session is None or session.last_frame is None:
            return Response(status_code=404)
        return Response(content=session.last_frame, media_type="image/jpeg")

    @app.post("/api/start")
    async def start(payload: dict[str, Any] | None = Body(default=None)) -> JSONResponse:
        payload = payload or {}
        try:
            result = await studio.start(
                game=payload.get("game"),
                brain=payload.get("brain"),
                seed=payload.get("seed"),
                model=payload.get("model"),
            )
        except Exception as exc:
            return JSONResponse({"error": f"{type(exc).__name__}: {exc}"}, status_code=400)
        return JSONResponse(result)

    @app.post("/api/stop")
    async def stop() -> JSONResponse:
        return JSONResponse(await studio.stop())

    @app.post("/api/act")
    async def act(payload: dict[str, Any] | None = Body(default=None)) -> JSONResponse:
        payload = payload or {}
        action = str(payload.get("action") or "").strip()
        if not action:
            return JSONResponse({"error": "missing action"}, status_code=400)
        ok = studio.submit(action, str(payload.get("thought") or ""))
        return JSONResponse({"queued": ok, "action": action})

    @app.websocket("/ws")
    async def ws(websocket: WebSocket) -> None:
        await websocket.accept()
        queue = studio.hub.subscribe()
        snapshot = studio.snapshot()
        try:
            await websocket.send_json({**snapshot, "type": "hello"})
            session = studio.session
            if session is not None and session.last_frame is not None and session.last_obs is not None:
                await websocket.send_json(session.frame_event(session.last_frame, session.last_obs))
            while True:
                event = await queue.get()
                await websocket.send_json(event)
        except (WebSocketDisconnect, RuntimeError):
            pass
        finally:
            studio.hub.unsubscribe(queue)

    return app
