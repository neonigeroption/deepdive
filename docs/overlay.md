# DeepDive Overlay —— Skydive 手感（命令条 + 自己的鼠标）

`DeepDiveOverlay.exe`（源码 `overlay/DeepDiveOverlay.cs`，用系统自带 `csc.exe` 编译）是 DeepDive 的**人用前端**：
一个常驻、无边框、置顶、不在任务栏出现的 WinForms 面板。它自己截屏、自己问模型、用**它自己的指针**（0.5.0）动手，
用法节奏跟 Skydive 一致：**按热键唤出 → 打字或说话 → 它立刻开始动手 → 你随时补一句 → 随时停 → 你一动鼠标它就暂停**。

本页对应 **overlay 0.6.0**：语音聆听态（§11）、输出卡与转录（§12）、Esc 的层级（§13）、信息动作与结果回灌（§14），
以及 0.5.0 的 Skydive 样式游标伴随窗 + 真正独立的指针（§4）、Skydive 同款命令条（§1）、新热键（§2）、更稳的失败反馈与 `--act`（§3/§10）。

DSH 的四个工具（`deepdive_look` / `deepdive_act` / `deepdive_wait` / `deepdive_arm`）是**给 agent 用的编程接口**；
overlay 是**给人用的那条路**。两者互不依赖，但共用同一份 DSH 凭据（见「配置解析」）。全部代码为本仓库原创，不含 Skydive 代码。

## 1. 窗口：Skydive 同款命令条（0.5.0）

一个 600 × 136 DIP 的无边框置顶窗口（转录卡展开时 **+300 → 436 DIP**，见 §12），区域是**两个胶囊**（命令条 + 状态药丸）。所有度量都按 `DIP × dpi/96 × zoom` 计算，缩放时左上角不动、字体一起缩。

![DeepDive Overlay 悬浮条](../assets/overlay.png)

| 项 | 值 |
| --- | --- |
| 面板 | 600 × 136 DIP，`FormBorderStyle.None`、`TopMost`、`ShowInTaskbar=false`、`StartPosition=Manual` |
| 位置 | 鼠标所在显示器的工作区顶部**居中**，顶边距 24 DIP；拖动后记住左上角（并夹在虚拟屏幕内） |
| 命令条 | 560 × 56 DIP 胶囊（圆角 28），深玻璃：白 0.16 α 覆 0.78 不透明底（空底上 ≈ `#272727`）；左内边距 22、右内边距 8 |
| caption | 胶囊内左上（x+22、y+4），11pt semibold `#747474`：空闲 `新任务` / 任务中 `给正在跑的任务补充` |
| 输入框 | 位于 x+22、y+24，宽 430 DIP 的单行 `TextBox`；17pt medium 白字，占位符 `Tell DeepDive what to do`（`#686868`），最多 2000 字符 |
| 麦克风钮 | 38 圆（白 0.14 填充 ≈ `#454545`），波形符号，白 15pt；位置 x+464、y+9 |
| 停止钮 | 38 白圆（x+514、y+9），中心 12×12 圆角方块（半径 3）黑 0.85 |
| 状态药丸 | 命令条下方 8 DIP 处，560 × 40 DIP 胶囊（圆角 20），同色深玻璃，16pt semibold；文字左内边距 22。**它就是输出卡**（§12）：阶段符号占左 24 DIP，跑完右侧多 40 圆 `×` |
| 状态文本 | 空闲 `就绪 · Ctrl+Alt+Space`（按当前主热键显示）；运行 `思考: <thought≤110> · 第 N 步 · <动作摘要>`；聆听 `正在听… 说完自动提交`；暂停 `已暂停（检测到你动了鼠标）`；完成 `完成: <thought>`；出错 `出错了: …`。行首另画阶段符号（§12）：运行 `✦` / 排队·暂停 `⇥` / 失败 `⚠` / 完成 `✓` |
| 主题 | 固定 DeepSeek 蓝 `#4D6BFA`（`Tint` 表里预留 teal / pink / amber / sky） |
| 缩放 | `Ctrl+=` / `Ctrl+-` / `Ctrl+0`，0.7–1.6，步进 0.1（整个面板一起缩） |
| 位置记忆 | `%USERPROFILE%\.deepdive\overlay-pos.txt`（`x,y`），拖动松手时写入 |
| 缩放记忆 | `%USERPROFILE%\.deepdive\overlay-scale.txt`（`0.7`–`1.6` 浮点），每次缩放时写入 |

## 2. 热键与输入

| 操作 | 行为 |
| --- | --- |
| **Ctrl+Alt+Space**（主热键，`RegisterHotKey`，`--hotkey` 可覆盖） | 显示 + 激活 + 聚焦输入框 / 再按收起。主热键默认改成它，是因为 Windows 上微软拼音占着 Ctrl+Space |
| **Ctrl+Space**（次热键，`MOD_CONTROL\|MOD_NOREPEAT` + `VK_SPACE`） | 主热键不是 Ctrl+Space 且系统没占用时**同时注册**，同样能唤出 / 收起 |
| `--hotkey` | 覆盖主热键；支持 `ctrl`、`alt`、`shift`、`win` 修饰键 + 键名 `a`–`z`、`0`–`9`、`space`、`f1`–`f12`、`enter` … |
| **Enter**（空闲时） | 用输入框里的文字开一个任务，输入框清空，面板留在原地 |
| **Enter**（任务进行中） | 这句作为 **mid-flight instruction** 排队，下一步以 `用户补充: …` 注入模型，输入框清空 |
| **Esc** | **一次一层**（§13）：聆听中 → 停聆听；任务在跑 → 停任务；输出卡展开 → 收起；否则 → 收起面板 |
| **Ctrl+N** | 清空输入（新任务） |
| **Ctrl+=** / **Ctrl+-** / **Ctrl+0** | 放大 / 缩小 / 缩放复原（0.7–1.6，步进 0.1） |
| **Ctrl+Alt+Q** | 全局急停（`RegisterHotKey(MOD_CONTROL\|MOD_ALT, VK_Q)`）；表单定时器另有 50 ms 的 `GetAsyncKeyState` 轮询作兜底（仅任务在跑时）。两条都只停任务 |
| **Ctrl+Alt+Esc** | 全局急停别名（`RegisterHotKey(MOD_CONTROL\|MOD_ALT, VK_ESCAPE)`，0.6.0）：**先停聆听、再停任务**（`PanicStop`），与 Ctrl+Alt+Q 并列 |
| **停止** 按钮 | 聆听中 → 停聆听；否则 → 停任务 |
| **Alt+F4**（在面板上） | 停止一切并退出 |

