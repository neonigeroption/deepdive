# DeepDive Overlay —— Skydive 手感（桌面小条）

`DeepDiveOverlay.exe`（源码 `overlay/DeepDiveOverlay.cs`，用系统自带 `csc.exe` 编译）是 DeepDive 的**人用前端**：
一个常驻、无边框、置顶、不在任务栏出现的 WinForms 小条。它自己截屏、自己问模型、自己 `SendInput` 动鼠标键盘，
用法节奏跟 Skydive 一致：**按热键唤出 → 打字或说话 → 它立刻开始动手 → 你随时补一句 → 随时停 → 你一动鼠标它就暂停**。

DSH 的四个工具（`deepdive_look` / `deepdive_act` / `deepdive_wait` / `deepdive_arm`）是**给 agent 用的编程接口**；
overlay 是**给人用的那条路**。两者互不依赖，但共用同一份 DSH 凭据（见「配置解析」）。全部代码为本仓库原创，不含 Skydive 代码。

## 1. 窗口

| 项 | 值 |
| --- | --- |
| 位置 | 鼠标所在显示器的工作区顶部**居中**（`Screen.FromPoint(GetCursorPos()).WorkingArea`） |
| 尺寸 | 约 560 × 74 px，`FormBorderStyle.None`、`TopMost`、`ShowInTaskbar=false`、`StartPosition=Manual` |
| 主题 | 深色，`BackColor = #0B0F14`，状态行 `#7E8B99` |
| 第一行左 | 状态点 ●：idle 灰 / working 绿（500 ms 定时器轻微脉动）/ paused 琥珀 |
| 第一行中 | 单行 `TextBox`，占位提示 `让 DeepDive 看屏幕并动手…  Enter 开始 · Esc Esc 停止` |
| 第一行右 | `停止` 按钮 + `🎙` 语音按钮（best-effort，见「限制」） |
| 第二行 | 状态行：`就绪 · Ctrl+Space 唤醒` / `思考: <thought ≤110 字> · 第 N 步 · <动作摘要>` / `已暂停（检测到你动了鼠标）` / `完成: <thought>` |

## 2. 热键与输入

| 操作 | 行为 |
| --- | --- |
| **Ctrl+Space**（全局热键，`RegisterHotKey`，`MOD_CONTROL｜MOD_NOREPEAT` + `VK_SPACE`） | 显示 + 激活 + 聚焦输入框 / 再按收起 |
| `--hotkey` | 支持 `ctrl`、`alt`、`shift`、`win` 修饰键 + 键名 `a`–`z`、`0`–`9`、`space`、`f1`–`f12`、`enter` … |
| **Enter**（空闲时） | 用输入框里的文字开一个任务，输入框清空，小条留在原地 |
| **Enter**（任务进行中） | 这句作为 **mid-flight instruction** 排队，下一步以 `用户补充: …` 注入模型，输入框清空 |
| **Esc Esc**（800 ms 内两次，输入框内 + 表单级 `KeyPreview`） | 停止当前任务 |
| **Ctrl+Alt+Q** | 停止当前任务（`GetAsyncKeyState` 50 ms 轮询的表单定时器，与 host 的急停一致） |
| **停止** 按钮 | 停止当前任务 |
| **Alt+F4**（在小条上） | 停止一切并退出 |

## 3. 循环（一次任务）

任务在后台线程跑，一次只跑一个。维度上限：40 步、每步 HTTP 120 s。

**系统提示词**（发给模型的 JSON 契约，中文）：

```
你是 DeepDive，一个能看屏幕、并替用户操作 Windows 电脑的助手（和 Skydive 一样的用法）。
每一步你都会收到一张当前屏幕的截图。请用 JSON 回答，不要输出 JSON 以外的内容：
{"thought": "一句话说明你要做什么", "actions": [ ... ], "done": false}
actions 里每个动作是一个对象，坐标一律是这张截图里的像素坐标（截图尺寸会写在每步说明里）：
  {"type":"move","x":1,"y":2}
  {"type":"click","x":1,"y":2,"button":"left","count":1}
  {"type":"drag","from":{"x":..,"y":..},"to":{"x":..,"y":..},"duration_ms":300}
  {"type":"scroll","x":..,"y":..,"dy":3,"dx":0}
  {"type":"type","text":"你好"}
  {"type":"key","keys":["ctrl","shift","s"]}
  {"type":"wait","ms":500}
一次可以给 0~8 个动作。用 done:true 表示任务完成（最后一轮 actions 可为空）。
看不见的、拿不准的就再看一次：actions 为空、done:false 就会继续下一步。
```

