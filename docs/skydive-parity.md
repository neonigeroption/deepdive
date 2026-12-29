> Historical design notes. For the current application, see [the desktop guide](overlay.md).

# DeepDive ↔ Skydive：功能同构对照

**DeepDive = DeepSeek 版 Skydive。** 目标是把「看见屏幕 + 自己的鼠标键盘」这套能力搬进 DeepSeek Harness，**功能同构、代码异构**。

本页对照的是 **DeepDive Overlay 0.6.0**（语音聆听 UI、输出卡 + 转录、Esc 层级、Ctrl+Alt+Esc 与两个信息动作是这一版进来的；Skydive 样式游标伴随窗、真正独立的指针、Skydive 同款命令条从 0.5.0 起；「自己的光标」雏形与 UI Automation 从 0.4.0 起）。

Skydive 一列的依据是它的公开介绍页与帮助页（2026-12 读取），只引用它自己公开描述的行为：

- <https://openai.com/index/meet-skydive/>
- <https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows>

Skydive 是 **OpenAI 的产品名**，本项目只在描述里提及，不拿它当本项目的产品名，也不用它的协议名与接口名。

## 1. 功能对照表

| 能力 | Skydive（据其公开帮助页） | DeepDive（本仓库） |
| --- | --- | --- |
| **看屏幕** | 获得授权后可以「看到你屏幕上此刻显示的内容」，必要时指向某个控件，或改用文字回答；也可以把指针 / 绘图 / 便签画到屏幕上 | `deepdive_look`：`BitBlt` 抓 `monitor`/`region`，缩到 `max_width` 以内回一张 JPEG，附上屏幕/图像尺寸、`scale`、光标图上坐标、前台窗口。改画面靠看图，不往屏幕上叠图层 |
| **边说边动**（输入） | 可以**在你话没说完时就开始动手**；语音或打字二选一，麦克风可静音，Mac 上 Cmd+D 切语音/打字 | 两条路：**overlay**（人用）打字或 `🎙` 说话后回车就开始看图动手，干活时可随时补一句（见下方 overlay 一行）；**DSH 工具**（agent 用）在对话进行中就能连续调 `deepdive_look` / `act` / `wait`，不等你说完。工具侧本身不碰麦克风 |
| **自己的光标** | 用它**自己的光标**完成点击与输入；你动鼠标或打字会让它暂停，停手后它可能重新接管指针 | **overlay 0.5.0 起是一支看得见的、真正独立的指针**：210×64 DIP 逐像素透明置顶穿透窗（`UpdateLayeredWindow`，`WS_EX_TRANSPARENT｜WS_EX_NOACTIVATE｜WS_EX_TOOLWINDOW`）画无尾 `#4D6BFA` 蓝色指针（白边 0.62 α、阴影 / glow / 两团柔光）与 `DeepDive` 名牌胶囊；任务开始出现（真实光标右下 36 DIP），每个动作点 0.28 s ease-in-out 滑过去（尖端 `(9,9)` 对齐目标），最后一次动作 3.5 s / 任务结束 1.8 s 后隐藏。**动作不再移动物理鼠标**：`VirtualClick` 走 UIA 模式 → `PostMessage` 鼠标消息 → 最后才短暂 `SetCursorPos` + `SendInput` 并立刻还原（结果带 `uia\|post\|real`）；`move` 只动自己的指针，`scroll` / `drag` 先试 `PostMessage`。你一动鼠标 → 暂停，手停 700 ms 再继续。**DSH 工具侧（`deepdive_act`）没有这支指针**，只有 arm/TTL 与急停键 |
| **会操作电脑 · 读控件树** | 「Skydive 可以**看到你屏幕上此刻显示的内容**」，并在你的应用里**找到控件**（公开帮助页的 Mac 授权说明原文 `…and find the controls in your apps`） | 每步多一段 `[UI]` 摘要：前台窗口（`GetForegroundWindow`）的 UIA 树，`TreeScope.Descendants` + `ControlView`，ControlType 简写 + Name + 屏幕像素矩形 `@x,y wxh`；≤40 行 / ≤1600 字符 / 最多 400 个 descendant，`IsOffscreen=true` 忽略；读不到就是一行 `[UI] (不可用: …)` |
| **会操作电脑 · 按名字点** | 「用它**自己的光标**来改」（`use its own cursor to make the change`），并可以替你完成整个任务 | `click_text`：按 `Name`（包含匹配、不区分大小写）+ 可选 `role`（button/edit/menuitem/tabitem/hyperlink/checkbox/radio…）+ `index`（默认 0）在前台窗口里找控件 → 指针滑到元素中心 → 元素支持 `Invoke/Toggle/SelectionItem/Expand` 就直接用 UIA，否则 `VirtualClick(中心)`（`uia\|post\|real`，§4.2）。找不到时报可读错误，**列出最像的几个候选名** |
| **会操作电脑 · 填值** | 帮助页只写到「替你完成任务」（`carry it out for you`），没公开它怎么填输入框 | `set_text`：按控件名（不给就用当前焦点）找 `Edit` / `Document` → `ValuePattern.SetValue(value)`；不支持 ValuePattern 就聚焦 + Ctrl+A + 逐字输入 `value` |
| **会操作电脑 · 窗口聚焦** | 帮助页未单列 | `focus_window`：标题包含匹配（`Process.MainWindowTitle` 或 `EnumWindows`）→ `ShowWindow(SW_RESTORE=9)` → `SetForegroundWindow` → 等 120 ms |
| **会操作电脑 · 开程序** | 帮助页未单列 | `launch`：`Process.Start(… UseShellExecute = true)`；失败退化成 Win+R → 输入 `target` → Enter（等 350 / 500 ms）。`target` 可以写 `notepad`、`explorer.exe`、`ms-settings:` |
| **会操作电脑 · 粘贴文本** | 帮助页未单列 | `paste`：STA 线程 `Clipboard.SetText(text)` → 发 Ctrl+V |
| **随时停** | **Stop** 结束当前任务（不关 Skydive）；也可以点侧边栏的 **Stop Skydive**；Mac 上 1 秒内按两次 **Esc** | `deepdive_arm {armed:false}` / `disarm` 立刻解除；**Ctrl+Alt+Q** 由 host 热键线程 50 ms 轮询立即解除并推 `disarmed` 事件；TTL 到期自动解除。解除后 host 自己挡住一切非 dry-run 动作；**overlay** 另有 **Esc**（运行中停任务 / 空闲收起面板）、**Ctrl+Alt+Q** 与「停止」按钮，效果相同（见 overlay 一行） |
| **权限与授权** | 依赖**操作系统的授权**：Mac 需要「屏幕录制」与「辅助功能」两项权限（系统设置里逐项开关）；Windows 在 ChatGPT 里按设置提示走。数据侧声明不留存、不训练视频与音频数据 | 依赖**本机安装授权**：`dsh plugin add link:<路径>` 把插件放进 profile；再叠加一层运行期授权（arm）。没有操作系统级权限弹窗，也没有账号/席位门槛。所有数据留在本机，host 不出网 |
| **自定义指令** | 设置里有 **Custom instructions**（例如「用 Apple Mail 处理邮件」）；可改键盘快捷键、动作速度（Deliberate / Balanced / Fast）、模型速度 | 两条路：**工具侧**是一段 `systemPrompt` 引导段（`plugin:deepdive`，order 300）约束行为：先 look 再说话、只用最近一次 look 的 image 坐标、动前先 arm、做完 wait 再 look、拿不准再看一眼；**overlay** 读 `%USERPROFILE%\.deepdive\instructions.md`（UTF-8，≤2000 字符，**每次任务开始时重读**）并追加到 system prompt 末尾。快捷键是 `--hotkey`，动作速度是 `DEEPDIVE_ACTION_SPEED`（见下一行） |
| **动作速度** | Skydive 设置里的 **Action speed**：Deliberate / **Balanced**（默认）/ Fast，控制点击与打字快慢；与 **Model speed** 互不影响 | overlay 的环境变量 `DEEPDIVE_ACTION_SPEED`：`deliberate` / `balanced`（默认）/ `fast` → 动作之间停顿 180 / 80 / 25 ms，click 的 down→up 40 / 15 / 5 ms。模型速度不在 DeepDive 这边（overlay 用 `--model`，工具侧用 DSH 会话的模型） |
| **运行位置** | ChatGPT 桌面端内置（Mac / Windows，侧边栏进入；Mac 需要 macOS 26 及以上），是否可用取决于套餐/席位与地区 | DSH 进程内的 Node ESM 插件（`lib/`）+ 一个本机 C# host 子进程（`host/DeepDiveHost.exe`）。**Windows only**，不需要 ChatGPT，host 也不出网；**overlay** 是另一个独立的 WinForms 进程（`DeepDive.exe`），直连模型 API（见 overlay 一行） |
| **模型** | OpenAI 的模型，设置里可选模型速度（Default / Fastest） | 不绑定模型：**DSH 当前会话用哪个模型，就是哪个模型**驱动这些工具。DeepDive 只出工具，推理归 DSH 会话里的那个模型 |
| **录制** | 帮助页里没有录制 / 回放功能；数据声明里写明不留存视频与音频数据 | **不录屏、不回放、不产出 GIF/MP4**；`look` 只回一帧 JPEG，`wait` 只回 `changed` + `diff_percent` |
| **呼出方式 / 悬浮条 / 边说边动 / 随时补充指令 / 随时 Stop / 你一动手它就暂停** | 快捷键唤出桌面上的小条，说一句或打一句它就开始动手；干活时可以随时插话补充；**Stop** 立刻停手；你动鼠标或打字会让它暂停 | **DeepDive Overlay**（`deepdive overlay`，[overlay.md](overlay.md)）：屏幕顶部**560×56 深玻璃胶囊 + 40 高状态药丸**（圆角 28 / 20，`#272727`，caption `新任务` / `给正在跑的任务补充`，占位 `Tell DeepDive what to do`，17pt 输入、38 麦克风钮、38 白圆停止钮）；**Ctrl+Alt+Space** 主热键（Ctrl+Space 空闲时也注册）唤出 → 打字或按 `🎙` 说话 → 每步截图 + 控件树摘要问模型，UIA / `PostMessage` 动手、自己的蓝色指针跟着动作滑（0.5.0）→ 干活时再敲一句即作为「用户补充」注入下一步 → **Esc** / **Ctrl+Alt+Q** / 「停止」按钮立刻停 → **你一动鼠标它就暂停**，手停 700 ms 再继续。可拖动记忆位置、`Ctrl+=/-/0` 缩放 0.7–1.6；走 DSH 同一份 `opencode-go` 凭据直连模型；语音是 `System.Speech` best-effort（聆听 UI 见下一行） |
| **语音聆听 UI（0.6.0）** | 「语音或打字二选一」、麦克风可静音、Mac 上 Cmd+D 切语音 / 打字（公开页没有描述聆听态的视觉） | 聆听态那一行：左 `I'm all ears…`（17pt semibold）+ 中间实时识别片段（16pt，满 12 字只留最新 11 字）+ 右 **6 根音量柱**（3.5 DIP 宽、间距 3、围绕中线 **4–26 DIP** 高，`breath` 呼吸 0.14–0.28 + `ripple` 涟漪 + `loud` 音量，`AudioLevelUpdated` 的 0–100 经 **0.12 s** 缓出），胶囊**底边**一条主题色辉光（`min(1, level×15.5/12)`，3 层圆角矩形近似、裁剪在胶囊内）。`DictationGrammar` + `RecognizeAsync(Multiple)`；`SpeechHypothesized` 更新片段、`SpeechRecognized` 直接提交；**片段 ≥2 字稳定 1.2 s 就自动开工**（边听边干）；`--voice` 启动即进聆听态；没识别器时状态行 `本机没有可用的语音识别` |
| **输出卡 + 转录（0.6.0）** | 公开页只写到 **Stop** 与任务完成后的交代；输出卡的形态与过程转录没有描述 | 40 高状态药丸**就是输出卡**：阶段符号 **`✦`** 运行 / **`⇥`** 排队·暂停 / **`⚠`** 失败 / **`✓`** 完成；运行中文字白 0.45 加一道 96 DIP 白带每 **1.8 s** 从左扫到右；跑完右侧多一枚 **40 圆 `×`**（点它收起本次输出、回 idle 行）。**点胶囊主体**展开「`输出`」转录卡：面板向下 **+300 DIP**（顶边与水平中心不动）、卡片 ≤**230** DIP 高、清单先算装得下几行再画**最新那一屏**；转录来自循环流水 —— 每步 `思考: <thought≤140>`、每个动作 `→ <结果≤110>`，FIFO 保留 **200 行**；任务结束后输出卡一直留着，直到 `×` 或下一次任务开始 |
| **Esc 的层级（0.6.0）** | Mac 上「1 秒内按两次 Esc」= Stop；帮助页没有描述 Esc 的分层 | 单次 Esc **一次一层**，顺序固定：**聆听中 → 停聆听；任务在跑 → 停任务；输出卡展开 → 收起；否则 → 收起面板**。Esc 走 `ProcessCmdKey`（面板有焦点时生效）；跑完的输出卡在收起面板时保留 |
| **Ctrl+Alt+Esc（0.6.0）** | 帮助页只写 **Stop** 按钮 / 侧边栏 Stop Skydive / Mac 上 1 秒内按两次 Esc | DeepDive 的全局急停是两条并列别名：**Ctrl+Alt+Q** 与 **Ctrl+Alt+Esc**（`RegisterHotKey(MOD_CONTROL\|MOD_ALT)`，占不到键位就静默失败并记在 `overlay-hotkey.txt`）。两者都走 `PanicStop()`：**先停聆听、再停任务**；Ctrl+Alt+Q 另有 50 ms 的 `GetAsyncKeyState` 轮询兜底 |
| **会操作电脑 · 读剪贴板（0.6.0）** | 「找到控件」并替你完成任务；剪贴板读取未公开 | `{"type":"clipboard_get"}`：STA 线程 `Clipboard.ContainsText/GetText`，换行折成空格、两端 Trim，**≤2000 字符** → `clipboard_get: <text>`；结果以 `上一步结果: …`（≤1200 字符）写进下一步的说明里（`--act` 直接打印 `ok: clipboard_get: …`） |
| **会操作电脑 · 列窗口（0.6.0）** | 同上，窗口枚举未公开 | `{"type":"list_windows"}`：`UiAutomation.WindowTitles(15)` → `list_windows: a \| b \| c`，最多 **15** 个可见顶层窗口标题；同一轮多个信息动作的结果用 `；` 串起来，整串 **≤1200 字符** 写进下一步的 `上一步结果: …`（普通 `click` / `type` 的结果不回灌） |