热键注册结果写在 `%USERPROFILE%\.deepdive\overlay-hotkey.txt`（`<热键>=ok|fail:<Win32 错误>`、`ctrl+space=ok|fail`、`ctrl+alt+q=ok|fail`、`ctrl+alt+esc=ok|fail`），排障时看一眼即可。

## 3. 循环（一次任务）

任务在后台线程跑，一次只跑一个。维度上限：40 步、每步 HTTP 120 s。

**系统提示词**（发给模型的 JSON 契约，中文；下面是基本骨架，动作清单另见 §5）：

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
  {"type":"clipboard_get"}
  {"type":"list_windows"}
  {"type":"wait","ms":500}
一次可以给 0~8 个动作。用 done:true 表示任务完成（最后一轮 actions 可为空）。
clipboard_get 读当前剪贴板文本、list_windows 列当前可见窗口标题，两者的结果会以「上一步结果: …」写进下一步的说明里。
看不见的、拿不准的就再看一次：actions 为空、done:false 就会继续下一步。
```

**每一步**：

| # | 步骤 | 细节 |
| --- | --- | --- |
| 1 | 截图 | 截鼠标所在显示器 → GDI `StretchBlt` 缩到 `--max-width`（默认 1280，`HALFTONE`）→ JPEG 质量 80 → base64 |
| 2 | 拼用户消息 | `第 N 步 · 截图 1280×800，对应屏幕 2560×1600（比例 2）` + 排队的 `用户补充: …` + `[UI] …` 控件树摘要（见 §5.1）+ 上一轮信息动作的结果 `上一步结果: …`（≤1200 字符，见 §14）+ `image_url` |
| 2b | 历史裁剪 | **只保留最新一张截图**：旧的 `image_url` 内容块换成 `{"type":"text","text":"[earlier screenshot omitted]"}`；消息数超过约 40 时保留 system + 最近 12 条 |
| 2c | UI 摘要 | 前台窗口的 UIA 控件树，最多 40 行 / 1600 字符（ControlType 简写 + Name + 屏幕矩形）；读不到就只有一行 `[UI] (不可用: …)`，本轮照常继续 |
| 3 | 请求 | `POST {baseURL}/chat/completions`，`Authorization: Bearer <key>`、`Content-Type: application/json`、有则带 `x-opencode-session`、始终带 `User-Agent: deepdive-overlay`；`max_tokens: 1200` |
| 3b | 解析 | 取 `choices[0].message.content`（空则回退 `reasoning_content`），抽出第一个配平的 `{...}`（容忍 ``` 代码围栏） |
| 3c | 坏回复 | 状态行显示原文，等 800 ms，追加一句「请用 JSON 回答」，继续下一步 |
| 4 | 执行动作 | 按顺序执行；**图上坐标 → 屏幕坐标**：`screenX = rect.X + imageX * rect.Width / imageW`（Y 同理）。用到坐标的动作先让**自己的指针**滑到目标点（§4.1）；`click` 走 `VirtualClick` 三级路径（1. UIA → 2. `PostMessage` → 3. 短暂借用真实指针并立刻还原），`move` 只动 overlay 自己的指针，`scroll` / `drag` 也先试 `PostMessage`；结果串带 `[uia\|post\|real]`（§4.2）。每步的 `思考: …` 与每条 `→ <结果>` 同时写进转录（§12） |
| 5 | 状态行 | 阶段符号 + `思考: …`（截 110 字）· `第 N 步` · 最后一个动作的摘要 |
| 6 | 结束 / 容错 | `done:true` → `完成: <thought>`；40 步 → `达到步数上限`；单个动作失败**不中止**：以「动作 X 失败: …」反馈到下一步让模型改道（`focus_window` 找不到窗口时还会列出当前可见窗口，连续 3 步都有动作失败才停）；网络 / HTTP / JSON 错误 → `出错了: …` 并中止（不无限重试） |

模型回的 JSON 长这样（一步，动两次后继续看）：

```json
{"thought": "先把图例拖到右边", "actions": [{"type":"move","x":640,"y":410},{"type":"drag","from":{"x":640,"y":410},"to":{"x":980,"y":410},"duration_ms":300}], "done": false}
```

## 4. 自己的鼠标（游标伴随窗，0.5.0）

任务跑起来时屏幕上多一支 **Skydive 样式、看得见的**指针，它属于 overlay，不是系统光标。普通点击不再移动你的物理鼠标。

![DeepDive 自己的鼠标：无尾蓝色指针 + DeepDive 名牌](../assets/cursor.png)

### 4.1 伴随窗

