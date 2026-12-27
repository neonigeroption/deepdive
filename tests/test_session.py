"""The session loop, the hub, the recorder, and the HTTP brain (mocked)."""
from __future__ import annotations

import asyncio
import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest

from deepdive.brains.heuristic import HeuristicBrain
from deepdive.games import make_game
from deepdive.recorder import Recorder
from deepdive.session import Hub, Session


def drain(queue):
    out = []
    while not queue.empty():
        out.append(queue.get_nowait())
    return out


def test_session_publishes_frames_decisions_and_done(tmp_path):
    hub = Hub()
    queue = hub.subscribe()
    game = make_game("snake", seed=0)
    recorder = Recorder(tmp_path / "replay.gif", width=200, stride=4)
    session = Session(game, HeuristicBrain(), hub, tick=0.0, max_steps=25, on_frame=recorder.add)
    asyncio.run(session.run())

    events = drain(queue)
    kinds = [e["type"] for e in events]
    assert kinds.count("decision") == 25
    assert kinds.count("frame") >= 25
    assert kinds[-1] == "done"
    assert session.finished and session.steps == 25
    decided = [e for e in events if e["type"] == "decision"]
    assert all(e["action"] in game.keys for e in decided)
    assert all(e["thought"] for e in decided)

    out = recorder.save()
    assert out.exists() and out.stat().st_size > 500
    assert len(hub.history) > 20


def test_hub_bounded_queue_drops_slow_viewers():
    hub = Hub()
    queue = hub.subscribe()
    for i in range(200):
        asyncio.run(hub.publish({"type": "decision", "i": i}))
    assert queue.qsize() <= 64
    assert len(hub.history) == 200  # history keeps growing until max


def test_hub_history_is_capped():
    hub = Hub(history=10)
    for i in range(50):
        asyncio.run(hub.publish({"type": "decision", "i": i}))
    assert len(hub.history) == 10
    assert hub.history[-1]["i"] == 49


def test_recorder_mp4_if_ffmpeg_available(tmp_path):
    pytest.importorskip("imageio_ffmpeg")
    rec = Recorder(tmp_path / "replay.mp4", width=160, stride=2, fps=10)
    game = make_game("2048", seed=0)
    from deepdive.brains.heuristic import game2048_action

    for _ in range(12):
        obs = game.observe()
        rec.add(obs.jpeg())
        action, _ = game2048_action(obs.state, depth=1)
        game.apply(action)
    out = rec.save()
    assert out.exists() and out.stat().st_size > 1000


# ------------------------------------------------------------ HTTP endpoint
class _MockLlm(BaseHTTPRequestHandler):
    seen: list[dict] = []

    def do_POST(self):  # noqa: N802
        length = int(self.headers.get("content-length") or 0)
        payload = json.loads(self.rfile.read(length))
        _MockLlm.seen.append(payload)
        reply = {
            "model": payload["model"],
            "choices": [
                {"message": {"content": json.dumps({"action": "left", "thought": "go left"})}}
            ],
            "usage": {"prompt_tokens": 11, "completion_tokens": 7},
        }
        body = json.dumps(reply).encode()
        self.send_response(200)
        self.send_header("content-type", "application/json")
        self.send_header("content-length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):  # keep pytest output clean
        pass


@pytest.fixture()
def mock_llm():
    server = ThreadingHTTPServer(("127.0.0.1", 0), _MockLlm)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    port = server.server_address[1]
    yield f"http://127.0.0.1:{port}/v1"
    server.shutdown()
    server.server_close()


def test_vlm_brain_sends_a_frame_and_parses_the_action(mock_llm, monkeypatch):
    pytest.importorskip("httpx")
    from deepdive.llm import LlmConfig
    from deepdive.brains.vlm import VlmBrain

    brain = VlmBrain(LlmConfig(base_url=mock_llm, api_key="test", model="mock-vlm", source="env"))
    obs = make_game("snake", seed=0).observe()
    decision = asyncio.run(brain.act(obs))
    assert decision.action == "left"
    assert decision.thought == "go left"
    assert decision.usage["prompt_tokens"] == 11
    assert decision.model == "mock-vlm"
    assert decision.latency >= 0

    sent = _MockLlm.seen[-1]
    assert sent["model"] == "mock-vlm"
    user = sent["messages"][1]["content"]
    assert isinstance(user, list) and user[1]["type"] == "image_url"
    assert user[1]["image_url"]["url"].startswith("data:image/jpeg;base64,")
    assert "SNAKE" in user[0]["text"]


def test_vlm_brain_survives_a_broken_endpoint():
    pytest.importorskip("httpx")
    from deepdive.brains.vlm import VlmBrain
    from deepdive.llm import LlmConfig

    brain = VlmBrain(LlmConfig(base_url="http://127.0.0.1:9/v1", api_key="x", model="m", source="env"),
                     timeout=2.0)
    obs = make_game("snake", seed=0).observe()
    decision = asyncio.run(brain.act(obs))
    assert decision.action in obs.keys
    assert decision.source == "vlm:error"
    assert "call failed" in decision.thought
