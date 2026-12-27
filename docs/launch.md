# Launch copy — 可直接粘贴的发帖文案

> 目标：让「看 AI 打游戏」这个点被看见。发之前把 `assets/demo-vlm.gif` 或 `assets/studio.png` 当首图。
> 仓库：https://github.com/neonigeroption/deepdive

## 1. Show HN（英文，效果最好）

**Title**

```
Show HN: DeepDive – watch an AI play games, live (self-hosted, any vision model)
```

**Body**

```
I built an open-source version of the "watch an AI use a computer" loop, but pointed
at games and with an audience page.

How it works: one loop — game renders a frame → a vision LLM (any OpenAI-compatible
/v1, or local Ollama) returns {action, thought} → the action is applied → the frame
streams to a browser page with the thought stream, an action log, score and viewer count.

- Two built-in games (Snake, 2048) behind a small Game plugin API
  (reset/apply/state/text/render); a third example is loaded with --plugin.
- Four brains: offline heuristic (BFS/flood-fill/expectimax), image VLM, text VLM,
  and external (your own agent posts actions to /api/act).
- GIF/MP4 recorder, 40 tests, CI on 3.10–3.12.
- Optional bridge: feed the same game to ChatGPT's Skydive over WebRTC
  (unofficial openai-skydive client) instead of a local model.

Try it with no key: `pip install "deepdive-studio[all]" && deepdive demo`.
Demo recording and studio screenshot are in the README.

I scanned the space before building — desktop agents (freefall, opensky) and
single-game agents (Voyager, MOSS-ZETA) exist, but nobody had a self-hosted,
model-agnostic game loop with a spectator page and recording. Happy to hear
what to add next (Pong? real window capture? a benchmark mode?).
```

## 2. Reddit — r/LocalLLaMA

**Title**

```
DeepDive: let a local VLM play Snake/2048 with a live spectator page (any OpenAI-compatible /v1 or Ollama)
```

**Body**

```
Point it at Ollama (or any /v1), open the page, and watch the model play step by step:
frame → JSON action + thought → game advances → WebSocket to the browser.

`deepdive play snake --brain vlm --base-url http://127.0.0.1:11434/v1 --model qwen2.5vl:7b`

There is also an offline heuristic bot (`deepdive demo`, no key) for a baseline,
a text-only mode (ASCII board), and an `external` mode where your own agent drives
via POST /api/act. GIF/MP4 recording built in. Games are plugins
(reset/apply/state/text/render) — Snake and 2048 ship in the box.

Repo: https://github.com/neonigeroption/deepdive
I'd love to see which local VLMs do best on Snake — a `deepdive bench` is on the roadmap.
```

## 3. Reddit — r/selfhosted

**Title**

```
DeepDive – self-hosted spectator studio for AI game agents (FastAPI + WebSocket, one page, no CDN)
```

```
No account, no cloud: `deepdive play snake --brain vlm --host 0.0.0.0 --port 8000`,
expose the port, and viewers just open the page. Live frame, thought stream, action log,
score, viewer count. Slow viewers are dropped instead of slowing the game.
GIF/MP4 recording too. MIT.
```

## 4. X / Twitter（两条）

```
写了个开源项目 DEEPDIVE：给 Skydive 做了个"打游戏版"。

游戏画面 → 视觉模型 → 动作 → 回游戏，带一个观战页：
实时帧 + 模型的思考 + 动作日志 + 分数。换模型只要改一个 URL。

pip install "deepdive-studio[all]"
deepdive demo        # 零 key 离线 demo
deepdive play snake --brain vlm
```
```
同一条循环也能喂给 ChatGPT 的 Skydive（unofficial WebRTC 客户端）——
同一个蛇，本地 VLM 玩一遍，Skydive 再玩一遍。🔗 github.com/neonigeroption/deepdive
```

## 5. V2EX「分享创造」

**标题**：给 Skydive 做了个打游戏版：DeepDive，把 AI 打游戏变成一场能直播的表演

**正文**：讲三件事——(1) 什么是 Skydive（ChatGPT 桌面端代理，实时看屏、说完之前就动手）；
(2) DeepDive 的循环和观战页；(3) 三条命令上手 + GitHub 链接 + "求 star"。

## 6. 即刻 / 小红书（短）

```
喜欢看 AI 打游戏？我做了个开源观战台 DEEPDIVE 🐍
游戏画面喂给视觉模型 → 它出动作 → 我把它每一步的"思考"和动作直播到网页上。
换模型只改一个 URL，还能让 ChatGPT 的 Skydive 来打同一局。
github.com/neonigeroption/deepdive
```

## 7. 投稿 awesome 列表

| 列表 | 放哪一行 |
| --- | --- |
| sindresorhus/awesome → 不直接收项目 | 跳过 |
| `awesome-ai-agents` | Agents › Game / Computer-use 段 |
| `awesome-llm-apps` | Agent / Game 段 |
| `awesome-local-llm` | Apps / Agents 段 |
| `awesome-python` → 只收库，不按项目收 | 视情况 |

PR 里那一条一句话简介：

```
- [DeepDive](https://github.com/neonigeroption/deepdive) - Watch an AI play games live: self-hosted, model-agnostic game loop with a spectator page, GIF/MP4 recording and an offline heuristic baseline.
```

## 8. 发布前 30 秒自查

1. 仓库首页能看到两个 GIF 和 studio 截图（`README.md` 顶部）。
2. 徽章：CI 绿、MIT、python 3.10+。
3. 个人主页 **Customize your pins** 把 `deepdive` 置顶。
4. Settings → Social preview 上传 `assets/studio.png`。
5. Release `v0.1.0` 已存在，Release 里贴了 demo。
