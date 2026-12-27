# DeepDive 架构

三层，一个常驻进程：

```mermaid
flowchart TB
  subgraph DSH["DSH 进程（Node, ESM）"]
    T["lib/index.js<br/>deepdive_look / act / wait / arm"]
    CO["lib/coords.js<br/>image ↔ screen"]
    GU["lib/guard.js<br/>arm / TTL"]
    BR["lib/bridge.js<br/>HostBridge"]
    T --> CO
    T --> GU
    T --> BR
  end
  BR -- "NDJSON / stdio" --> H["DeepDiveHost.exe<br/>（.NET Framework 4.x，一个进程）"]
  H -- "BitBlt" --> SC["屏幕"]
  H -- "SendInput" --> KB["鼠标 / 键盘"]
```

- **插件层**（`lib/`）在 DSH 进程里跑：注册 4 个工具、一段 `systemPrompt` 引导、管 arm/TTL 与坐标换算。
- **桥接**（`lib/bridge.js`）管一个子进程的生死与请求配对。
- **host**（`host/DeepDiveHost.cs`）是唯一碰 Win32 的地方：截图、编码、差分、`SendInput`、急停热键。

---

## 1. Host 协议（NDJSON over stdio）

一行一个 JSON。请求：

```json
{"id":1,"cmd":"look","args":{...}}
```

响应：

```json
{"id":1,"ok":true,"result":{...}}
{"id":1,"ok":false,"error":{"message":"not armed: ...","kind":"not_armed"}}
```

主动事件（**没有 `id`**）：

```json
{"event":"disarmed","reason":"hotkey","hotkey":"ctrl+alt+q"}
{"event":"disarmed","reason":"ttl","hotkey":"ctrl+alt+q"}
```

| cmd | args | result |
| --- | --- | --- |
| `hello` | – | `{version, platform:"windows", pid, screens:[{name,x,y,w,h,primary}], virtual:{x,y,w,h}, cursor:{x,y}, foreground:{title,process,pid}, armed, arm_ttl_ms, hotkey:"ctrl+alt+q"}` |
| `look` | `{monitor?:int, region?:[x,y,w,h], max_width?:int=1280, quality?:int=80, skip_if_unchanged?:bool}` | `{look:int, changed:bool, skipped:bool, image:{w,h,bytes,jpeg:<base64 or "">}, screen:{x,y,w,h}, scale:<screen px per image px>, cursor:{x,y,ix,iy}, foreground:{...}, armed, ms}` |
| `act` | `{actions:[...], dry_run?:bool}` | `{performed:int, dry_run, errors:[...], cursor:{x,y}, armed, ms}` — 动作坐标一律是**屏幕像素**；未 arm 且非 `dry_run` 直接 `kind:"not_armed"` |
| `wait` | `{timeout_ms?:8000, interval_ms?:120, min_changed_percent?:0.4, region?:[...], monitor?:int}` | `{changed:bool, waited_ms:int, diff_percent:float}` |
| `arm` | `{armed:bool=true, ttl_ms?:120000}` | `{armed, ttl_ms, hotkey, armed_ms_left}` |
| `disarm` | – | `{armed:false}` |
| `ping` | – | `{pong:true, armed, uptime_ms}` |
| `quit` | – | `{bye:true}` |

`monitor`：`-2` 或省略 = 主屏；`-1` = 虚拟桌面全屏；`>= 0` = `screens[i]`。
`region` 优先级高于 `monitor`，会被裁剪进虚拟桌面，至少 8×8；裁完不足 8×8 报 `kind:"bad_args"`。

### `act` 的 action 对象（屏幕坐标）

| type | 字段 |
| --- | --- |
| `move` | `x, y` |
| `click` | `x, y, button?:left\|right\|middle, count?:1..5` |
| `drag` | `from:{x,y}` 或 `[x,y]`，`to:{x,y}` 或 `[x,y]`，`duration_ms?:300`，`button?` |
| `scroll` | `dy?:int`（正=向上滚）, `dx?:int`（正=向右）, `x?, y?`（先把光标移过去） |
| `type` | `text:string`（SendInput unicode，支持中文；`\n` 会回车） |
| `key` | `keys:["ctrl","shift","s"]`（按下顺序，松开反序） |
| `wait` | `ms:0..15000` |

护栏：host 自己记 `armed`；**Ctrl+Alt+Q** 随时解除；TTL 到期自动解除并推事件；`act` 每次成功会刷新 TTL。

### 错误 kind