| 项 | 值 |
| --- | --- |
| 窗口 | `CursorWindow`：210 × 64 DIP，无边框、`TopMost`、`ShowInTaskbar=false`，扩展样式 `WS_EX_TRANSPARENT｜WS_EX_NOACTIVATE｜WS_EX_TOOLWINDOW｜WS_EX_LAYERED`；高于命令条 |
| 透明 | `UpdateLayeredWindow` + 32bpp ARGB 位图（GDI+ 绘制后整块推上去），逐像素 alpha；点不到、不抢焦点 |
| 指针 | 自定义闭合路径（**不是系统箭头、没有尾巴**）：尖端在窗口 `(9,9)`，水滴形主体半径 10、约 22 × 23 DIP；填充 `#4D6BFA`（顶部原色、底部 0.90），边缘白 0.62 α / 0.75 DIP 线宽 |
| 光晕 | 黑色阴影 `0.45 α / r2.5 / y+1.5`；主题色 glow `0.55 α / r8 / y+4`；指针下方两团柔光椭圆 42×34 @(-4,8) 0.34 α、26×20 @(4,13) 0.68 α |
| 名牌 | `(24,24)` 的圆角胶囊：主题色填充、白字 11pt semibold `DeepDive`，内边距 8×3.5、白描边 0.28 α / 0.6 DIP、黑阴影 0.28 α r3 y+1.5，最宽 168 DIP |
| 主题色 | 默认 DeepSeek `#4D6BFA`（`Tint` 结构体预留 teal 15,153,158 / pink 219,77,143 / amber 219,148,26 / sky 18,148,214） |
| 何时出现 | 任务开始：`BeginRun` 把它放在**真实光标右下 36 DIP**（每次再开任务多偏移 +24 / +28，并夹在虚拟屏幕内）；任务中一直可见（thinking 时停在最后一个点） |
| 怎么走 | `Point(sx, sy)`：0.145 s ease-in-out 滑到动作点；窗口左上角 = 点 − (9,9)（尖端对齐）；只动 overlay 自己的指针 |
| 何时隐藏 | 最后一次动作点之后 3.5 s，或任务结束（`done` / 停止 / 出错）之后 1.8 s；隐藏由独立 STA 线程的 15 ms 定时器执行 |
| 首帧 | 任务开始还没坐标时先停在起始点；`--act` 无头模式默认不显示，`DEEPDIVE_TEST_CURSOR=1` 时照常显示 |

### 4.2 真正独立的指针：三级路径

`VirtualClick(sx, sy, button, count)` 依次尝试，前一级成功就不碰系统光标：

| 级 | 做法 | 结果标记 |
| --- | --- | --- |
| a · UI Automation | `AutomationElement.FromPoint(sx, sy)` 取该点元素 → `InvokePattern.Invoke()` → 否则 `TogglePattern.Toggle()` → `SelectionItemPattern.Select()` → `ExpandCollapsePattern.Expand()`；Edit / Document 且有 `ValuePattern` 时 `SetFocus()`。**只处理左键单击**（`count=1`） | `uia` |
| b · 窗口消息 | `WindowFromPoint` → `ChildWindowFromPointEx`（`CWP_SKIPINVISIBLE｜CWP_SKIPDISABLED｜CWP_SKIPTRANSPARENT`）逐层下钻到最深子窗口 → `ScreenToClient` → `PostMessage`：`WM_MOUSEMOVE` → `WM_LBUTTONDOWN/UP`（右键 / 中键对应 `R/M`）→ `WM_MOUSEMOVE`；多击第二次起用 `WM_LBUTTONDBLCLK`，`wParam` 带 `MK_LBUTTON` | `post` |
| c · 兜底 | 只有 a、b 都不行时：记住真实光标位置 → `SetCursorPos` → `SendInput` 点击 → **`finally` 里立刻 `SetCursorPos` 还原** → `SyncSysCursor` 同步暂停判据 | `real` |

其他动作：

| 动作 | 首选 | 兜底 |
| --- | --- | --- |
| `move` | `VirtualMove`：只移动 overlay 自己的指针（`move 虚拟 (x,y)`） | — |
| `scroll` | 有坐标点时先 `PostMessage` `WM_MOUSEWHEEL` / `WM_MOUSEHWHEEL`（`wParam = (Δ×120)<<16`，`lParam` 屏幕坐标） | `MoveTo` + `ScrollBy`（真实滚轮） |
| `drag` | `PostMessage`：down@from → 10 步 `WM_MOUSEMOVE` → up@to；成功后指针滑到 to | `DragTo`（真实指针逐帧移动） |
| `click_text` | 命中的元素能 `Invoke/Toggle/SelectionItem/Expand` 时直接用 UIA | 否则 `VirtualClick(元素中心)`，结果串带路径 |
| `type` / `paste` / `key` / `set_text` / `focus_window` / `launch` / `wait` | 原样（§5） | — |
| `clipboard_get` / `list_windows` | 只读信息，不碰屏幕与指针（§14） | — |

`click` 的结果串形如 `click 412,236 ×1 [uia]`，`click_text` 形如 `click_text 文件 → MenuItem 文件 @ 402,34 [uia]` —— `uia|post|real` 一眼看出走了哪一级。

## 5. UI Automation：看控件 + 按控件操作（0.4.0 起）

除了像素坐标，overlay 现在还能**读前台窗口的控件树**并按名字 / 角色操作控件 —— 这是「会操作电脑」的那一半。
编译时引 `UIAutomationClient.dll`、`UIAutomationTypes.dll`（`overlay/build.mjs` 找 WPF 目录或 GAC 后加 `/r:`，与 `System.Speech.dll` 同一套找法）。

### 5.1 每轮的 UI 摘要（digest）

每一步的下一条用户消息里（**放在图片说明之后**）自动塞一段紧凑摘要：

