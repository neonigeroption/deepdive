# DeepDive ↔ Skydive：功能同构对照

**DeepDive = DeepSeek 版 Skydive。** 目标是把「看见屏幕 + 自己的鼠标键盘」这套能力搬进 DeepSeek Harness，**功能同构、代码异构**。

Skydive 一列的依据是它的公开介绍页与帮助页（2026-12 读取），只引用它自己公开描述的行为：

- <https://openai.com/index/meet-skydive/>
- <https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows>

Skydive 是 **OpenAI 的产品名**，本项目只在描述里提及，不拿它当本项目的产品名，也不用它的协议名与接口名。

## 1. 功能对照表

| 能力 | Skydive（据其公开帮助页） | DeepDive（本仓库） |
| --- | --- | --- |
| **看屏幕** | 获得授权后可以「看到你屏幕上此刻显示的内容」，必要时指向某个控件，或改用文字回答；也可以把指针 / 绘图 / 便签画到屏幕上 | `deepdive_look`：`BitBlt` 抓 `monitor`/`region`，缩到 `max_width` 以内回一张 JPEG，附上屏幕/图像尺寸、`scale`、光标图上坐标、前台窗口。改画面靠看图，不往屏幕上叠图层 |
| **边说边动**（输入） | 可以**在你话没说完时就开始动手**；语音或打字二选一，麦克风可静音，Mac 上 Cmd+D 切语音/打字 | 两条路：**overlay**（人用）打字或 `🎙` 说话后回车就开始看图动手，干活时可随时补一句（见下方 overlay 一行）；**DSH 工具**（agent 用）在对话进行中就能连续调 `deepdive_look` / `act` / `wait`，不等你说完。工具侧本身不碰麦克风 |
| **自己的光标** | 用它**自己的光标**完成点击与输入；你动鼠标或打字会让它暂停，停手后它可能重新接管指针 | 由 host 的 `SendInput` + `SetCursorPos` 驱动真实鼠标键盘：`move`/`click`/`drag`/`scroll`/`type`/`key`。工具侧没有「接管用户指针」这一层概念，只有 arm/TTL 与急停键；**overlay** 那一路有暂停判定：你一动鼠标它就暂停，手停 700 ms 再继续（见 overlay 一行） |
| **随时停** | **Stop** 结束当前任务（不关 Skydive）；也可以点侧边栏的 **Stop Skydive**；Mac 上 1 秒内按两次 **Esc** | `deepdive_arm {armed:false}` / `disarm` 立刻解除；**Ctrl+Alt+Q** 由 host 热键线程 50 ms 轮询立即解除并推 `disarmed` 事件；TTL 到期自动解除。解除后 host 自己挡住一切非 dry-run 动作；**overlay** 另有 **Esc Esc**、**Ctrl+Alt+Q** 与「停止」按钮，效果相同（见 overlay 一行） |
| **权限与授权** | 依赖**操作系统的授权**：Mac 需要「屏幕录制」与「辅助功能」两项权限（系统设置里逐项开关）；Windows 在 ChatGPT 里按设置提示走。数据侧声明不留存、不训练视频与音频数据 | 依赖**本机安装授权**：`dsh plugin add link:<路径>` 把插件放进 profile；再叠加一层运行期授权（arm）。没有操作系统级权限弹窗，也没有账号/席位门槛。所有数据留在本机，host 不出网 |
| **自定义指令** | 设置里有 **Custom instructions**（例如「用 Apple Mail 处理邮件」）；可改键盘快捷键、动作速度（Deliberate / Balanced / Fast）、模型速度 | 一段 `systemPrompt` 引导段（`plugin:deepdive`，order 300）约束行为：先 look 再说话、只用最近一次 look 的 image 坐标、动前先 arm、做完 wait 再 look、拿不准再看一眼。措辞可改，行为约束随提示词走 |
| **运行位置** | ChatGPT 桌面端内置（Mac / Windows，侧边栏进入；Mac 需要 macOS 26 及以上），是否可用取决于套餐/席位与地区 | DSH 进程内的 Node ESM 插件（`lib/`）+ 一个本机 C# host 子进程（`host/DeepDiveHost.exe`）。**Windows only**，不需要 ChatGPT，host 也不出网；**overlay** 是另一个独立的 WinForms 进程（`DeepDiveOverlay.exe`），直连模型 API（见 overlay 一行） |
| **模型** | OpenAI 的模型，设置里可选模型速度（Default / Fastest） | 不绑定模型：**DSH 当前会话用哪个模型，就是哪个模型**驱动这些工具。DeepDive 只出工具，推理归 DSH 会话里的那个模型 |
| **录制** | 帮助页里没有录制 / 回放功能；数据声明里写明不留存视频与音频数据 | **不录屏、不回放、不产出 GIF/MP4**；`look` 只回一帧 JPEG，`wait` 只回 `changed` + `diff_percent` |
| **呼出方式 / 悬浮条 / 边说边动 / 随时补充指令 / 随时 Stop / 你一动手它就暂停** | 快捷键唤出桌面上的小条，说一句或打一句它就开始动手；干活时可以随时插话补充；**Stop** 立刻停手；你动鼠标或打字会让它暂停 | **DeepDive Overlay**（`deepdive overlay`，[overlay.md](overlay.md)）：屏幕顶部一条置顶小条，**Ctrl+Space** 唤出 → 打字或按 `🎙` 说话 → 每步截图问模型并 `SendInput` 动手 → 干活时再敲一句即作为「用户补充」注入下一步 → **Esc Esc** / **Ctrl+Alt+Q** / 「停止」按钮立刻停 → **你一动鼠标它就暂停**，手停 700 ms 再继续。走 DSH 同一份 `opencode-go` 凭据直连模型；语音是 `System.Speech` best-effort |

