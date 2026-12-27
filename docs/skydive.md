# Skydive 笔记 · What Skydive is

> 2026-12 的资料快照。所有事实后面都带链接；没有出处的部分标了"第三方"。

## 官方说它是什么

- OpenAI 于 **2026-12-14** 发布 [Meet Skydive](https://openai.com/index/meet-skydive/)，口号是
  **"Use your computer at the speed of thought."**
- 它在 **ChatGPT 桌面端** 里（[帮助页：Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)）：
  - 需要**屏幕录制**权限才能"看到你屏幕上的东西"；在 Mac 上还需要 **Accessibility / Device Control** 才能替你点、替你打；
  - 有自己的**光标**，可以指着某个开关说"在这儿"，然后接着帮你打开；
  - **可以边说边动手**："Skydive can start working before you finish speaking"；
  - 随时 **Stop** 结束任务；Mac 上连按两次 Esc 也可以停；
  - **Action speed**（Deliberate / Balanced / Fast，控制点击与打字的速度）与 **Model speed** 是两个独立设置；
  - 支持 **自定义指令**（custom instructions）和快捷键（Mac 默认 Control+Space）。

## 谁可以用 / 花什么

- 平台：**macOS 26+** 与 **Windows**（帮助页 "Availability"）。
- 套餐：**Pro 100 / Pro 200 / Pro 500**（EEA、英国、瑞士除外）；**ChatGPT Business 的 Premium seat** 则在这些地区也能用。
- **用量与 ChatGPT Work、Codex 共享**；在 Pro / Business Premium 上，"Background listening counts even when you're not speaking"。
- 用量 50% 时会暂停并询问是否继续；到 100% 并不会自动停，只是提示（有 credits 的话按秒计费）。
- 假期促销：符合条件的用户每周最多免费 60 分钟，**2027-01-02 10:00 PT** 截止。
- 数据：官方称"不保留 Skydive 的视听数据，也不用这些数据训练"。

## 它怎么工作（第三方还原）

OpenAI 没有公开 Skydive 的协议。第三方从 ChatGPT 桌面端的流量里把它还原了出来：

- **[kevinjosethomas/skydive](https://github.com/kevinjosethomas/skydive)** — "An unofficial Python client for using the Skydive API over WebRTC"，
  PyPI 包名 [`openai-skydive`](https://pypi.org/project/openai-skydive/)（0.1.2，2026-12-19）。
  公开的 API 是：

  | 组件 | 作用 |
  | --- | --- |
  | `VideoInput(frames, fps=20)` | 你的环境推给它的一串 `av.VideoFrame` |
  | `AudioInput(chunks, sample_rate=…)` | 可选：麦克风音频（语音模式） |
  | `ActionSpace({"computer.press": parser})` | 它发回来的是 `computer.press` 之类的命令，你把它映射成自己的动作 |
  | `SkydiveSession(signal, action_space, video=…, instruction=…)` | 一条 WebRTC 连接：视频/音频上行，命令下行；`instruction` 与 `audio` 二选一 |
  | `signaler()` | 认证 + 信令：`POST https://chatgpt.com/realtime/sd`，Bearer 来自 `sign_in()`（浏览器 OAuth，凭据存在本机） |

- 回合模型：**一条 WebRTC 连接**上行视频（必要时带音频 token），下行是数据信道上的命令；每个命令要回
  `session.send_result(command_id, "succeeded" | "failed")`，否则对方不知道你做了没有。
- 官方[部署安全页](https://deploymentsafety.openai.com/gpt-6-1-terra/skydive)（第三方客户端 README 引用）
  把 Skydive 归到 **GPT-6.1 Terra** 这一代模型，并描述了"持续的视频流 + 中途插话"的交互方式。
- [fundotinc/joyride](https://github.com/fundotinc/joyride)（Android 版 Skydive 原型）是另一份还原工作。

## DeepDive 的桥做了什么

`deepdive/skydive_bridge.py`：

1. `game.render()` 的每一帧 → `av.VideoFrame.from_image(...)` → `VideoInput(frames(), fps=20)`；
2. `ActionSpace({"computer.press": parse})`：`key`/`character` 字段归一化后映射成
   `w/a/s/d`、`up/down/left/right`（去掉 `arrow` 前缀，小写）；
3. 收到动作就 `game.apply(action)`，并 `send_result(..., "succeeded" / "failed", code=...)`；
4. 游戏结束或用完 `--steps` 就退出 `async with`，关掉会话。

```bash
pip install openai-skydive
uv run openai-skydive login     # 一次；OAuth 凭据写在本机
deepdive skydive snake --steps 100
```

这就是"**同一个游戏，两种大脑**"：`deepdive play snake --brain vlm` 用你自己的视觉端点，
`deepdive skydive snake` 用 ChatGPT 的 Skydive。两者的画面是同一份 `render()`。

## 我们没做的事（以及为什么）

- 不复刻 Skydive 的**桌面控制**：Skydive 的卖点是"操作你的电脑"，DeepDive 的卖点是"**看 AI 打游戏**"，
  所以帧源是游戏渲染器，不是屏幕采集（真屏幕采集在 roadmap 里）。
- 不复刻它的**语音打断**：DeepDive 是**逐步**循环（一帧 → 一个动作）。视觉模型的延迟决定了节奏，
  所以游戏按"动作步"推进，而不是按墙钟时间——这样 3–5 秒一次的 VLM 调用也不会把蛇撞死。
- 不打包 ChatGPT 凭据：`openai-skydive` 自己处理登录，我们只是调用它。

## 参考

- [Meet Skydive — OpenAI](https://openai.com/index/meet-skydive/)
- [Using Skydive on Mac and Windows — OpenAI Help Center](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)
- [kevinjosethomas/skydive — unofficial Python client](https://github.com/kevinjosethomas/skydive)
- [openai-skydive on PyPI](https://pypi.org/project/openai-skydive/)
- [Addendum to GPT-6 Astra System Card: GPT-6.1 Terra — deploymentsafety.openai.com](https://deploymentsafety.openai.com/gpt-6-1-terra/skydive)