```
[UI] 记事本 (notepad, pid=1234)  foreground — 6 controls
  [Window] 记事本
  [TitleBar] 记事本
  [Edit] 文档   @ 12,90 1200x600
  [MenuBar] 应用程序
  [Button] 最小化 @ 123,45 30x30
  ...
```

| 项 | 规则 |
| --- | --- |
| 起点 | `GetForegroundWindow` → `AutomationElement.FromHandle` |
| 遍历 | `TreeScope.Descendants` + `ControlView` |
| 保留谁 | `Name` 非空、`BoundingRectangle` 非空的元素；`IsOffscreen=true` 的忽略；最多读 400 个 descendant |
| 类型简写 | `Button` / `Edit` / `Text` / `Hyperlink` / `MenuItem` / `TabItem` / `CheckBox` / `RadioButton` / `ComboBox` / `ListItem` / `Document` / `Window` / `MenuBar` … |
| 坐标 | **屏幕像素**，写成 `@x,y wxh` |
| 上限 | 最多 **40 行**、总长 **≤ 1600 字符**；超了截断，末尾加 `…（已截断）` |
| 失败 | 整段包 try/catch：读不到就一行 `[UI] (不可用: …)`，这一步照常继续 |

### 5.2 五个新动作

| type | 字段 | 行为 |
| --- | --- | --- |
| `click_text` | `text`（必填，包含匹配、不区分大小写）、`role?`（`button`/`edit`/`menuitem`/`tabitem`/`hyperlink`/`checkbox`/`radio`…）、`index?`（默认 `0`）、`count?` | 在前台窗口的 UIA 树里找 `Name` 包含 `text`（且 `ControlType` 匹配 `role`）的第 `index` 个元素 → 指针滑到元素中心 → 元素支持 `Invoke/Toggle/SelectionItem/Expand` 就直接用 UIA，否则走 `VirtualClick(中心)`（`uia\|post\|real` 三级，§4.2）。找不到就报一条可读错误，**列出最像的几个候选名** |
| `set_text` | `text?`（目标控件名）、`value`（必填） | 找 `Edit` / `Document` 控件（给了 `text` 就按 `Name` 匹配，没给就用 `AutomationElement.FocusedElement`）→ `ValuePattern.SetValue(value)`；不支持 ValuePattern 时退回「聚焦 + Ctrl+A + 逐字输入 `value`」 |
| `focus_window` | `title`（必填，标题包含匹配） | `Process.GetProcesses()` + `MainWindowTitle`，或 P/Invoke `EnumWindows` 找窗口 → `ShowWindow(SW_RESTORE = 9)` → `SetForegroundWindow` → 等 120 ms |
| `launch` | `target`（必填，如 `notepad`、`ms-settings:`、`explorer.exe`） | `Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })`；失败就退化成 Win+R：按 `win+r`，等 350 ms，输入 `target`，Enter，等 500 ms |
| `paste` | `text`（必填） | 在 **STA 线程**上 `Clipboard.SetText(text)`，然后发 Ctrl+V |

（`move` 只动 overlay 自己的指针；`click` / `scroll` / `drag` 按 §4.2 的三级路径走；`clipboard_get` / `list_windows` 是 0.6.0 的两个信息动作，见 §14；未知 `type` 照旧报错。）

**什么时候优先用它们（而不是像素坐标）**：

- 控件有可读名字（按钮文字、菜单项、标签页、输入框的标签）→ `click_text`：不吃截图缩放，窗口挪了位置也照样点中；
- 要往输入框写一段文字 → `set_text`：走 `ValuePattern` 一次写好，不用逐字敲；
- 目标窗口不在前台或被最小化 → 先 `focus_window`，再 `click_text` / `set_text`；
- 要开程序或系统页面 → `launch`（`notepad`、`explorer.exe`、`ms-settings:`）；
- 多行文本、特殊字符，或目标不支持 `ValuePattern` → `paste` 比逐字 `type` 快且准；
- 只有当像素坐标更合适时才回到 `click` / `drag`：**控件名说不清、UIA 树里没有**（画布、自绘界面、游戏 UI），或者摘要被截断看不全。

## 6. 更像 Skydive 的设置（0.4.0 起）

### 6.1 Action speed —— `DEEPDIVE_ACTION_SPEED`

| 值 | 动作之间的停顿 | click 的 down→up |
| --- | --- | --- |
| `deliberate` | 180 ms | 40 ms |
| `balanced`（默认） | 80 ms | 15 ms |
| `fast` | 25 ms | 5 ms |

原来写死的 `Sleep` 也换成这个档位的值（或按比例缩放）。

### 6.2 自定义指令 —— `%USERPROFILE%\.deepdive\instructions.md`

| 项 | 值 |
| --- | --- |
| 路径 | `%USERPROFILE%\.deepdive\instructions.md` |
| 编码 / 上限 | UTF-8，最长 2000 字符 |
| 何时读 | **每次任务开始时重读** —— 改文件就生效，不用重启 overlay |
| 怎么用 | 追加到 system prompt 末尾：`\n\n用户的自定义指令：\n…` |
| 文件不存在 | 什么都不加，行为同以前 |

### 6.3 记住的位置、缩放与热键状态（0.5.0）

| 文件 | 内容 | 何时写 |
| --- | --- | --- |
| `%USERPROFILE%\.deepdive\overlay-pos.txt` | `x,y`（像素） | 每次拖动松手；读取时夹回虚拟屏幕内 |
| `%USERPROFILE%\.deepdive\overlay-scale.txt` | `0.7`–`1.6` 的浮点（如 `1.1`） | 每次 `Ctrl+=` / `Ctrl+-` / `Ctrl+0` |
| `%USERPROFILE%\.deepdive\overlay-hotkey.txt` | `<主热键>=ok\|fail:<Win32 错误>` 与 `ctrl+space=ok\|fail` | 每次创建窗口注册热键时 |

