"""The HTTP API and the WebSocket stream, on a real uvicorn server."""
from __future__ import annotations

import asyncio
import json
import socket
import threading
import time
import urllib.error
import urllib.request

import pytest

uvicorn = pytest.importorskip("uvicorn")

from deepdive.server import create_app  # noqa: E402
from deepdive.studio import Studio  # noqa: E402


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


@pytest.fixture(scope="module")
def live():
    port = free_port()
    studio = Studio(game="snake", brain="heuristic", tick=0.02, max_steps=100000)
    app = create_app(studio)
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=port, log_level="error"))
    thread = threading.Thread(target=server.run, daemon=True)
    thread.start()
    base = f"http://127.0.0.1:{port}"
    for _ in range(200):
        if server.started:
            break
        time.sleep(0.05)
    assert server.started, "uvicorn did not start"
    yield base, studio, server
    server.should_exit = True
    thread.join(timeout=5)


def http_get(url: str) -> tuple[int, bytes]:
    with urllib.request.urlopen(url, timeout=5) as r:
        return r.status, r.read()


def http_post(url: str, payload: dict | None = None) -> tuple[int, dict]:
    data = json.dumps(payload or {}).encode()
    request = urllib.request.Request(
        url, data=data, headers={"content-type": "application/json"}, method="POST"
    )
    try:
        with urllib.request.urlopen(request, timeout=15) as r:
            body = r.read()
            return r.status, json.loads(body or b"{}")
    except urllib.error.HTTPError as exc:
        body = exc.read()
        try:
            return exc.code, json.loads(body or b"{}")
        except Exception:
            return exc.code, {"error": body.decode("utf-8", "ignore")}


def test_index_and_metadata(live):
    base, _, _ = live
    status, body = http_get(base + "/")
    assert status == 200 and b"DEEPDIVE" in body
    status, body = http_get(base + "/api/games")
    assert {g["id"] for g in json.loads(body)} >= {"snake", "2048"}
    status, body = http_get(base + "/api/status")
    assert json.loads(body)["game"] == "snake"


def test_start_state_and_frame(live):
    base, studio, _ = live
    status, info = http_post(base + "/api/start", {"game": "snake", "brain": "heuristic", "seed": 5})
    assert status == 200 and info["running"]
    time.sleep(1.2)
    status, body = http_get(base + "/api/state")
    state = json.loads(body)
    assert state["step"] > 0
    assert state["state"]["length"] >= 3
    assert state["frame"] == "/api/frame.jpg"
    status, jpeg = http_get(base + "/api/frame.jpg")
    assert jpeg[:2] == b"\xff\xd8" and len(jpeg) > 2000
    status, info = http_post(base + "/api/stop")
    assert info["running"] is False


def test_unknown_game_is_a_400(live):
    base, _, _ = live
    status, payload = http_post(base + "/api/start", {"game": "chess9000", "brain": "heuristic"})
    assert status == 400 and "error" in payload


def test_websocket_streams_hello_frame_and_decision(live):
    websockets = pytest.importorskip("websockets")
    base, _, _ = live
    port = int(base.rsplit(":", 1)[1])
    http_post(base + "/api/start", {"game": "2048", "brain": "heuristic", "seed": 2})

    async def run():
        async with websockets.connect(f"ws://127.0.0.1:{port}/ws") as ws:
            return [json.loads(await asyncio.wait_for(ws.recv(), 8)) for _ in range(8)]

    messages = asyncio.run(run())
    assert messages[0]["type"] == "hello"
    kinds = {m["type"] for m in messages}
    assert {"frame", "decision"} & kinds


def test_external_agent_can_post_actions(live):
    base, _, _ = live
    status, info = http_post(base + "/api/start", {"game": "snake", "brain": "external"})
    assert info["running"]
    status, queued = http_post(base + "/api/act", {"action": "down", "thought": "test move"})
    assert queued["queued"] is True
    status, bad = http_post(base + "/api/act", {"thought": "no action"})
    assert status == 400 and bad.get("error")
    http_post(base + "/api/stop")