## 2. 能力边界（有意留白的六项）

- **不录屏 / 不回放**：DeepDive 只做「看一眼 + 动手」，没有录像、没有时间线回放。
- **语音只在 overlay 里做 best-effort**：`look`/`act`/`wait`/`arm` 工具侧不碰麦克风；说话可由 DSH 自己的语音输入或 overlay 的 `🎙`（Windows 自带 `System.Speech`，zh-CN 优先）承担，没有可用识别器时状态行提示「本机没有可用的语音识别」。0.6.0 的聆听态（`I'm all ears…` + 6 根音量柱 + 底边辉光）与「片段 ≥2 字稳定 1.2 s 自动开工」都在这一侧；`--voice` 是 exe 自己的启动 flag。
- **控件级操作靠系统的 UI Automation**：只读**前台窗口**的 `ControlView` 子树，≤40 行 / ≤1600 字符 / ≤400 个 descendant，超了截断；`IsOffscreen` 的元素忽略。画布、自绘界面、游戏里没有带名字的控件，只能回到像素坐标。UIA 读不到时那一段只是一行 `[UI] (不可用: …)`，任务照常继续。
- **独立指针有三级路径**：UIA 模式只覆盖普通左键单击；右键 / 多击 / 控件不支持时落到 `PostMessage`；窗口消息也不接受时才短暂借用真实指针并立刻还原（`real`）。`move` 只动 overlay 自己的指针，**指针只在 overlay**（`deepdive_act` 工具侧没有）。
- **只做 Windows**：这一版只实现 Windows host（`csc.exe` + Win32）；架构上插件层与平台无关，但 host 是纯 Windows。
- **不联网**：`lib/` 与 host 之间只有 stdio 上的 NDJSON，没有 HTTP 客户端。overlay 例外：它按设计直连 DSH 那份 `opencode-go` 的 `baseURL` 调模型。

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

1. 先在 [SPEC.md](../SPEC.md)（工具 / host 协议）或 [overlay/SPEC.md](../overlay/SPEC.md)、[overlay/SPEC2.md](../overlay/SPEC2.md)、[overlay/SPEC3.md](../overlay/SPEC3.md)、[overlay/SPEC4.md](../overlay/SPEC4.md)、[overlay/SPEC5.md](../overlay/SPEC5.md)（overlay 行为）里落字段，
2. 再回来补这一行对照，
3. 最后在 README 的特性列表里加一条。

命名上永远只说「Skydive 这么做 / DeepDive 这么做」，本项目也不起任何暗示同源的名字，也不引用对方的协议名作为字段名。