没有位置文件时按「工作区顶部居中、顶边距 24 DIP」摆放；没有缩放文件时为 `1.0`。

## 7. 你一动手它就暂停

执行每个动作**之前** `CheckPause()`：读真实光标位置，与**上一次采样**相比任一分量相差 **> 4 px**，就认为用户动了鼠标 →
状态行 `已暂停（检测到你动了鼠标）`，之后每 50 ms 轮询一次，**一直等到鼠标静止 700 ms**（或按下停止）才继续。
判据是「用户是否在动鼠标」，不再是「光标有没有离开我们放下的位置」。
兜底路径（§4.2 的 `real`）自己挪动真实光标时会把采样同步成新位置（`SyncSysCursor`），不会被误判成用户。
这跟「停止」是两回事：暂停不丢任务，只是把控制权暂时让回给你。

## 8. 停止路径（都落到同一个 `volatile bool stop`）

| 路径 | 触发 |
| --- | --- |
| **Esc** | 分层（§13）：聆听中 → 停聆听；任务在跑 → 停任务；输出卡展开 → 收起；否则 → 收起面板 |
| **Ctrl+Alt+Q** | 全局 `RegisterHotKey`（不受焦点影响），另有 50 ms 轮询兜底 → 停任务 |
| **Ctrl+Alt+Esc** | 全局急停别名（0.6.0）→ `PanicStop`：先停聆听、再停任务 |
| **停止** 按钮 | 聆听中 → 停聆听；否则 → 停任务 |
| 关窗 | Alt+F4 → 停任务并退出进程 |

停止会在**下一个动作之前**生效。正在飞的那次 HTTP 请求不中途中断（返回后立刻看 `stop`）；
每步前后的检查点让它最多再等一趟请求。

## 9. 配置解析（与 `lib/llm.js` 同一套顺序）

| 优先级 | 来源 | 键 |
| --- | --- | --- |
| 1 | 命令行 flags | `--model <id>`、`--base-url <url>` |
| 2 | 环境变量 | `DEEPDIVE_API_BASE`、`DEEPDIVE_API_KEY`、`DEEPDIVE_MODEL`、`DEEPDIVE_HOTKEY` |
| 3 | DSH allowance | `$DSH_HOME`（或 `%USERPROFILE%\.dsh`）下的 `credentials.yaml` 里 `OPENCODE_GO_API_KEY: <value>`（去引号）；`profiles\*\cordis.patch.yml` 里 provider 块 `opencode-go:` 的 `baseURL:`（例如 `https://opencode.ai/inference/go/openai/v1`）与可选的 `x-opencode-session:` 头 |
| 4 | 默认值 | model `deepseek-v4.1-flash`、hotkey `ctrl+alt+space`（主热键；Ctrl+Space 空闲时叠加注册） |

`DeepDiveOverlay.exe --print-config <file>` 把解析结果写成 JSON 并退出 0（**不开窗、不调模型、不打网络**），
**API key 只打码输出**（`oc_sk_…(51 chars)` 这种形式，绝不写原始 key）。

## 10. CLI flags

**包装命令**（`bin/deepdive.mjs`，缺 exe 或 exe 比 `.cs` 旧时先调 `overlay/build.mjs` 的 `buildOverlay()` 编一次）：

```
deepdive overlay [--model M] [--hotkey ctrl+alt+space] [--max-width N] [--check]
```

| flag | 作用 |
| --- | --- |
| `--model M` | 传给 exe 的 `--model` |
| `--hotkey K` | 传给 exe 的 `--hotkey`（打印 `按 <热键> 唤出`；不给时 exe 的主热键是 `Ctrl+Alt+Space`） |
| `--max-width N` | 传给 exe 的 `--max-width`（16–8192） |
| `--check` | 跑 `DeepDiveOverlay.exe --print-config <临时文件>`，把 JSON 打到 stdout，删临时文件，退出 0 |
| （无 `--check`） | 以 `detached` + `stdio:"ignore"` + `unref()` 起 exe，打印 `DeepDive Overlay 已启动` 后立刻返回 |
| `overlay --help` | overlay 自己的帮助页 |

**exe 自己的 flags**：

```
DeepDiveOverlay.exe [--model <id>] [--hotkey ctrl+alt+space] [--max-width 1280] [--base-url <url>]
                    [--print-config <file>] [--uia-dump <file>] [--act <file.json>]
                    [--voice] [--smoke] [--version]
```

| flag | 作用 |
| --- | --- |
| `--print-config <file>` | 写配置 JSON 后退出 0；不开窗。含 `version`、`model`、`base_url`、`hotkey`、`max_width`、`action_speed`、`instructions_path` 等字段，`api_key` 只打码 |
| `--uia-dump <file>` | **调试**：把当前前台窗口的 UI 摘要写成 JSON `{"window":…,"lines":[…],"digest":…}` 到 `<file>` 后退出 0。走的是**同一套 digest 代码**，**不截屏、不调模型** |
| `--act <file.json>` | **调试 / 验收**：读一个动作数组（`[{...}, ...]`，屏幕像素，恒等映射到整个虚拟屏幕），用**同一套 `ExecuteAction`** 逐条执行，每条打印 `ok: <结果>` / `fail: <错误>`，跑完退出 0；**不调模型、不开窗**。参数也可以直接写 JSON 数组文本；`DEEPDIVE_TEST_CURSOR=1` 时游标伴随窗照常显示 |
| `--voice` | **0.6.0**：显示面板后直接进聆听态（与点 🎙 同一个入口 `EnterListening()`）。没有可用识别器时状态行 `本机没有可用的语音识别`，进程照常留着 |
| `--smoke` | 打开真窗口 ~1.5 s 后自动关闭，退出 0（用于冒烟测试） |
| `--version` | 打印版本后退出 0（0.6.0） |
| `--base-url <url>` | 覆盖 `DEEPDIVE_API_BASE` / DSH 的 `baseURL` |