| kind | 出处 | 含义 |
| --- | --- | --- |
| `not_armed` | host `act` | 未 arm 的非 dry-run 动作被拒；消息里带 `ctrl+alt+q` 提示 |
| `bad_args` | host 参数校验 | 缺字段、坐标字段不是整数、region 太小、action 类型未知、超出条数/长度上限 |
| `bad_json` | host 入口 | 请求行不是 JSON 对象 |
| `bad_command` | host 分发 | 未知 `cmd` |
| `capture_failed` | host `look`/`wait` | 截图或 JPEG 编码失败（锁屏、安全桌面等） |
| `sendinput_failed` / `input_failed` | host 输入 | `SendInput` 未全量投递 / `SetCursorPos` 失败，带 Win32 错误码 |

---

## 2. `deepdive_look` 的请求生命周期

```mermaid
sequenceDiagram
  participant M as 模型
  participant P as lib/index.js
  participant B as HostBridge
  participant H as DeepDiveHost.exe
  participant A as attachments 服务
  M->>P: deepdive_look{monitor?, region?, max_width?, quality?, skip_if_unchanged?}
  P->>B: request("look", args)
  B->>H: {"id":n,"cmd":"look","args":{...}}
  H->>H: CaptureRect() → BitBlt 抓 24bpp 位图
  H->>H: 按 max_width 双三次缩小（scale = 屏宽 / 图宽）
  H->>H: 缩到 32×20 求 SHA-1 → 与上一帧比 changed
  H->>H: JPEG 编码（quality）→ base64
  H-->>B: {look, changed, skipped, image{...}, screen, scale, cursor, foreground, armed, ms}
  B-->>P: result（base64 → Buffer）
  P->>A: saveImage({data, mediaType:"image/jpeg", name})
  A-->>P: {attachmentId, bytes, width, height}
  P-->>M: render() → [{type:"text",text}, {type:"image",attachment}]
```

要点：

1. **抓取**：`CopyFromScreen`（GDI BitBlt）抓 `region` 或 `monitor` 决定的矩形，`Format24bppRgb`。
2. **缩放**：`scale = width > max_width ? width / max_width : 1`，图像尺寸 `round(w/scale) × round(h/scale)`（`max_width` 钳在 64–4096，默认 1280；`quality` 钳在 30–95，默认 80）。host 的 `scale` 字段按**宽度**算；插件另外算 `scaleX = screen.w / image.w`、`scaleY = screen.h / image.h`，因为图像高度是取整过的。
3. **变更检测**：图像缩到 **32×20** 取原始像素做 SHA-1，与上一帧（进程内 `_lastHash`）比较，得出 `changed`。`_lastHash` 跨调用保留，所以这是进程级、不是请求级的记忆。
4. **编码**：JPEG 一律编码（`image.bytes` 始终是真实大小）；`skipped = skip_if_unchanged && !changed` 时 base64 字段是空串，省的是传输与 token。
5. **解码与落盘**：插件把 base64 解成 `Buffer`，交给 `ctx.get("attachments").saveImage({ data, mediaType: "image/jpeg", name: "deepdive-look-<look>.jpg" })`，拿回 `{attachmentId, bytes, width, height}`（`attachments` 可能晚挂载：`apply()` 里先取一次，再 `ctx.inject(["attachments"], …)` 补一次）。`attachments` 服务整个不在时，插件退回写临时文件 `<tmpdir>/deepdive/look-<look>.jpg`，摘要里给出 `imagePath`。
6. **渲染**：工具的 `output.render()` 返回两部分 —— 文字摘要（look 序号、屏幕尺寸→图像尺寸、`scaleX`/`scaleY` 与两条换算公式、光标图上坐标、前台窗口、是否变化、耗时）+ `{type:"image", attachment}`。被跳过时只有文字；没有 attachment 时改加一行文字说明帧落在哪个文件。
7. **模型侧**：模型只看到图与摘要，因此它输出的坐标天然是**图上坐标**。这是整套坐标换算的锚点。

---

## 3. `deepdive_act` 的请求生命周期

```mermaid
flowchart LR
  A["模型给的 actions[]<br/>（image 坐标）"] --> V["1 结构校验<br/>type 合法 · 字段齐 · 条数 ≤ 64"]
  V --> U["2 unit 判定<br/>image（默认） / screen"]
  U --> S["3 坐标换算<br/>screen_x = s.x + ix·scaleX<br/>screen_y = s.y + iy·scaleY<br/>（用最近一次 look）"]
  S --> R["4 经 HostBridge 发 act"]
  R --> G{"host: 已 arm？"}
  G -- "否且非 dry_run" --> E["error kind: not_armed"]
  G -- "是或 dry_run" --> D["5 DoAction × N"]
  D --> T["6 每条成功 → TouchArm() 续期"]
  T --> O["7 performed / errors / cursor / armed / ms"]
```