## 2. 能力边界（有意留白的四项）

- **不录屏 / 不回放**：DeepDive 只做「看一眼 + 动手」，没有录像、没有时间线回放。
- **语音只在 overlay 里做 best-effort**：`look`/`act`/`wait`/`arm` 工具侧不碰麦克风；说话可由 DSH 自己的语音输入或 overlay 的 `🎙`（Windows 自带 `System.Speech`，zh-CN 优先）承担，没有可用识别器时状态行提示「本机没有可用的语音识别」。
- **只做 Windows**：这一版只实现 Windows host（`csc.exe` + Win32）；架构上插件层与平台无关，但 host 是纯 Windows。
- **不联网**：`lib/` 与 host 之间只有 stdio 上的 NDJSON，没有 HTTP 客户端。

## 3. 代码异构声明

| 维度 | Skydive | DeepDive |
| --- | --- | --- |
| 语言栈 | 闭源桌面客户端（ChatGPT 应用内的功能，见其帮助页） | **.NET Framework 4.x C# host**（`host/DeepDiveHost.cs`，单文件，仅链 Windows 自带程序集）+ **Node ESM 插件**（`lib/*.js`，零 npm 依赖） |
| 通信协议 | 其自有信令 / 实时媒体链路（帮助页未公开协议细节） | **自定义 NDJSON over stdio**：`{"id","cmd","args"}` / `{"id","ok","result"\|"error"}`，事件行没有 `id`。协议全文见 [architecture.md](architecture.md) |
| 共享代码 | — | **无**：本仓库没有从 Skydive 或任何 OpenAI 仓库复制的代码、片段、注释或资源 |
| 上游依赖 | — | **无**：不依赖 `skydive` / `openai-skydive` 相关包，不依赖任何 OpenAI SDK，也不复用它的接口名（`computer.press`、`send_result` 之类一律不使用） |
| 接口命名 | 其自有工具与接口 | 自定义：`deepdive_look` / `deepdive_act` / `deepdive_wait` / `deepdive_arm`，host 命令 `hello` / `look` / `act` / `wait` / `arm` / `disarm` / `ping` / `quit` |
| 授权模型 | 操作系统权限（屏幕录制 / 辅助功能）+ 账号与套餐 | 安装授权（DSH profile）+ 运行期 arm 状态机（TTL + Ctrl+Alt+Q） |

一句话：**同构的是「行为」，异构的是「实现」**——同样的使用节奏（看屏 → 动手 → 等变化 → 再看），完全不同的语言栈、协议与授权方式。

## 4. 这份对照表怎么维护

对照表只写对方**公开页面上写明的行为**。对方的帮助页改了，这一列就跟着改；本项目单方面的能力变化只动 DeepDive 列。新增能力时：

1. 先在 [SPEC.md](../SPEC.md) 里落字段（协议 / 参数 / 返回），
2. 再回来补这一行对照，
3. 最后在 README 的特性列表里加一条。

命名上永远只说「Skydive 这么做 / DeepDive 这么做」，本项目也不起任何暗示同源的名字，也不引用对方的协议名作为字段名。