环境变量（exe 侧）：

| 变量 | 作用 |
| --- | --- |
| `DEEPDIVE_TEST_TRANSCRIPT=1` | 不调模型：往转录里塞 6 行假流水（`思考: …` / `→ list_windows → 记事本 \| DeepDive Overlay \| 设置` / `→ clipboard_get → 这是一段测试文本` …）、置成 `✓ 完成: 已读到 3 个窗口` 并**直接展开**转录卡，用来截图核对版式（§12） |

`--act` 跑这两个信息动作时，stdout 逐条打印 `ok: clipboard_get: <text>` / `ok: list_windows: <标题> | <标题> …`（§14）。

```powershell
# 只导控件树，不发一次模型请求（记事本开着的时候）
.\overlay\bin\DeepDiveOverlay.exe --uia-dump ui.json

# 不开窗、不调模型：用同一套动作路径跑一个动作数组，逐条看 ok / fail 与 [uia|post|real]
.\overlay\bin\DeepDiveOverlay.exe --act actions.json
```

exe 是 `winexe`，控制台输出先 `AttachConsole(-1)` 再写 `Console.Out`：从终端启动时那几行会出现在父终端里。

## 11. 语音聆听态（0.6.0）

点 🎙 或给 exe 加 `--voice`，命令条那一行换成 **Skydive 的 listening 行**。

| 项 | 值 |
| --- | --- |
| 进入 | 点 🎙（`ToggleVoice`）或 `DeepDiveOverlay.exe --voice`（`ShowBar()` 后直接 `EnterListening()`） |
| 退出 | Esc、再点 🎙、点停止钮、`SpeechRecognized` 拿到最终结果、或稳定片段自动提交（任一都走 `StopListening()`） |
| 状态行 | `正在听… 说完自动提交` |
| 输入框 | 聆听期间 `TextBox` 与占位符一起隐藏；退出后恢复，输入框为空时占位符回来 |
| 识别器 | `SpeechRecognitionEngine.InstalledRecognizers()` 里优先取 `Culture.Name == "zh-CN"` 的那个，取不到就默认引擎；`SetInputToDefaultAudioDevice()`；`LoadGrammar(new DictationGrammar())`；`RecognizeAsync(RecognizeMode.Multiple)` |
| 没识别器 / 没麦克风 | 状态行 `本机没有可用的语音识别`；不进聆听态，其余功能照旧，进程不崩 |

聆听行的元素（都以胶囊左上角为原点，DIP）：

| 元素 | 度量 |
| --- | --- |
| `I'm all ears…` | x+22、宽 188、高 32 的框，**17pt semibold**，垂直居中，白 242/255（0xF2），`EllipsisCharacter` 截断 |
| 实时识别片段 | x+214、宽 196、高 30 的框，**16pt medium**，白 224/255（0xE0）；**满 12 字就只留最新的 11 字**（前缀 `…`），新的音节始终看得见 |
| 6 根音量柱 | 中心 x+438，围绕胶囊中线居中；每根宽 3.5 DIP、间距 3 DIP（总宽 37.5），圆头，白 0.62 α；高 `h = 4 + 22·v` → **4–26 DIP** |
| 底边辉光 | 胶囊**底边**一条主题色（`Tint.Active`）辉光，裁剪在圆角 28 的胶囊内；用 3 层半透明圆角矩形近似：内缩 6 / 16 / 26 DIP、高 16 / 12 / 8 DIP（各按 2 倍高画在底边上方）、α = `strength × 64 / 46 / 28`；`strength = min(1, level × 15.5 / 12)`，≤0.005 就不画 |

音量柱怎么算（`i` = 0…5，`t` = 窗口启动以来的秒）：

| 变量 | 定义 |
| --- | --- |
| `sample` | `SpeechRecognitionEngine.AudioLevelUpdated` 的 `AudioLevel / 100` → 0–1（事件在自己的线程上，只存值，夹在 0–1） |
| `level` | 30 Hz 的**缓出**：`level ← sample + (level − sample) · e^(−0.033 / 0.12)`，即 **0.12 s** 时间常数，夹在 0–1 |
| `loud` | `max(0, (level − 0.12) / 0.88)`，夹在 0–1 —— 12% 以下当作静音底 |
| `breath` | 每根柱子自己的呼吸：`0.14 + 0.14·(0.5 + 0.5·sin(2.2t + 0.8i))` → 0.14–0.28（**没有声音也在动**） |
| `ripple` | 涟漪：`0.5 + 0.5·sin(6t + 1.1i)` → 0–1 |
| `profile[i]` | `0.55 / 0.85 / 1.0 / 0.92 / 0.72 / 0.5`（中间高、两边低） |
| `v` | `min(1, breath + loud · profile[i] · (0.7 + 0.3·ripple))` |
| `h` | `4 + 22 · v`（DIP） |

提交规则：

| 事件 | 处理 |
| --- | --- |
| `SpeechHypothesized` | 片段文本 Trim → `SetHypothesis`；文本变了就刷新时间戳（不改文本不动时间戳） |
| `SpeechRecognized` | 最终结果 Trim（空串忽略）→ 先 `StopListening()` → 填进输入框并 `Submit()`：空闲 = 开新任务，任务在跑 = 按 `用户补充: …` 排队 |
| 稳定片段自动提交 | 片段长度 **≥2** 且距上一次变化 **≥1200 ms** → 先 `StopListening()`，再按上面同样方式提交（**边听边开工**；麦克风可以再按继续补） |
| Esc / 停止钮 / 再点 🎙 | `StopListening()`：清片段与 level（`sample` 也归零）、`RecognizeAsyncStop()`、恢复输入框与麦克风钮状态 |