逐步：

1. **校验**：`assertActions()`（`lib/coords.js`）在插件层挡第一关：`actions` 必须是 1..64 项的数组，每项是对象且带非空 `type` 字符串。`dry_run` 也走同一套校验，只是不产生输入 —— 所以模型可以「先干跑、再真跑」。
2. **unit**：模型给的坐标默认按 `image` 解释；显式 `unit:"screen"` 时整批深拷贝、跳过换算。
3. **换算**：`toScreenActions()` 用最近一次 `look` 的 `screen:{x,y,w,h}` 与 `image:{w,h}`：
   - `screen_x = round(screen.x + ix × scaleX)`，`scaleX = screen.w / image.w`
   - `screen_y = round(screen.y + iy × scaleY)`，`scaleY = screen.h / image.h`
   - 只动**带坐标字段的动作**（`move` / `click` / `drag` / `scroll` 的 `x`、`y`、`from`、`to`）；`type` / `key` / `wait` 原样透传，未知类型也透传给 host 去报错。
   - 图像坐标先钳进 `[0, image.w] × [0, image.h]`（`imagePointToScreen`）。
   - 还没有任何 `look` 时（`lastShot === null`）`unit:"image"` 直接报错，让模型先 `deepdive_look` 或改 `unit:"screen"`。
4. **发送**：换算后的动作数组经 `HostBridge` 以 NDJSON 发出（一次 `act` 一条请求、一行 JSON，最多 64 个 action）；请求超时 = `15000 + Σ(wait.ms)`，上限 180000 ms。
5. **host 执行**：非 `dry_run` 且未 arm → 立刻 `not_armed`（一个动作都不执行）。否则按顺序 `DoAction`：`move`/`click`/`drag`/`scroll`/`type`/`key`/`wait`，对应 `SetCursorPos` + `SendInput`。
6. **续期**：每条成功后 `TouchArm()`，把 `armed` 的到期时间刷新为 `now + ttl`（只在已 arm 时生效；`dry_run` 不会把未 arm 变成 armed）。
7. **错误语义**：真跑时遇到第一条失败就 `break`（避免在错误状态下继续点），`dry_run` 时继续把后面的问题收集全；未执行的进 `errors[]`，成功条数进 `performed`。
8. **回报**：`cursor` 是 host 执行完后的真实光标（屏幕坐标）；插件再用最后一次 look 的映射给出图上坐标，并把 `armed` 状态带回去给模型。
9. **插件侧状态**：回包 `armed:true` → `guard.arm(guard.ttlMs)`；回包 `armed:false` → `guard.disarm()`。host 回 `not_armed` 时插件也 `guard.disarm()`，并把消息改写成一句能照做的话（先 `deepdive_arm`，用户按 Ctrl+Alt+Q 可以立刻停手），`kind` 保持 `not_armed`。

`type` 的细节（host 侧）：unicode `SendInput`，字符按 64 个输入事件一批 flush（每字符 2 个事件），`\r` 跳过、`\n` 发 VK_RETURN；文本上限 20000 字符。`key` 是和弦：最多 6 键，按下顺序、松开反序，中间 20 ms。`drag` 步数 `max(2, duration_ms/16)`，`duration_ms` 钳在 20–5000（默认 300）。`click` 的 `count` 钳在 1–5，每次按下/抬起间 8 ms。`scroll` 的 `dy`/`dx` 以 120 为一个滚轮刻度。

---

## 4. arm 状态机

```mermaid
stateDiagram-v2
  [*] --> disarmed
  disarmed --> armed: arm {ttl_ms}  /  armed_ms_left = ttl
  armed --> armed: arm {ttl_ms}  /  重新计时
  armed --> armed: act 每条成功  /  TouchArm() 续期
  armed --> disarmed: TTL 到期  /  event {reason:"ttl"}
  armed --> disarmed: Ctrl+Alt+Q  /  event {reason:"hotkey"}
  armed --> disarmed: arm{armed:false} 或 disarm
  disarmed --> disarmed: act (非 dry_run)  /  not_armed
  disarmed --> disarmed: act {dry_run:true}  /  校验通过、无输入
```

