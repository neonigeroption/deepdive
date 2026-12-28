# DeepDive · DeepSeek 版 Skydive

给 DeepSeek Harness (DSH) 的 agent 装上**看见屏幕 + 自己的鼠标键盘**：实时看屏、边说边动、随时能停。

[English](README.en.md) · [架构](docs/architecture.md) · [Skydive 功能对照](docs/skydive-parity.md) · [参与开发](CONTRIBUTING.md) · [MIT](LICENSE)

## 为什么

Skydive 是 ChatGPT 桌面端里的电脑操作代理：实时看屏、边说边动、按 **Stop** 立刻停手。
DeepDive 把同样的能力搬进 DeepSeek Harness —— **功能同构、代码异构**。

本仓库全部原创：不包含、不读取、也不依赖 Skydive / `openai-skydive` 的任何代码、协议、接口或命名（`computer.press`、`send_result` 这类一律没有）。

## 前置条件

| 项 | 要求 |
| --- | --- |
| 系统 | Windows 10 / 11（原生 host 只实现了 Windows 这一侧） |
| Node | >= 20，ESM，零 npm 依赖 |
| 编译器 | .NET Framework 4.x 的 `csc.exe`（Windows 自带，无需额外 SDK） |
| DSH | >= 0.2.0-0，并且要有一个可用的 profile（示例用 `desktop`） |

## 特性

- **常驻原生 host** —— 一个 Win32 `BitBlt` 截图 + `SendInput` 键鼠的 C# 小程序，约 26 KB，用系统自带 `csc.exe` 编译，无 SDK、无 NuGet、无 npm 依赖。
- **`deepdive_look`** —— 截图即所见：一次调用拿到屏幕 JPEG（缩到 `max_width` 内）+ 屏幕/图像尺寸、坐标换算 `scaleX`/`scaleY`、光标位置、前台窗口标题。
- **`deepdive_act`** —— 批量动作：`move` / `click` / `drag` / `scroll` / `type` / `key` / `wait`，一次最多 64 条，带 `dry_run` 干跑校验。
- **`deepdive_wait`** —— 等界面变化，省 token：不重新编码 JPEG，只按 96 px 宽采样做像素差分，变化够了就返回。
- **`deepdive_arm`** —— 双保险：动作前必须 arm，arm 带 TTL（默认 120 s），全局急停键 **Ctrl+Alt+Q** 立即解除。
- **图像坐标自动换算** —— 模型只读图上的坐标（`unit: "image"`），插件用最近一次 look 的 `screen` + 图像尺寸换回屏幕像素。
- **`skip_if_unchanged`** —— 增量的截图：画面没变就只回文字摘要，不重复铺图像。
- **零第三方依赖** —— Node ESM（`node --test` 自带测试），host 只链 Windows 自带的 .NET Framework 程序集。

## Skydive 手感（overlay）

`deepdive overlay` 是 DeepDive 的**人用前端**：一个常驻的桌面小条，用法节奏跟 Skydive 一致。

![DeepDive Overlay 悬浮条](assets/overlay.png)