## 12. 输出卡与转录（0.6.0）

40 高状态药丸**就是输出卡**，不再只是「一行状态」。

阶段符号（`PhaseGlyph`，占正文左 24 DIP）：

| 阶段 | 符号 | 码位 | 颜色 |
| --- | --- | --- | --- |
| 运行 `PHASE_WORKING` | ✦ | `\u2726` | `#ECECEC` |
| 排队 / 暂停 `PHASE_PAUSED` | ⇥ | `\u21E5` | `#E0B34A` |
| 失败 `PHASE_ERROR` | ⚠ | `\u26A0` | `#FF8E86` |
| 完成 `PHASE_DONE` | ✓ | `\u2713` | `#86E08A` |
| 空闲 `PHASE_IDLE` | （不画） | — | `#9C9C9C` |

| 元素 | 度量 / 行为 |
| --- | --- |
| 运行中微光 | 文字先按白 0.45 画一遍，再在 96 DIP 宽的 clip 矩形里用 0 → 210 α → 0 的三档渐变把同一段文字画第二遍；周期 **1.8 s**，白带从正文左侧外一路扫到右侧外（`phase = frac(now / 1800 ms)`） |
| 关闭圆钮 | 药丸右端 −2 DIP 处的 **40 DIP 圆**（x = 518，同高 40）：白 24 α 圆底 + 白 200 α 的 `×` 字。**只有本次运行结束（`_hasOutput`）才出现**；出现时正文右边界退到 `disc.X − 8` |
| 点 `×` | `DismissOutput()`：`_hasOutput = false`、阶段回 idle、清空转录、收起转录卡、状态行回到 `就绪 · <当前热键>` |
| 点药丸主体 | `ToggleTranscript()`：展开 ⇄ 收起转录卡（转录为空且没有输出时不展开） |
| 展开 | 客户区 136 → **436 DIP（+300）**；顶边与水平中心不动（改完尺寸把 `Top` 写回原值），缩放系数一并作用 |
| 转录卡 | x=20、y=130、宽 560（600−40）、高 **≤230** DIP，圆角 20，深玻璃底 + 白 18 α 描边 |
| 卡片内容 | 顶部内边距 12 DIP 的 12pt 标题 `输出`（白 176/255）；正文 12pt regular、白 216/255，**行高 = 字体高 + 4 DIP**，底部留 10 DIP，整卡按圆角 20 裁剪 |
| 滚动 | 永远画**最新的一屏**：先算装得下几行（`inner / lineH`），再取最后那几行；不需要滚动条，新行进来旧行自然顶上去 |
| 转录来源 | 循环里累计的步骤流水：每步 `思考: <thought≤140>`，每个动作后 `→ <结果≤110>`（失败也记：`→ 动作 X 失败: …`） |
| 行数与生命周期 | FIFO 保留最近 **200 行**（`TRANSCRIPT_MAX_LINES`）；`StartTask` 开始新任务时清空并收起，`DismissOutput` 也清空 |
| 跑完之后 | `finally` 里 `_hasOutput = true`、阶段 = 停止 ? idle : 结束阶段（完成 ✓ / 出错 ⚠）；输出卡**一直留着**，直到点 `×` 或下一次任务开始 |
| 重绘 | 运行中状态行由 30 Hz 定时器每帧重画（微光要动）；展开时转录卡每加一行就整卡重画 |

## 13. Esc 的层级（0.6.0）

单次 Esc 一次只走一层，顺序固定（`ProcessCmdKey` 里的 `if/else if`）：

| # | 当前状态 | Esc 的结果 |
| --- | --- | --- |
| 1 | 聆听中（`_listening`） | `StopListening()`：退出聆听、`RecognizeAsyncStop()`、恢复输入框 |
| 2 | 任务在跑（`_busy`） | `StopTask()`：置 `_stop`，状态行 `已停止`，阶段回 idle（输出卡留下） |
| 3 | 输出卡展开（`_expanded`） | `SetExpanded(false)`：面板缩回 136 DIP，顶边不动 |
| 4 | 其余（空闲、或只有输出卡没展开） | `HideBar()`：收起面板（任务与输出卡都保留） |

| 相关键 | 行为 |
| --- | --- |
| **Ctrl+Alt+Esc** | 全局急停别名（`HOTKEY_ID4`，`RegisterHotKey(MOD_CONTROL\|MOD_ALT\|MOD_NOREPEAT, VK_ESCAPE)`）→ `PanicStop()`：先停聆听、再停任务。与 Ctrl+Alt+Q 并列，占不到键位就静默失败（结果写在 `overlay-hotkey.txt` 的 `ctrl+alt+esc=` 行） |
| **Ctrl+Alt+Q** | 同一个 `PanicStop()`（`HOTKEY_ID3`），另有 50 ms 的 `GetAsyncKeyState` 轮询兜底（仅任务在跑时） |
| Esc 到达条件 | Esc 走 `ProcessCmdKey`，**面板有焦点**才收得到；焦点不在面板时用上面两个全局急停键 |
| 旧写法 | 0.5.0 文档里的 `Esc Esc` 停任务别名已由这四层取代，单次 Esc 就是完整语义 |

## 14. 两个信息动作与结果回灌（0.6.0）

