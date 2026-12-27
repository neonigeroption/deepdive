<div align="center">

# DEEPDIVE

### 看 AI 打游戏 · 直播

一个**自托管**、**模型无关**的 Skydive 式观战工作室：把游戏画面喂给视觉模型，把它的动作打回游戏，
再让所有人打开一个网页就能看它一步一步地玩。

[![CI](https://github.com/neonigeroption/deepdive/actions/workflows/ci.yml/badge.svg)](https://github.com/neonigeroption/deepdive/actions)
[![License: MIT](https://img.shields.io/badge/license-MIT-3ddc84.svg)](LICENSE)
[![Python](https://img.shields.io/badge/python-3.10%2B-58a6ff.svg)](https://www.python.org/)
[![Stars](https://img.shields.io/github/stars/neonigeroption/deepdive.svg?style=flat)](https://github.com/neonigeroption/deepdive/stargazers)

<img src="assets/demo.gif" width="420" alt="DeepDive 内置 bot 玩 Snake 的录屏">

<sub>上面的 GIF 不是动画：是 <code>deepdive demo</code> 真录下来的（离线 bot、260 步、14 分）。</sub>

<p><img src="assets/demo-vlm.gif" width="300" alt="视觉模型通过 DeepDive 的 DSH 额度玩 Snake"></p>
<sub>这个是视觉模型 <code>gemini-4-argon</code> 打的：22 步、2 分，走的是 DSH 里的那份额度（<code>deepdive demo --brain vlm</code> 录的）。</sub>

[English](README.en.md) · [快速开始](#30-秒上手) · [接自己的游戏](#把你的游戏接进来) · [自己的 agent 来玩](#让自己的-agent-来玩)

</div>

---

## 这是什么

OpenAI 的 [Skydive](https://openai.com/index/meet-skydive/) 是 ChatGPT 桌面端里的电脑操作代理：
它**实时看屏幕**、你**说话就能打断**、它**在你说完之前就开始动手**。它的用量和 ChatGPT Work、Codex 共享
（见[官方帮助页](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)）。

DeepDive 把同一个回路搬出来，装进游戏里：

| 环节 | Skydive | DeepDive |
| --- | --- | --- |
| 输入 | 你的屏幕（实时视频） | 游戏渲染的**逐帧画面**，或结构化状态 |
| 输出 | 鼠标 / 键盘动作 | 动作键（`up` `down` `left` `right` …），随时可以换新的 action space |
| 大脑 | 闭源云端模型 | **你自己定**：任何 OpenAI 兼容视觉端点、本地 Ollama、离线 bot、或者你写的 agent |
| 观众 | 你一个人看 | 内置**观战台**：实时画面 + 思考流 + 动作日志 + 分数，一个浏览器标签页的事 |
| 录制 | 无 | GIF / MP4，`--record` 一行搞定 |
| 部署 | 桌面 App | `pip install` 之后本地跑，一条命令 |

**一句话**：`game frame → (vision LLM) → action → game`，外加一个能直播这个循环的网页。

## 30 秒上手

```bash
# 1. 装（含观战台、录制、LLM 客户端）
pip install "deepdive-studio[all]"

# 2. 零 key、零网络：直接录一段 demo
deepdive demo                      # 生成 demo.gif，打印分数

# 3. 让视觉模型来玩，在浏览器里看直播
deepdive play snake --brain vlm    # → http://127.0.0.1:8000
```

也可以从源码装：

```bash
git clone https://github.com/neonigeroption/deepdive
cd deepdive && pip install -e ".[all]"
```

> 只有 `pillow` 是硬依赖；`fastapi`/`uvicorn`（观战台）、`httpx`（LLM 客户端）、`imageio-ffmpeg`（MP4）是可选依赖。
> `deepdive demo --brain heuristic` 只靠 `pillow` 就能跑。

## 观战台长什么样

<img src="assets/studio.png" width="900" alt="DeepDive Studio 界面">

- **左**：游戏画面（`/api/frame.jpg` 的同一份帧，WebSocket 推送），下面四块 HUD：分数 / 步数 / 上一个动作 / 已运行时长
- **右**：`🧠 思考`（模型返回的 `thought` 原文）+ `🎮 动作` 日志（步号、动作、理由、分数、延迟）
- **顶**：当前游戏、大脑、模型、LIVE 状态、观众数
- **底**：换游戏 / 换大脑 / 开始 / 停止

## 四种大脑

| `--brain` | 输入给模型的东西 | 要 key 吗 | 什么时候用 |
| --- | --- | --- | --- |
| `heuristic` | 只给本地算法（BFS / 洪水填充 / 期望最大） | ❌ | 离线 demo、基线对比、断网也能跑 |
| `vlm` | 一帧截图（JPEG data URL）+ 文本状态摘要 | ✅ | 真正的"看画面打游戏" |
| `text` | 结构化状态 + ASCII 棋盘 | ✅ | 便宜、快；纯文本模型也能玩 |
| `external` | 什么都不给——**你的 agent** 通过 HTTP 喂动作 | ❌ | 想接自己的策略、脚本、另一个模型 |

```bash
deepdive play snake --brain text --model deepseek-v4.1-flash     # 用文字状态玩
deepdive play 2048 --brain heuristic --repeat                    # 死了自动开下一局
deepdive play snake --brain vlm --record run.mp4                 # 边看边录
deepdive play snake --brain external                             # 等你的 agent 调 /api/act
```

## 直接花 DSH 里的额度

装了 **DeepSeek Harness (DSH)** 的机器上，`deepdive` 会**自动**用你 DSH 里那份额度，不用再配 key：

1. 读 `$DSH_HOME/.credentials.yaml` 里的 `refs.OPENCODE_GO_API_KEY`
2. 读 `$DSH_HOME/profiles/*/cordis.patch.yml` 里 `opencode-go` 的 `baseURL`（以及 `x-opencode-session` 头）
3. 从该 provider 的模型目录里挑一个**声明了 image 输入**的模型（默认 `gemini-4-argon`）

```bash
deepdive doctor
# deepdive 0.1.0
#   dsh home: C:\Users\you\.dsh (exists=True)
#   credential refs: OPENCODE_GO_API_KEY
#   dsh provider models: 31, vision: ['gemini-4-argon', 'glm-5.4', ...]
#   DSH allowance: {"source": "dsh", "base_url": "https://opencode.ai/inference/go/openai/v1", "model": "gemini-4-argon", "api_key": "oc_sk_…(51 chars)"}
```

key 只以打码形式出现在 `describe()` 里，不会写进日志、不会发给 Git。

### 不用 DSH 也行

```bash
# 任何 OpenAI 兼容的视觉端点
export DEEPDIVE_API_BASE=https://api.openai.com/v1
export DEEPDIVE_API_KEY=sk-...
export DEEPDIVE_MODEL=gpt-4o-mini
deepdive play snake --brain vlm

# 本地 Ollama（会自动探测 127.0.0.1:11434）
deepdive play snake --brain vlm --base-url http://127.0.0.1:11434/v1 --model qwen2.5vl:7b

# 也可以只传参数，不设环境变量
deepdive play snake --brain vlm --base-url http://localhost:8000/v1 --api-key local --model my-vlm
```

优先级：命令行参数 → `DEEPDIVE_*` 环境变量 → `OPENAI_*` 环境变量 → DSH 额度 → 本地 Ollama。

## 把你的游戏接进来

一个游戏只要回答四个问题：**怎么重开、怎么走一步、现在什么状态、这一帧长什么样**。

```python
from PIL import Image
from deepdive.games import Game, register

@register
class Pong(Game):
    id = "pong"
    title = "Pong"
    keys = ("up", "down")
    default_action = "up"
    prompt = "Keep the paddle under the ball. Actions: up, down. Answer with JSON."

    def __init__(self, seed: int = 0, **kw):
        super().__init__(seed)
        self.reset()

    def reset(self): ...
    def apply(self, action: str): ...          # 走一步；不合法时自己兜底

    def state(self) -> dict: return {"ball": [x, y], "paddle": [px, py], "score": self.score}
    def text(self) -> str:    return f"ball=({x},{y}) paddle=({px},{py})"
    def render(self):         return Image.new("RGB", (480, 320), (0, 0, 0))
```

自带的两个参考实现：`deepdive/games/snake.py`、`deepdive/games/game2048.py`。
第三个极简例子在 `examples/catch_game.py`（接球），**不用装进包里**，用 `--plugin` 就能玩：

```bash
deepdive demo catch --plugin examples/catch_game.py        # 离线录一段
deepdive play catch --plugin examples/catch_game.py --brain vlm
```

`state()` 会被送进 UI 和 `text` 大脑；`render()` 出来的就是帧（也会被 `/api/frame.jpg` 发出）。

## 让自己的 agent 来玩

`--brain external` 时，DeepDive 不自己出主意，等你在 `POST /api/act` 里塞动作：

```bash
deepdive play snake --brain external
```

```python
import httpx, time

while True:
    state = httpx.get("http://127.0.0.1:8000/api/state").json()
    if state["done"]:
        break
    head, food = state["state"]["head"], state["state"]["food"]
    action = "up" if food[1] < head[1] else "down"     # 你的策略，随便写
    httpx.post("http://127.0.0.1:8000/api/act", json={"action": action, "thought": "my agent"})
    time.sleep(0.1)
```

`/api/state` 返回的就是那个 `Observation`：`text`、`state`、`frame`（=`/api/frame.jpg`）、`keys`、`step`、`score`。
完整可运行版见 `examples/external_agent.py`。

## 直播给别人看

观战台就是普通 FastAPI，一个 WebSocket `/ws` 把所有事件推给每个浏览器标签页：

```bash
deepdive play snake --brain vlm --host 0.0.0.0 --port 8000
# 然后用你的隧道/反代把 8000 暴露出去，观众数会显示在右上角
```

| 事件 | 内容 |
| --- | --- |
| `hello` | 当前游戏 / 大脑 / 模型 / 最近 40 条历史 |
| `frame` | 一帧 JPEG（data URL）+ step + score |
| `decision` | 动作、`thought`、延迟、token 用量、分数 |
| `status` / `done` / `error` / `saved` | 会话状态、终局、报错、录屏落盘 |

## 录制与回放

```bash
deepdive demo --out demo.gif                # 离线录（默认 200 步、宽度 440、每 2 帧取 1 帧）
deepdive demo --out run.mp4 --stride 1      # MP4 需要 imageio-ffmpeg
deepdive play snake --record run.gif --tick 0.05
```

GIF 会按真实帧间隔写 duration（每个 20–1000 ms），所以画面节奏就是当时真实的节奏。

## 桥接 ChatGPT Skydive（可选）

[`openai-skydive`](https://pypi.org/project/openai-skydive/)（[kevinjosethomas/skydive](https://github.com/kevinjosethomas/skydive)）
是第三方还原的 Skydive WebRTC 客户端。DeepDive 带了一层桥：

```bash
pip install openai-skydive
uv run openai-skydive login          # 登录你的 ChatGPT 账号（一次）
deepdive skydive snake --steps 100
```

桥做的事：把 `game.render()` 的帧用 `VideoInput` 推成视频流，把 Skydive 发回来的
`computer.press` 命令（`w/a/s/d` / `up/down/left/right`）映射成游戏动作，并回报 `succeeded/failed`。
换句话说：**同一个游戏，既能让本地视觉模型玩，也能让 ChatGPT 的 Skydive 玩**。

## 架构

```mermaid
flowchart LR
    G["Game\nreset / apply / state / render"] -->|Observation: frame + state + text| B["Brain\nheuristic | vlm | text | external"]
    B -->|action + thought + latency + usage| L["Session loop\n(tick, max_steps, on_frame)"]
    L --> G
    L --> H["Hub\n(fan-out, history, slow-viewer drop)"]
    H -->|WebSocket /ws| U["观战台（浏览器）"]
    L --> R["Recorder\nGIF / MP4"]
    U -->|"POST /api/start·stop·act"| ST["Studio"]
    ST --> L
```

- `deepdive/games/` — 插件：`base.py`（接口）、`snake.py`、`game2048.py`
- `deepdive/brains/` — `heuristic.py`、`vlm.py`（含 text 模式）、`external.py`
- `deepdive/session.py` — `Hub` + `Session`（唯一的主循环）
- `deepdive/studio.py` — 当前会话管理（开始 / 停止 / 自动重开 / 录制）
- `deepdive/server.py` + `deepdive/web/index.html` — 观战台
- `deepdive/llm.py` — 端点解析（含 DSH 额度）
- `deepdive/skydive_bridge.py` — Skydive 桥

## 为什么还要再造一个？

2026-12 我们对"AI 打游戏 + 观众看"这个交叉点做过一轮扫描（star 数是当时快照）：

| 项目 | ★ | 是什么 | 缺什么 |
| --- | ---: | --- | --- |
| [walidboulanouar/freefall](https://github.com/walidboulanouar/freefall) | 44.7k | macOS 语音 + 屏幕桌面代理 | 不玩可插拔游戏、无观战页 |
| [saadkamal/opensky](https://github.com/saadkamal/opensky) | 9.0k | 三平台桌面代理（ChatGPT/Gemini Live/Ollama） | 同上 |
| [MineDojo/Voyager](https://github.com/MineDojo/Voyager) | 7.4k | Minecraft LLM 终身学习 agent | 非屏幕 VLM 闭环，无观战 |
| [fundotinc/joyride](https://github.com/fundotinc/joyride) | 974 | Android 上的 Skydive 原型 | 无观战、无通用游戏 harness |
| [ThinkFlowLab/openSkydive](https://github.com/ThinkFlowLab/openSkydive) | 417 | 任意模型的三平台桌面代理 | 桌面代理本体，非游戏 |
| [OpenMOSS/MOSS-ZETA](https://github.com/OpenMOSS/MOSS-ZETA) | 130 | GTA V 实时手柄 agent（8×H200） | 硬件门槛；直播在 X，非自托管 |
| [kevinjosethomas/skydive](https://github.com/kevinjosethomas/skydive) | 8 | Skydive 的非官方 Python 客户端 | 绑死 chatgpt.com；无 UI、无录制、无本地模型 |
| [badhope/melee](https://github.com/badhope/melee) | 3 | AI 游戏直播的广播层（SSE / replay / overlay） | 只有总线，没有 agent |
| **DeepDive** | — | **本地游戏 ↔ 任意视觉模型 ↔ 实时观战台** | — |

结论：**没有一个现成的开源项目把这几件事装在一起**——可插拔游戏 API、模型无关的屏幕闭环、
自托管观战页、零 key 离线 demo、录制回放、以及 Skydive 协议桥。DeepDive 就是补这个空。

## 开发

```bash
pip install -e ".[dev]"
pytest -q                 # 40 个测试：规则、确定性、渲染、Hub、录制、HTTP、WebSocket、CLI
deepdive list             # 列出游戏和大脑
```

- 贡献指南：[CONTRIBUTING.md](CONTRIBUTING.md)
- 设计说明：[docs/architecture.md](docs/architecture.md)
- Skydive 笔记：[docs/skydive.md](docs/skydive.md)

## 路线图

- [ ] 更多游戏：Pong / 俄罗斯方块 / 扫雷（顺便把"游戏 API 够不够用"测出来）
- [ ] 真窗口采集：把任何本机窗口当帧源（`mss` / `dxcam`），加键鼠注入
- [ ] 观众聊天与弹幕叠加层（OBS overlay）
- [ ] 多 agent 同台对战 + 排行榜
- [ ] `deepdive bench`：同一游戏里比 heuristic / 不同 VLM 的分数与每分花费
- [ ] 把每次 session 落成统一的 `frames + actions + thoughts` 事件日志（可复现、可评测）

## Star

如果这个项目让你看得开心，给个 ⭐ —— 也欢迎把你自己接的游戏、跑分、录屏发到
[Discussions](https://github.com/neonigeroption/deepdive/discussions) 或 PR 进来。

## 许可

[MIT](LICENSE) · 内置游戏与渲染代码均为原创；Skydive 是其各自权利人的商标，本项目与 OpenAI 无关。