| 迁移 | 触发 | host 行为 | 对外的可见效果 |
| --- | --- | --- | --- |
| → armed | `arm {}` 或 `arm {armed:true, ttl_ms}` | `_armed=true`，`_armTtlMs=ttl`，`_armUntilMs=now+ttl` | 回 `{armed:true, ttl_ms, hotkey, armed_ms_left}` |
| 续期 | 每条 `act` 动作成功 | `TouchArm()`：仅当已 arm 时把 `_armUntilMs` 重置 | 回包里的 `armed_ms_left` 变长 |
| → disarmed（ttl） | 热键线程 50 ms 轮询发现超时 | `_armed=false`，推事件 | `{"event":"disarmed","reason":"ttl"}` |
| → disarmed（hotkey） | 热键线程发现 Ctrl+Alt+Q 同时按下 | `_armed=false`，推事件 | `{"event":"disarmed","reason":"hotkey"}` |
| → disarmed（显式） | `disarm` 或 `arm {armed:false}` | `_armed=false` | 回 `{armed:false}`，**不推事件** |
| 挡下动作 | 未 armed + 非 `dry_run` | 抛 `not_armed` | `{ok:false, error:{kind:"not_armed"}}` |

实现细节（来自 `host/DeepDiveHost.cs`）：

- TTL 用 `Stopwatch` 的毫秒数比对，不用墙钟；`ttl_ms` 钳在 1000–3600000，默认 120000。
- 热键检测是「轮询 `GetAsyncKeyState`」而不是 `RegisterHotKey`：**只在 armed 时检测**，因此不在系统里长期占一个全局热键；轮询周期 50 ms。
- 查询式 `IsArmed()` 也会把过期的 `_armed` 翻成 `false`（惰性），事件由热键线程补发，所以即便没人查询，解除事件也一定会出来。
- 释放顺序是「先置位、再推事件」，事件到达插件时 `armed` 已经为 false。

**插件侧的镜像（`lib/guard.js`）**：`Guard` 是纯状态对象，`armed` 是 getter，过期在**读的时候**算（`Date.now() < _until`），所以不挂定时器、也不会拖住进程退出。`arm(ttlMs)` / `disarm()` / `remainingMs()` / `applyHostEvent(event)`（收到 `event:"disarmed"` 就清位）。它跟着三次回包同步：`deepdive_arm`、`deepdive_act`（`armed` 字段）与 host 的 `disarmed` 事件。真正说了算的仍然是 host 的 `_armed` —— 插件这一份只是让 digest 与超时判断不至于落后。

---

## 5. bridge 状态机（`lib/bridge.js`）

```mermaid
stateDiagram-v2
  [*] --> idle
  idle --> spawning: 首次请求 / 上次进程已死（alive 为 false）
  spawning --> ready: spawn 成功，stdout/stdin 管道建好
  spawning --> idle: spawn 失败（缺 exe / csc 失败 → kind: spawn_failed）
  ready --> busy: 发出请求（队列串行，一次只一条在飞）
  busy --> ready: 收到同 id 响应
  busy --> ready: 该请求超时（kind: timeout；迟到的响应按 id 丢弃）
  busy --> idle: 子进程退出 / 崩溃（在飞请求 kind: host_exited）
  ready --> idle: 子进程退出（EOF）
  idle --> spawning: 下一次请求自动重启
  ready --> [*]: close()（插件卸载时 cleanup）
```

契约（与 `test/bridge.test.mjs` 一一对应）：