**每一步**：

| # | 步骤 | 细节 |
| --- | --- | --- |
| 1 | 截图 | 截鼠标所在显示器 → GDI `StretchBlt` 缩到 `--max-width`（默认 1280，`HALFTONE`）→ JPEG 质量 80 → base64 |
| 2 | 拼用户消息 | `第 N 步 · 截图 1280×800，对应屏幕 2560×1600（比例 2）` + 排队的 `用户补充: …` + `image_url` |
| 2b | 历史裁剪 | **只保留最新一张截图**：旧的 `image_url` 内容块换成 `{"type":"text","text":"[earlier screenshot omitted]"}`；消息数超过约 40 时保留 system + 最近 12 条 |
| 3 | 请求 | `POST {baseURL}/chat/completions`，`Authorization: Bearer <key>`、`Content-Type: application/json`、有则带 `x-opencode-session`、始终带 `User-Agent: deepdive-overlay`；`max_tokens: 1200` |
| 3b | 解析 | 取 `choices[0].message.content`（空则回退 `reasoning_content`），抽出第一个配平的 `{...}`（容忍 ``` 代码围栏） |
| 3c | 坏回复 | 状态行显示原文，等 800 ms，追加一句「请用 JSON 回答」，继续下一步 |
| 4 | 执行动作 | 按顺序 `SendInput`；**图上坐标 → 屏幕坐标**：`screenX = rect.X + imageX * rect.Width / imageW`（Y 同理） |
| 5 | 状态行 | `思考: …`（截 110 字）· `第 N 步` · 最后一个动作的摘要 |
| 6 | 结束 | `done:true` → `完成: <thought>`；40 步 → `达到步数上限`；网络 / HTTP / JSON 错误 → `出错了: …` 并中止任务（不无限重试） |

模型回的 JSON 长这样（一步，动两次后继续看）：

```json
{"thought": "先把图例拖到右边", "actions": [{"type":"move","x":640,"y":410},{"type":"drag","from":{"x":640,"y":410},"to":{"x":980,"y":410},"duration_ms":300}], "done": false}
```

## 4. 你一动手它就暂停

执行每个动作**之前**检查：物理光标位置与「上一次我们自己放下的位置」相差 **> 4 px**，就认为用户动了鼠标 →
状态行 `已暂停（检测到你动了鼠标）`，之后每 50 ms 轮询一次，**一直等到鼠标静止 700 ms**（或按下停止）才继续。
这跟「停止」是两回事：暂停不丢任务，只是把控制权暂时让回给你。

## 5. 停止路径（都落到同一个 `volatile bool stop`）

| 路径 | 触发 |
| --- | --- |
| **Esc Esc** | 800 ms 内按两次 |
| **Ctrl+Alt+Q** | 全局轮询（50 ms），随时有效，不需要聚焦小条 |
| **停止** 按钮 | 点一下 |
| 关窗 | Alt+F4 → 停任务并退出进程 |

停止会在**下一个动作之前**生效。正在飞的那次 HTTP 请求不中途中断（返回后立刻看 `stop`）；
每步前后的检查点让它最多再等一趟请求。

## 6. 配置解析（与 `lib/llm.js` 同一套顺序）

| 优先级 | 来源 | 键 |
| --- | --- | --- |
| 1 | 命令行 flags | `--model <id>`、`--base-url <url>` |
| 2 | 环境变量 | `DEEPDIVE_API_BASE`、`DEEPDIVE_API_KEY`、`DEEPDIVE_MODEL`、`DEEPDIVE_HOTKEY` |
| 3 | DSH allowance | `$DSH_HOME`（或 `%USERPROFILE%\.dsh`）下的 `credentials.yaml` 里 `OPENCODE_GO_API_KEY: <value>`（去引号）；`profiles\*\cordis.patch.yml` 里 provider 块 `opencode-go:` 的 `baseURL:`（例如 `https://opencode.ai/inference/go/openai/v1`）与可选的 `x-opencode-session:` 头 |
| 4 | 默认值 | model `deepseek-v4.1-flash`、hotkey `ctrl+space` |