| type | 字段 | 做法 | 结果串 | 上限 |
| --- | --- | --- | --- | --- |
| `clipboard_get` | 无 | **STA 线程** `Clipboard.ContainsText()` → `GetText()` | `clipboard_get: <text>` | 文本 ≤**2000** 字符；`\r\n` / `\r` / `\n` 各折成一个空格，两端 Trim；空剪贴板 → `clipboard_get: `（冒号后为空） |
| `list_windows` | 无 | `UiAutomation.WindowTitles(15)`：当前可见顶层窗口的标题，按 `EnumWindows` 顺序 | `list_windows: a \| b \| c` | 最多 **15** 个标题，用 ` \| ` 连接 |

结果怎么回到模型（**不让模型自己猜**）：

| 规则 | 值 |
| --- | --- |
| 收集 | 每步动作循环里，`IsInfoAction(type)`（就是上面两个）**成功**的结果追加进 `infoNotes`；同一轮多个用 `；` 连接 |
| 位置 | 拼进**下一轮**用户消息的末尾，紧跟 `用户补充:` / `[UI]` 摘要 / 失败提示之后：`\n上一步结果: <…>` |
| 截断 | 整串 **≤1200 字符**（`Trunc(infoNote, 1200)`） |
| 失败 | 抛异常的动作**不进** `infoNotes`，仍走原有的失败反馈 `上一步有动作失败: …`（下一步消息里） |
| 其它动作 | `click` / `type` / `move` / `wait` 等的结果**不**回灌 —— 它们只进状态行与转录（§12） |
| 提示词 | 两个动作与「结果会以 `上一步结果: …` 写进下一步」都写进了 system prompt（§3） |
| `--act` 验收 | 同一套 `ExecuteAction`：`[{"type":"clipboard_get"},{"type":"list_windows"}]` → stdout 依次 `ok: clipboard_get: …` 与 `ok: list_windows: 标题 \| 标题 …` |

## 15. 限制

- **Windows only**：WinForms + 系统自带 `csc.exe`（.NET Framework 4.x）。`deepdive overlay` 在非 Windows 平台直接报平台错。
- **语音是 best-effort**：`🎙` 用 `System.Speech.Recognition.SpeechRecognitionEngine`（默认音频设备、`DictationGrammar`，
  zh-CN 优先，否则默认语言）。识别结果落进输入框并提交（任务进行中则作为补充指令）。没有识别器 / 没有麦克风时，
  状态行显示 `本机没有可用的语音识别`，其余功能照常。聆听态（§11）的片段只在最后 11 字里看最新音节（满 12 字截头），
  稳定 1.2 s 即自动提交 —— 想再改口就再按 🎙。
- **音量柱是节拍计**：`breath` 基线一直在动（没声音也有 4–6.4 DIP 高），只有 `AudioLevelUpdated` 才会把柱子抬高；
  0.12 s 缓出让柱子跟不上极短的爆音。底边辉光是 3 层半透明圆角矩形的近似，不是真模糊。
- **转录只有一屏**：转录卡 ≤230 DIP，先算装得下几行再画最后那几行（无滚动条）；200 行是 FIFO 上限；
  点 `×` 或开新任务即清空，不落盘也没有历史回看。
- **Esc 要面板有焦点**：Esc 走 `ProcessCmdKey`，焦点在别的窗口时收不到；那时用全局的 **Ctrl+Alt+Esc** / **Ctrl+Alt+Q**。
- **`--voice` 是 exe 自己的 flag**：`deepdive overlay` 包装命令只转发 `--model` / `--hotkey` / `--max-width` / `--check`，
  要 `--voice` 就直接起 `.\overlay\bin\DeepDiveOverlay.exe --voice`。
- **信息动作只回灌一轮**：`上一步结果: …` 只出现在紧接着的下一步（用过就置空）；两个动作本身不碰屏幕，
  剪贴板文本 2000 字符 / 窗口标题 15 个是硬上限。
- **模型要肯回 JSON**：坏回复不会崩，但会空转一步（等 800 ms 再问）；`deepseek-v4.1-flash` 在 DSH 目录里标的是纯文本，
  实测接受 `image_url`，所以 overlay 可以真的由 DeepSeek 驱动。
- **只保留最新一张截图**：老截图替换成文字占位，省 token；要看更早的画面就重新看。
- **HTTP 不中途取消**：`停止` 在请求返回后立即生效，最多多等一趟（超时 120 s）。
- **步数与时限**：40 步硬上限；每步截图 + 一次 chat completion。
- **不录屏、不回放**：overlay 只做「看一眼 + 动手」，不写 GIF/MP4，也没有时间线回放。
- **主题固定**：DeepSeek 蓝 `#4D6BFA`，不提供主题 / 皮肤切换；面板可拖动（位置记忆）并用 `Ctrl+=` / `Ctrl+-` / `Ctrl+0` 在 0.7–1.6 缩放（缩放记忆）。
- **UIA 只读前台窗口**：摘要出自 `GetForegroundWindow` 的 `ControlView` 子树，最多 400 个 descendant、40 行 / 1600 字符；截断了就看不全（`--uia-dump` 走的是同一套摘要，也不会更长）。画布、自绘界面、游戏 UI 里没有带名字的控件，只能回到像素坐标。
- **UIA 可能慢或抛异常**：摘要整段 try/catch，读不到就是一行 `[UI] (不可用: …)`，不会拖死循环、也不会中断这一轮。
- **小指针不是系统光标**：它只是 overlay 自己的游标伴随窗。动作优先走 UIA 与窗口消息；UIA 模式只覆盖左键单击，右键 / 多击 / 控件与窗口消息都不接受时才短暂借用真实指针（`real`，用完立刻还原）。屏蔽 `PostMessage` 的程序会落到这一级。