| 场景 | 行为 |
| --- | --- |
| 启动 | 懒启动：第一次 `request()` 才 `spawn`（`windowsHide: true`）；`exe` 由 `lib/pathing.js` 的 `hostExe()` 解析，exe 缺失或比 `DeepDiveHost.cs` 旧时同步调 `buildHost()` 编译（首次约 1 秒）；非 Windows 且 exe 不在 → 抛错 |
| 串行 | 请求走一条 promise 队列：上一条 settle 之后才写下一条，`id` 只增不减，永不交错；失败的请求不会毒化队列 |
| 超时 | `requestTimeoutMs` 默认 20000 ms，可按请求覆盖（`request(cmd, args, { timeoutMs })`）；超时即 `reject`，`kind: "timeout"`；同 `id` 的迟到响应因为 `_pending` 里已经没有它而被丢掉 |
| 崩溃 / 重启 | `exit` 事件里清 `_child`、把在飞请求全部以 `kind: "host_exited"` 结束；**下一次请求自然重新 spawn**（`_ensureChild` 看 `alive`），调用方不需要自己重试进程 |
| 事件 | 既没有可配对的 `id` 又不是响应形状的行，若带 `event` 字段就分发给 `onEvent(handler)` 订阅者（插件用它把 `disarmed` 喂给 `Guard.applyHostEvent`），不进请求队列 |
| 脏数据 | 非 JSON 行、结构化不了的行、`event` 处理器抛的错，全部记进 `stderrTail`（保留末尾 8192 字符），默认也回显到进程 stderr（`DEEPDIVE_HOST_LOG=0` 关掉回显）；单行缓冲上限 8 MB，超了转 stderr 而不是无限涨 |
| 错误类型 | 桥接自己产生 `bad_request` / `timeout` / `spawn_failed` / `host_exited` / `write_failed` / `closed`；host 回的 `kind` 原样透出（`not_armed`、`bad_args`、`capture_failed` …），统一装在 `HostError`（带 `kind`）里 |
| 收尾 | 插件卸载走 `ctx.effect(() => () => bridge.close(), "deepdive: host")`：发一条 `quit`、关 stdin、等在飞请求以 `closed` 结束，500 ms 还没退出就 `kill()`；`close()` 之后桥接还能再用（会重新 spawn） |
| 编码 | `stdout`/`stderr` 都按 UTF-8 解码；路径可能含中文与空格，`spawn(exe, [])` 直接给可执行文件路径，不经 shell |

---

## 6. 为什么是「一个常驻进程」

| 备选 | 代价 | 常驻进程的收益 |
| --- | --- | --- |
| 每次调用起一个 exe | 每次几十–几百 ms 的进程启动 + .NET 运行时初始化；`wait` 期间空转 | 一次 `spawn`，之后每次调用只是往管道写一行；`wait` 的轮询全在子进程里 |
| 每个请求新拉一次热键线程 | 急停键在两次调用之间是瞎的 | 热键线程常驻，`act` 之间按下 Ctrl+Alt+Q 一样有效 |
| 每次调用重新算「上一帧」 | `skip_if_unchanged` 需要跨调用记忆 | `_lastHash`、`_lookSeq`、`_armed` 都是进程内状态，天然对齐 |
| 每步起一个新编译 | 首次编译 ~1 秒会被重复付 | 编译产物 `host/bin/DeepDiveHost.exe` 复用，仅源码更新时重编 |

代价是「进程灭了状态就没了」：`armed`、上一帧哈希、look 序号全部复位（bridge 重启后回到 disarmed），这被当作安全默认值。

---

## 7. 为什么 `wait` 用 96 px 采样，而不是反复编码 JPEG

| 做法 | 每轮开销 | 判定 |
| --- | --- | --- |
| 再来一次 `look` | BitBlt + 缩放 + JPEG 编码 + base64 + 跨进程传输 | 需要比对两帧 JPEG，压缩噪声让阈值不稳 |
| **`wait` 的采样差分（现状）** | BitBlt + 缩到 **96 px 宽** 的原始位图 | 直接比 RGB 原始字节，阈值可控 |

`wait` 的实际做法：

1. 先抓一帧缩到 96 px 宽，存为基线字节数组（`width=96`，高度按宽高比）。
2. 每 `interval_ms`（默认 120 ms，钳在 20–2000）抓一帧，同样缩到 96 px，逐像素算 `|ΔR|+|ΔG|+|ΔB|`。
3. 三个通道差之和 **> 36** 的像素占比即 `diff_percent`；达到 `min_changed_percent`（默认 0.4%）就返回 `changed:true`。
4. 总超时 `timeout_ms`（默认 8000，钳在 20–120000），到点还没变就返回 `changed:false` 和最后一次 `diff_percent`。

三点理由：**省编码**（96 px 的原始位图只有几 KB，JPEG 编码与 base64 都是纯浪费）、**省 token**（模型只需要一个布尔值和一个百分比，不需要第二张图）、**省带宽**（不跨管道搬图，也不产生附件）。采样本身还是针对机器噪声的鲁棒化：缩小后字体抗锯齿与光标闪烁贡献的像素变化被压掉，`min_changed_percent` 才有统一语义。

注意 `wait` 仍会按参数抓 `region`/`monitor` 的完整矩形再做缩放 —— 省的是编码与传输，不是抓屏本身。

---

## 8. 坐标换算速查