`DeepDiveOverlay.exe --print-config <file>` 把解析结果写成 JSON 并退出 0（**不开窗、不调模型、不打网络**），
**API key 只打码输出**（`oc_sk_…(51 chars)` 这种形式，绝不写原始 key）。

## 7. CLI flags

**包装命令**（`bin/deepdive.mjs`，缺 exe 或 exe 比 `.cs` 旧时先调 `overlay/build.mjs` 的 `buildOverlay()` 编一次）：

```
deepdive overlay [--model M] [--hotkey ctrl+space] [--max-width N] [--check]
```

| flag | 作用 |
| --- | --- |
| `--model M` | 传给 exe 的 `--model` |
| `--hotkey K` | 传给 exe 的 `--hotkey`（打印 `按 <热键> 唤出`，默认 `Ctrl+Space`） |
| `--max-width N` | 传给 exe 的 `--max-width`（16–8192） |
| `--check` | 跑 `DeepDiveOverlay.exe --print-config <临时文件>`，把 JSON 打到 stdout，删临时文件，退出 0 |
| （无 `--check`） | 以 `detached` + `stdio:"ignore"` + `unref()` 起 exe，打印 `DeepDive Overlay 已启动 — 按 Ctrl+Space 唤出` 后立刻返回 |
| `overlay --help` | overlay 自己的帮助页 |

**exe 自己的 flags**：

```
DeepDiveOverlay.exe [--model <id>] [--hotkey ctrl+space] [--max-width 1280] [--base-url <url>]
                    [--print-config <file>] [--smoke] [--version]
```

| flag | 作用 |
| --- | --- |
| `--print-config <file>` | 写配置 JSON 后退出 0；不开窗 |
| `--smoke` | 打开真窗口 ~1.5 s 后自动关闭，退出 0（用于冒烟测试） |
| `--version` | 打印版本后退出 0 |
| `--base-url <url>` | 覆盖 `DEEPDIVE_API_BASE` / DSH 的 `baseURL` |

exe 是 `winexe`，控制台输出先 `AttachConsole(-1)` 再写 `Console.Out`：从终端启动时那几行会出现在父终端里。

## 8. 限制

- **Windows only**：WinForms + 系统自带 `csc.exe`（.NET Framework 4.x）。`deepdive overlay` 在非 Windows 平台直接报平台错。
- **语音是 best-effort**：`🎙` 用 `System.Speech.Recognition.SpeechRecognitionEngine`（默认音频设备、`DictationGrammar`，
  zh-CN 优先，否则默认语言）。识别结果落进输入框并提交（任务进行中则作为补充指令）。没有识别器 / 没有麦克风时，
  状态行显示 `本机没有可用的语音识别`，其余功能照常。
- **模型要肯回 JSON**：坏回复不会崩，但会空转一步（等 800 ms 再问）；`deepseek-v4.1-flash` 在 DSH 目录里标的是纯文本，
  实测接受 `image_url`，所以 overlay 可以真的由 DeepSeek 驱动。
- **只保留最新一张截图**：老截图替换成文字占位，省 token；要看更早的画面就重新看。
- **HTTP 不中途取消**：`停止` 在请求返回后立即生效，最多多等一趟（超时 120 s）。
- **步数与时限**：40 步硬上限；每步截图 + 一次 chat completion。
- **不录屏、不回放**：overlay 只做「看一眼 + 动手」，不写 GIF/MP4，也没有时间线回放。
- **窗口尺寸写死**：约 560×74，不提供主题 / 皮肤 / 位置设置。
