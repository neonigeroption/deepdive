# DeepDive

[English](README.en.md) · [下载 Windows x64 版](https://github.com/neonigeroption/deepdive/releases/download/v0.9.0/DeepDive.exe) · [操作说明](docs/overlay.md)

一个悬浮条，任何可见的普通应用窗口都可以成为目标。你可以问当前画面是什么意思，请它指给你看，也可以要求它在所选窗口里操作。文字和语音都从这里进入。

## 快速使用

1. 双击 **DeepDive.exe**。已有 DSH / OpenCode Go 配置时可直接使用。按 **Ctrl+Alt+Space** 唤醒。
2. 按 **Ctrl+G** 选择目标。仅文字不截图。选窗口时只发送该窗口的客户区。选整个显示器时会发送该显示器画面。
3. **Ctrl+1 问答**、**Ctrl+2 指引**、**Ctrl+3 操作**。回车发送，Ctrl+N 清空对话，Ctrl+Alt+Q 全局停止。

AI 使用独立的 Windows 标准箭头。对不接受窗口消息的程序，操作可能无效，目标应用也可能自行改变焦点。程序不会为了选中物体而移动游戏窗口。无需为每个游戏或应用另装助手。

启动后请确认屏幕范围、模型服务和额度。注意敏感内容。下方的 DSH 开发接口是独立的低层工具，授权后能动用真实键鼠。

## 构建

~~~powershell
.\overlay\build.ps1
.\overlay\build.ps1 -Test
node bin/deepdive.mjs window
~~~

详见[构建和测试说明](docs/overlay.md)。已有二进制可直接运行，不需要 Node 或本地 SDK。

## 可选的 DeepSeek Harness 插件

### 安装

~~~powershell
# 1. 编译原生 host（首次启动也会自动编译，约 1 秒）
node host/build.mjs

# 2. 自检：平台、csc、host 是否可启动、屏幕/坐标/arm 链路是否通
node bin/deepdive.mjs doctor

# 3. 装进 DSH 的 desktop profile
node bin/deepdive.mjs install --profile desktop

~~~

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
host/DeepDiveHost.cs        C# 常驻 host
host/build.mjs              csc 编译脚本
host/bin/DeepDiveHost.exe   编译产物（git 忽略）
test/*.test.mjs             node --test
```

## Known limitations

- **Windows only**：native host 依赖 .NET Framework 4.x 的 `csc.exe` 与 Win32 API。
- **不录屏、不回放**：DeepDive 只做「看一眼 + 动手」，不产出 GIF/MP4，也没有录像回放。
- **UIA 只看前台窗口**：控件树摘要封顶 40 行 / 1600 字符、最多遍历 400 个 descendant，超了截断（`…（已截断）`）；UIA 读不到就只留一行 `[UI] (不可用: …)`。画布、自绘界面、游戏 UI 里没有带名字的控件，只能回到像素坐标。
- 桌面悬浮条通过 UI Automation 和窗口消息操作。无法接收此类操作的程序可能没有响应。
- **命令条主题固定**：DeepSeek 蓝 `#4D6BFA`，无主题 / 皮肤切换；缩放 0.7–1.6、位置可拖动并记忆。
- **零第三方依赖**：不引任何 npm 包，也不引任何非 Windows 自带的程序集。
- **图像会被缩到 `max_width` 以内**（默认 1280）：看图按图、动手按 `scaleX`/`scaleY` 换回屏幕像素。

## 相关链接