| 方向 | 公式 | 谁算 |
| --- | --- | --- |
| screen → image | `ix = (sx − screen.x) / scaleX`，`iy = (sy − screen.y) / scaleY`（保留 2 位小数） | host 回报光标时算一次；插件用 `screenToImage()` 再算一次 |
| image → screen | `sx = round(screen.x + ix × scaleX)`，`sy = round(screen.y + iy × scaleY)` | 插件（`lib/coords.js` 的 `imageToScreen()` / `toScreenActions()`） |
| scaleX | `screen.w / image.w`（`scaleOf()`） | 插件 |
| scaleY | `screen.h / image.h`（`scaleYOf()`） | 插件 |
| clamp | 单点：`clampPoint()` 钳进 `[0, image.w−1] × [0, image.h−1]`；整批换算：`imagePointToScreen()` 钳进 `[0, image.w] × [0, image.h]` | 插件 |
| region | `regionToScreen()` 把 `[x,y,w,h]` 从图像空间换到屏幕空间并裁进 screen rect | 插件 |

**两个轴分开算**，各用各的比例：host 把图像高度按 `round()` 取整（`ih = round(h/scale)`），宽高比不是整数时 `scaleX` 与 `scaleY` 会在小数第 3–4 位上有差别，直接拿宽度那一个当两轴用会攒出偏差。host 回报的 `scale` 字段就是 `scaleX`（保留 6 位小数），只作展示用；插件 digest 里印的是自己的 `scaleX`/`scaleY`，并把两条公式原文写给模型。

映射是**按 look 存的**：`lastShot = { screen, image, look }`，`deepdive_act` 每次都用它。换了 `monitor`/`region`/窗口就重新 `look`，旧映射随之作废。

`lib/coords.js` 导出：`scaleOf` · `scaleYOf` · `imageToScreen` · `screenToImage` · `clampPoint` · `regionToScreen` · `assertActions` · `toScreenActions` · `MAX_ACTIONS_PER_CALL`。全是纯函数，不持模块状态、不做 I/O。

---

## 9. 插件装载与提示词

```js
export const name = "deepdive";
export const inject = ["tools", "systemPrompt"];
export function apply(ctx, config = {}) {
  // config: { ttlMs?, exe?, requestTimeoutMs? }
  for (const tool of makeTools(ctx)) ctx.tools.register(tool);   // 4 个工具
  ctx.systemPrompt.section({ name: "plugin:deepdive", order: 300, text: GUIDANCE });
  ctx.effect(() => () => { const b = bridge; bridge = null; return b?.close(); }, "deepdive: host");
}
```

| `apply` 的 config | 默认 | 作用 |
| --- | --- | --- |
| `ttlMs` | 120000 | 插件侧 `Guard` 的默认 TTL（host 侧另有自己的钳位 1000–3600000） |
| `exe` | `undefined` | 直指 `DeepDiveHost.exe`；留空则交给 `pathing.hostExe()` 现找现编 |
| `requestTimeoutMs` | 20000 | 桥接默认请求超时（单个请求可覆盖） |

`GUIDANCE` 是行为约束而不是知识，一共 7 条：先 `look` 再说话；坐标 100% 用最近一次 look 打的 image px，窗口一动就重新 look；动之前必须 `deepdive_arm`（默认 120 s，每个成功动作续期），**用户按 Ctrl+Alt+Q 就是紧急刹车，不许绕过、不许偷偷重新 arm 覆盖它**；动作之后 `wait` 等界面变化再 `look`；`region` 是**屏幕像素**不是图像像素；拿不准就用更小的 region + 更大的 `max_width` 再看一眼；一次最多 64 个动作、不确定坐标先 `dry_run`。

工具超时（`timeoutMs` 与 host 请求超时的对应）：

| 工具 | `timeoutMs` | 发给 host 的请求超时 |
| --- | --- | --- |
| `deepdive_look` | 60000 | 45000 |
| `deepdive_act` | 180000 | `min(180000, 15000 + Σ(wait.ms))` |
| `deepdive_wait` | 150000 | `min(140000, max(8000, timeout_ms) + 15000)` |
| `deepdive_arm` | 20000 | 10000 |

四个工具都声明 `isConcurrencySafe: () => false` —— 看屏与动手必须串行，否则 `lastShot` 会被另一条调用改掉。

插件是**纯 host 插件**（不声明 `dsh.client`，没有浏览器半边），通过 `cordis.patch.yml` 的 `insert` 一行进 profile 名单：

```yaml
- insert:
    - id: deepdive
      name: 'dsh-deepdive'
```