![语音聆听态：I'm all ears… + 6 根音量柱 + 胶囊底边辉光](assets/voice.png)

![输出卡（✓ 完成: … 与 ×）与展开的「输出」转录卡](assets/transcript.png)

| 你做的 | 它做的 |
| --- | --- |
| 按 **Ctrl+Alt+Space**（主热键；微软拼音占着 Ctrl+Space 时用它） | 屏幕顶部中央弹出命令条（560×56 胶囊 + 40 高状态药丸，置顶、无边框、不进任务栏），输入框已聚焦；再按收起。Ctrl+Space 没被占用时也一并注册 |
| 打字（或按 🎙 说话）后回车 | **立刻开始看图动手**：每步截一张屏 → 模型回 JSON → 按动作清单动手 → 再截一张，循环到 `done:true` |
| 它干活的时候 | 屏幕上多一支 **Skydive 样式的它自己的鼠标**：210×64 逐像素透明小窗，无尾 `#4D6BFA` 蓝指针 + 白色描边 + 光晕，旁边一枚 `DeepDive` 名牌胶囊；任务开始出现，每个动作点用 0.28 s ease-in-out 滑过去，最后一次动作 3.5 s 后 / 任务结束 1.8 s 后隐去。**普通点击不再移动你的物理鼠标** |
| 它怎么点 | 优先 UIA 模式（`Invoke` / `Toggle` / `SelectionItem` / `Expand`，文本框 `SetFocus`）→ 其次 `PostMessage` 鼠标消息 → 都不行才短暂借用真实指针（`SetCursorPos` + `SendInput`）并立刻还原；结果串带 `[uia\|post\|real]`。`move` 只动 overlay 自己的指针，`scroll` / `drag` 也先走 `PostMessage` |
| 它按控件办事 | 每步除了截图还收到前台窗口的**控件树摘要**（≤40 行）：于是能按名字点按钮、往输入框填值、把窗口拉到前台、开程序、贴一段文本 |
| 它干活时再敲一句 | 那句话作为「用户补充」注入**下一步**（`用户补充: …`），不用等它停下 |
| 按 **Esc** | 一次一层：**聆听中 → 停聆听；任务在跑 → 停任务；输出卡展开 → 收起；否则 → 收起面板**。全局急停是 **Ctrl+Alt+Q** / **Ctrl+Alt+Esc**（两条并列的别名，停聆听也停任务）；**停止**钮同理 |
| 你一动鼠标 | 它**暂停**，状态行显示「已暂停（检测到你动了鼠标）」，等你手停 700 ms 再继续（判据是你自己是否在动，不是光标停在哪） |
| 缩放 / 挪位置 | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` 在 0.7–1.6 缩放整个面板；按住背景可拖动，位置与缩放分别记在 `%USERPROFILE%\.deepdive\overlay-pos.txt` / `overlay-scale.txt` |
| 它说完了 | 状态行变成**输出卡**：`✓ 完成: <它的一句话总结>` + 右侧一枚 **40 圆 `×`**；点 `×` 收起本次输出，点**胶囊主体**展开「`输出`」转录卡（最多 230 高，最近 200 行 `思考:` / `→ 动作结果`），再点收起 |

![DeepDive 自己的鼠标：无尾蓝色指针 + DeepDive 名牌](assets/cursor.png)

```powershell
node bin/deepdive.mjs overlay                                   # 启动（缺 exe 或源码更新会先编一次，约 1 秒）
node bin/deepdive.mjs overlay --check                           # 只打印解析后的配置 JSON（API key 打码），不开窗
node bin/deepdive.mjs overlay --model deepseek-v4.1-flash       # 换模型；另有 --hotkey ctrl+alt+space、--max-width N
.\overlay\bin\DeepDiveOverlay.exe --voice                        # 启动即进聆听态（--voice 是 exe 自己的 flag）
```

**overlay 0.6.0 新增**：

- **语音聆听态** —— 点 🎙（或 `--voice`）进入聆听：录入行左边 `I'm all ears…`（17pt semibold）、中间实时识别片段（16pt，满 12 字就只留最新的 11 字）、右边 **6 根音量柱**（3.5 DIP 宽、间距 3、围绕中线 **4–26 DIP** 高：`breath = 0.14 + 0.14·(0.5+0.5·sin(2.2t+0.8i))`、`ripple = 0.5+0.5·sin(6t+1.1i)`、`loud = max(0,(sample−0.12)/0.88)`、`v = min(1, breath + loud·profile[i]·(0.7+0.3·ripple))`、`h = 4 + 22·v`，`profile = 0.55 / 0.85 / 1.0 / 0.92 / 0.72 / 0.5`）；`sample` 来自 `AudioLevelUpdated` 的 0–100 → 0–1，带 **0.12 s 缓出**。胶囊底边有一条主题色**声音辉光**（`min(1, level×15.5/12)`，裁剪在胶囊内）。识别走 `DictationGrammar` + `RecognizeAsync(Multiple)`：`SpeechHypothesized` 更新片段，`SpeechRecognized` 拿最终结果直接提交（任务在跑就按 `用户补充` 排队）；**边听边开工**——片段 ≥2 字且连续 **1.2 s** 没变，就直接当任务提交并退出聆听。
- **输出卡（状态药丸）+ 转录** —— 40 高药丸本身就是输出卡：阶段符号 **`✦`** 运行 / **`⇥`** 排队 / **`⚠`** 失败 / **`✓`** 完成；运行中文字白 0.45 加一道 96 DIP 白带，每 **1.8 s** 从左扫到右。跑完右侧多一枚 **40 圆 `×`**（点它收起本次输出回到 idle 行）；**点胶囊主体**展开「`输出`」转录卡（面板向下 **+300 DIP**，卡片 ≤**230** 高，顶边与水平中心不动，自动滚到最新）——转录来自循环流水：每步 `思考: <thought≤140>` 加每条 `→ <动作结果≤110>`，保留最近 **200 行**。任务结束后输出卡一直留着，直到点 `×` 或下一次任务开始。
- **Esc 的层级** —— **聆听中 → 停聆听；任务在跑 → 停任务；输出卡展开 → 收起；否则 → 收起面板**。新增与 Ctrl+Alt+Q 并列的全局急停别名 **Ctrl+Alt+Esc**（两者都先停聆听、再停任务）。
- **两个信息动作** —— `{"type":"clipboard_get"}`（STA 线程读剪贴板文本，换行折成空格，≤2000 字符 → `clipboard_get: <text>`）与 `{"type":"list_windows"}`（最多 15 个可见顶层窗口标题 → `list_windows: a | b | c`）；这两个动作读回来的信息会以 **`上一步结果: …`**（≤1200 字符）写进**下一步**的说明里（同一轮多个结果用 `；` 串起来）。

**overlay 0.5.0 新增**：

- **Skydive 样式游标伴随窗** —— 210×64 DIP、`UpdateLayeredWindow` 逐像素透明的置顶点击穿透窗（`WS_EX_TRANSPARENT|WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW`）：自定义无尾蓝色指针（DeepSeek 色 `#4D6BFA`，白边 0.62 α、黑色阴影 + 主题色 glow + 两团柔光）、`DeepDive` 圆角名牌；尖端在窗口 `(9,9)`，按 `(9,9)` 对齐目标点，0.28 s ease-in-out 滑行；最后一次动作 3.5 s、任务结束 1.8 s 后隐藏。
- **真正独立的指针** —— `VirtualClick` 三级：UI Automation `FromPoint` 的 `Invoke` / `Toggle` / `SelectionItem` / `Expand`（Edit / Document 走 `SetFocus`）→ `PostMessage` 鼠标消息（`WM_MOUSEMOVE` → down/up → `WM_MOUSEMOVE`，双击用 `DBLCLK`）→ 最后才短暂 `SetCursorPos` + `SendInput` 并立刻还原。`move` 不再碰系统光标；`scroll` / `drag` 先试 `PostMessage`；暂停判据是「用户在动鼠标 → 等 700 ms 静止」。
- **Skydive 同款命令条** —— 560×56 胶囊（圆角 28、`#272727` 深玻璃），caption `新任务` / `给正在跑的任务补充`，占位 `Tell DeepDive what to do`，17pt 输入、38 圆麦克风钮、38 白圆停止钮（中心黑色圆角方块），下方 40 高状态药丸；顶部居中、距工作区顶 24 DIP、可拖动记忆位置，`Ctrl+=` / `Ctrl+-` / `Ctrl+0` 缩放 0.7–1.6 并记忆。
- **热键** —— 主热键 **Ctrl+Alt+Space**（微软拼音占用 Ctrl+Space），Ctrl+Space 空闲时同时注册；`--hotkey` 覆盖；`Ctrl+N` 清空输入；`Esc` 停任务 / 收起空闲条。
- **健壮性** —— 动作失败反馈为 `动作 X 失败: …`（不中止），连续 3 步失败才停；`focus_window` 找不到窗口时列出当前可见窗口标题；新增 `--act <file.json>` 用同一套动作执行路径跑动作数组（不调模型、不开窗，逐条打印 `ok:` / `fail:`）。

**0.4.0 起已有**：

- **UI Automation** —— 每步多一段前台窗口的控件树摘要（ControlType / Name / 屏幕矩形，最多 40 行、1600 字符）；新增 5 个动作：`click_text`（按名字/角色找控件再点）、`set_text`（`ValuePattern` 填值，不支持就 Ctrl+A + 逐字输入）、`focus_window`（还原 + 置前）、`launch`（`Process.Start`，失败退 Win+R）、`paste`（STA 线程剪贴板 + Ctrl+V）。
- **Action speed** —— `DEEPDIVE_ACTION_SPEED=deliberate|balanced|fast`（默认 `balanced`）：动作之间停顿 180 / 80 / 25 ms，click 的 down→up 40 / 15 / 5 ms。
- **自定义指令** —— `%USERPROFILE%\.deepdive\instructions.md`（UTF-8，≤2000 字符），**每次任务开始时重读**并追加到 system prompt 末尾。
- **调试** —— `--uia-dump <file>` 只把前台窗口的 UI 摘要写成 JSON（`{"window":…,"lines":[…]}`，不截屏、不调模型）；`--print-config` 的 JSON 里多出 `action_speed` 与 `instructions_path`。

```powershell
# 只导控件树看它认得出什么，不发一次模型请求
.\overlay\bin\DeepDiveOverlay.exe --uia-dump ui.json

# 不开窗、不调模型，用同一套动作路径跑一个动作数组（屏幕像素）
.\overlay\bin\DeepDiveOverlay.exe --act actions.json
```

**这就是默认的前端。** 跟 Skydive 的用法一致：按热键唤出、说完就动、随时补一句、随时停、你一动手它就暂停。
**DSH 工具（`deepdive_look` / `deepdive_act` / `deepdive_wait` / `deepdive_arm`）是给 agent 用的编程接口，overlay 是给人用的那条路。**
两者共用同一份 DSH 凭据（`opencode-go` 的 `baseURL` + API key）：overlay 直接 `POST {baseURL}/chat/completions`，不经过 DSH 会话。

窗口、热键表、循环协议（模型回的 JSON）、**游标伴随窗与独立指针（0.5.0）**、**语音聆听态 / 输出卡与转录 / Esc 层级 / 信息动作（0.6.0）**、命令条度量、UI Automation、动作速度 / 自定义指令、暂停与急停、配置解析顺序与限制见 [docs/overlay.md](docs/overlay.md)。
overlay 的代码同样全部是本仓库原创，不含 Skydive 的任何代码（见 [docs/skydive-parity.md](docs/skydive-parity.md)）。

## 游戏搭档（DeepDive.Game · 6.3astra 版融合）

除了通用桌面 overlay，本仓库还并入了 **6.3astra（GPT-6.3 Astra / Codex）那版做的《酒鬼女神的酒诡》专用搭子**，在同一套 DSH 凭据下融合两侧优点：

| 来自 6.3astra 版 | 来自 DeepSeek 版（overlay） | 融合后 |
| --- | --- | --- |
| 窗口内虚拟指针（`AimMarker`，245 ms 行程，蓝紫渐变指针 + 气泡） | Skydive 风格 cursor companion（210×64 分层窗、0.28 s ease） | 指针只在目标窗口里，**不动系统光标** |
| `GameWindow`：窗口消息发键/点击、前后台重绑 | `VirtualClick`（UIA → PostMessage → 真实输入兜底） | 桌面与游戏都走「不抢鼠标」优先路径 |
| 选杯静帧 `CupInput`（`Still` 冻结画面 + 窗口短暂对位再还原） | 语音聆听态 / 输出卡+转录 / Esc 层级 | 游戏里也能开口下单、看转录 |
| `Fingerprint`（90×50 降采样稳定性判据） | 流式 DeepSeek（`reasoning_effort=off`） | 画面在动就不出手，等动画稳定 |

```powershell
node bin/deepdive.mjs game
```

`game/` 是 6.3astra 版源码（`*.cs` + `build.ps1`，exe 在 `game/bin/`），复用 DSH 的 opencode-go 凭据请求 `deepseek-v4.1-flash`。
细节见 [game/README.md](game/README.md)（含它自己那套本机改动说明）。

## 快速开始

```powershell
# 1. 编译原生 host（首次启动也会自动编译，约 1 秒）
node host/build.mjs

# 2. 自检：平台、csc、host 是否可启动、屏幕/坐标/arm 链路是否通
node bin/deepdive.mjs doctor

# 3. 装进 DSH 的 desktop profile
node bin/deepdive.mjs install --profile desktop

# 4. 桌面小条（Skydive 手感）：启动后按 Ctrl+Alt+Space 唤出，说完它就动手
node bin/deepdive.mjs overlay

# 5. 重启 DSH，然后在对话里说一句：
#    "看一下我的屏幕"
```

`install` 做两件事，和手动执行等价：

```powershell
dsh plugin --profile desktop add link:E:\path\to\deepdive-dsh
# 再把 "dsh-deepdive" 加进 $DSH_HOME/profiles/desktop/package.json 的 dsh.profile.bundles 数组
# （$DSH_HOME 默认 ~/.dsh；`deepdive install` 已把这一步做成幂等的 JSON 追加）
```

首次启动会编译 C# host：`host/bin/DeepDiveHost.exe` 缺失或比 `host/DeepDiveHost.cs` 旧时，插件会同步调用 `csc.exe` 编译一次（约 1 秒），产物被 git 忽略。

## 工具一览

| 工具 | 参数 | 返回（给模型看的） |
| --- | --- | --- |
| `deepdive_look` | `monitor?` `region?` `max_width?`(默认 1280) `quality?`(默认 80) `skip_if_unchanged?` | 文字摘要（look 序号、屏幕→图像尺寸、`scaleX`/`scaleY` 与两条换算公式、光标图上坐标、前台窗口、是否变化、耗时）+ 一张 `image` 附件（`skip_if_unchanged` 且未变时只有文字；`attachments` 服务缺席时改回一行临时文件路径） |
| `deepdive_act` | `actions[]`（模型给 image 坐标）`unit?`=`"image"`\|`"screen"` `dry_run?` | `performed`、逐条成败与可读错误（`not_armed` 会提示先 `deepdive_arm`）、动作后光标（屏幕 + 图上坐标）、`armed`、耗时 |
| `deepdive_wait` | `timeout_ms?`(默认 8000) `interval_ms?`(默认 120) `min_changed_percent?`(默认 0.4) `region?` `monitor?` | 是否变了、等了多久、变化百分比 |
| `deepdive_arm` | `armed?`(默认 `true`) `ttl_ms?`(默认 120000) | `armed` / `ttl_ms` / `hotkey` / 剩余毫秒 |

`deepdive_look` 的摘要里必带坐标换算，而且是两轴分开印的：

```
screen_x = screen.x + image_x × scaleX     scaleX = screen.w / image.w
screen_y = screen.y + image_y × scaleY     scaleY = screen.h / image.h
```

（host 回的 `scale` 就是 `scaleX`；图像高度是取整过的，纵向比例另算才不会攒偏差。）截图、点击、拖拽全部走同一套映射，映射按 look 保存，换 region/窗口就重新看一次。

## 一次典型对话

| 谁 | 说了 / 做了什么 |
| --- | --- |
| 你 | 看一下我的屏幕 |
| agent | `deepdive_look` → 拿到 JPEG 与 `scaleX`/`scaleY`，按图回答 |
| 你 | 顺手把那个开关打开 |
| agent | `deepdive_arm` → `deepdive_act {dry_run:true}` 校验 → `deepdive_act [{type:"click", x:412, y:236}]` |
| agent | `deepdive_wait`（等界面变化）→ 再 `deepdive_look` 确认 |
| 你 | 中途按一下 **Ctrl+Alt+Q** |
| host | 状态置为未 arm 并推 `{"event":"disarmed","reason":"hotkey"}`，之后每个动作回 `not_armed` |

## 安全模型

| 关卡 | 行为 |
| --- | --- |
| arm 才动手 | 未 arm 时 host 直接回错 `kind: "not_armed"`（一条动作都不执行）；插件会提示先 `deepdive_arm` |
| 全局急停 | **Ctrl+Alt+Q** 立即解除（host 热键线程 50 ms 轮询；只在 armed 时检测，不占全局键位） |
| TTL | 默认 120 s（`ttl_ms` 可设 1000–3600000 ms）；**每次成功的 `act` 自动续期** |
| 到期自动解除 | TTL 到期由 host 解除并推事件 `{"event":"disarmed","reason":"ttl"}`；热键解除 `reason: "hotkey"` |
| 干跑校验 | `deepdive_act {dry_run:true}` 只校验参数结构、不产生任何输入；未 arm 也能跑 |
| host 自己守门 | 就算插件被绕过，host 内部也记着 `armed`，非 `dry_run` 的 `act` 一律先查这一位 |

干跑之外的每一层都是独立判据：插件层换算坐标，host 层查 arm，热键层随时可打断。

## 架构

```mermaid
flowchart LR
  M["模型 / DSH agent"] --> T["DSH 工具<br/>lib/index.js<br/>deepdive_look · act · wait · arm"]
  T --> C["lib/coords.js<br/>图像坐标 ↔ 屏幕坐标"]
  T --> G["lib/guard.js<br/>arm / TTL 状态"]
  T --> B["HostBridge<br/>lib/bridge.js<br/>NDJSON over stdio"]
  B --> H["DeepDiveHost.exe<br/>BitBlt 截图 → JPEG<br/>SendInput 键鼠<br/>像素差分 · 热键线程"]
  H --> S["屏幕 + 键鼠"]
```

一句话链路：模型看 **look 摘要 + 图上坐标** → 插件把坐标换算成屏幕像素 → `act` 走 NDJSON 发给常驻 host → host 在「已 arm」的前提下 `SendInput` → 模型 `wait` 等界面变化，再 `look` 一眼确认。

细节（协议字段表、两条请求的完整生命周期、arm 与 bridge 的状态机、为什么 `wait` 用 96 px 采样）见 [docs/architecture.md](docs/architecture.md)。

## 常见问题

**截图全黑 / 抓不到（`kind: "capture_failed"`）**
锁屏、UAC 提权窗口、安全桌面（登录界面、UAC 确认框）属于另一套桌面，`BitBlt` 抓不到内容。解锁到普通桌面、把要操作的窗口切回前台再 `deepdive_look`。同理，中权限（UIPI）进程的 `SendInput` 敲不进提权窗口。

**路径里有中文或空格行吗**
行。构建与调用全程用 `execFile` + UTF‑8，不拼 shell 字符串，中文目录、带空格目录都按原样传给 `csc.exe`；只要 shell 里自己敲命令时加引号就行。

**多屏怎么指定**
`monitor`：省略或 `-2` = 主屏，`-1` = 虚拟桌面全屏，`>= 0` = `hello` 里 `screens[i]` 的第 i 块。只想看一小块就用 `region: [x, y, w, h]`（**屏幕像素**，会被裁剪进虚拟桌面，至少 8×8）；两者同时给时 `region` 优先。

**动作没生效 / 报 `not_armed`**
先 `deepdive_arm`（默认 120 s）。目标窗口要在前台；`type` 走 `SendInput` unicode，中文可直接输入，`\n` 会回车。

**坐标点歪了**
只用最近一次 `deepdive_look` 的图上坐标；换了 monitor / region / 窗口，`scaleX`/`scaleY` 和映射就变了 —— 重新看一眼再动。

## 开发

```powershell
node --test test/                # 全部单测（Windows 上的集成测试会在非 Windows 平台自行跳过）
node host/build.mjs --force      # 强制重编 host（改了 DeepDiveHost.cs 之后）
node bin/deepdive.mjs --help     # CLI：overlay / doctor / look / act / wait / arm / disarm / bench / install / version
node overlay/build.mjs --force   # 强制重编 overlay（改了 DeepDiveOverlay.cs 之后）
```

想加工具或加动作类型，看 [CONTRIBUTING.md](CONTRIBUTING.md)；数据通路与协议字段看 [docs/architecture.md](docs/architecture.md)。

插件 `apply(ctx, config)` 认三个可选键：`ttlMs`（插件侧 Guard 的默认 TTL，120000）、`exe`（直指 `DeepDiveHost.exe`，留空就现找现编）、`requestTimeoutMs`（桥接默认请求超时，20000）。host 的 stderr 默认回显到进程 stderr，`DEEPDIVE_HOST_LOG=0` 可以关掉；排障时 `node bin/deepdive.mjs doctor` 已经把 node 版本、host 路径/大小、`hello`、屏幕、光标、前台窗口、armed 与热键全打出来了。

仓库结构：

```
package.json                dsh 插件清单（dsh.bundle.patch → cordis.patch.yml）
cordis.patch.yml            进 profile 名单的那一行
lib/index.js                DSH 插件：4 个工具 + systemPrompt 引导段
lib/bridge.js               插件 ↔ host 的 NDJSON RPC 客户端
lib/coords.js               图像 ↔ 屏幕坐标换算（纯函数）
lib/guard.js                arm / TTL 状态（纯函数）
lib/pathing.js              定位 host、缺失时触发编译
bin/deepdive.mjs            独立 CLI（overlay/doctor/look/act/wait/arm/disarm/bench/install）
host/DeepDiveHost.cs        C# 常驻 host
host/build.mjs              csc 编译脚本
host/bin/DeepDiveHost.exe   编译产物（git 忽略）
overlay/DeepDiveOverlay.cs  C# 桌面小条（Skydive 手感的人用前端）
overlay/build.mjs           csc 编译脚本（buildOverlay）
test/*.test.mjs             node --test
docs/                       架构、overlay 与 Skydive 功能对照
```

## Known limitations

- **Windows only**：native host 依赖 .NET Framework 4.x 的 `csc.exe` 与 Win32 API。
- **不录屏、不回放**：DeepDive 只做「看一眼 + 动手」，不产出 GIF/MP4，也没有录像回放。
- **语音是 best-effort**：overlay 的 🎙 用 Windows 自带的 `System.Speech`（zh-CN 优先，否则默认设备语言），没有可用识别器时状态行提示「本机没有可用的语音识别」；0.6.0 起有聆听态 UI（`I'm all ears…` + 6 根音量柱 + 底边辉光），识别片段 ≥2 字稳定 1.2 s 会自动开工，`--voice` 启动即进聆听态。DSH 工具侧（`look`/`act`/`wait`/`arm`）不碰麦克风，说话仍可以交给 DSH 自己的语音输入。
- **UIA 只看前台窗口**：控件树摘要封顶 40 行 / 1600 字符、最多遍历 400 个 descendant，超了截断（`…（已截断）`）；UIA 读不到就只留一行 `[UI] (不可用: …)`。画布、自绘界面、游戏 UI 里没有带名字的控件，只能回到像素坐标。
- **独立指针的三级路径**：UIA 模式只覆盖普通的左键单击，右键 / 多击 / 控件不支持时落到 `PostMessage`，窗口消息也不接受时才短暂借用真实指针并立刻还原。
- **命令条主题固定**：DeepSeek 蓝 `#4D6BFA`，无主题 / 皮肤切换；缩放 0.7–1.6、位置可拖动并记忆。
- **零第三方依赖**：不引任何 npm 包，也不引任何非 Windows 自带的程序集。
- **图像会被缩到 `max_width` 以内**（默认 1280）：看图按图、动手按 `scaleX`/`scaleY` 换回屏幕像素。

## 相关链接

- OpenAI Skydive 公开介绍页：[openai.com/index/meet-skydive](https://openai.com/index/meet-skydive/)（仅作背景引用）
- OpenAI 帮助页：[Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)（仅作背景引用）

参数、字段、授权语义全部以 [SPEC.md](SPEC.md) 为准。**本项目与 OpenAI 无任何关联**，Skydive 是 OpenAI 的产品名，这里只在描述里提及。
