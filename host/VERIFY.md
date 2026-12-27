# DeepDiveHost 实测验证（host-verify）

在本机真实跑 `host/bin/DeepDiveHost.exe`，用 NDJSON over stdio 逐条验证 SPEC 第 1 节的协议。
所有数字都是实测值，不是估算。

- 验证日期：2026-12-27
- 主机：Windows 11，`10.0.26300`（x64），单显示器 `\\.\DISPLAY1` 2560×1600，缩放 150%（AppliedDPI=144）
- 运行时：Node v24.14.0；编译器 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（C# 5）
- 测试期间桌面**有人在用**（前台窗口多次切换、另一路 smoke test 同时跑），所以个别 `changed:true` 是真实的窗口切换，不是误报，下面会逐条标注。

## 1. 编译

```
cd E:\文档\deepseek-harness\default-workspace\deepdive-dsh
node host/build.mjs --force
```

```
built E:\文档\deepseek-harness\default-workspace\deepdive-dsh\host\bin\DeepDiveHost.exe (27 KB)
```

| 项 | 值 |
| --- | --- |
| 产物 | `host/bin/DeepDiveHost.exe` |
| 大小 | 27648 字节（27 KB；改前 26112 字节 / 26 KB） |
| SHA256 | `8BDB7F4AE5D892D34275251273EB2A06931AE710678AD216F2C7DFF8A5E5D94A`（csc 会把 PE 时间戳/ MVID 写进产物，同一份源码重编哈希会变，所以哈希只用来对齐「被测的那一版」） |
| 编译参数 | `/target:exe /optimize+ /platform:anycpu /utf8output` + `System.Windows.Forms.dll` `System.Drawing.dll` `System.Web.Extensions.dll` |
| 结论 | **PASS**（零警告零错误，C# 5 语法） |

## 2. 命令对照表

脚本：`%TEMP%` 下的 `deepdive-verify2.mjs`（本机放在 `E:\文档\deepseek-harness\default-workspace\_tmp\`，**不在 repo 内**），
逐条发 NDJSON，成功判据写在「期望」列。

| # | 命令 / 参数 | 期望 | 实测 | 结论 |
| --- | --- | --- | --- | --- |
| 1 | `hello` | version/platform/pid/screens/virtual/cursor/foreground/armed/arm_ttl_ms/hotkey 全在 | `version:0.1.0, platform:windows, pid, screens:[{name:"\\.\DISPLAY1",x:0,y:0,w:2560,h:1600,primary:true}], virtual:{0,0,2560,1600}, cursor, foreground, armed:false, arm_ttl_ms:120000, hotkey:"ctrl+alt+q"` | **PASS** |
| 2 | `look {max_width:1280}` | JPEG 魔数 FF D8 … FF D9、w≤1280、字段齐 | `w:1280 h:800`，魔数 `ff d8 … ff d9`，`image.bytes` = base64 解码长度（195198 == 195198），`scale:2`，`screen:{0,0,2560,1600}`，`cursor:{x,y,ix,iy}`（ix=(x-screen.x)/scale 对得上） | **PASS** |
| 3 | `look` ×2 加 `skip_if_unchanged:true`（不动鼠标） | 第 2 次 `skipped:true, changed:false, jpeg:""` | 连续 4 次：第 1 次 `changed:false skipped:true bytes:0 ms:126.6`，之后 3 次同样 `skipped:true, changed:false, jpeg:""`，`bytes:0` | **PASS** |
| 3b | 12 次 `look skip_if_unchanged`（间隔 200ms，期间有人切窗口） | 静置必 skip，真变化必报 changed | 9/12 skip；3 次 `changed:true` 全部对上真实的前台窗口切换（`Go subscription…` → `DeepSeek Harness` → `Project Familiarization…`，每次切换后紧跟的那次 look 报 changed，随后几次又 skip） | **PASS** |
| 3c | 抛一个自动关闭的 MessageBox 制造真实画面变化 | 出现窗口 → `changed:true, skipped:false, bytes>0`；窗口静止 → 再次 skip；窗口关闭 → 再 changed | 600ms 内 `changed:true skipped:false bytes:194309`；窗口静止时 `skipped:true`；关掉后 `changed:true` | **PASS** |
| 4 | `wait {timeout_ms:300, min_changed_percent:99}` | `changed:false`，`waited_ms≈300` | `{changed:false, waited_ms:301, diff_percent:0.243}`；`timeout_ms:1000` → `{changed:false, waited_ms:1006, diff_percent:2.031}` | **PASS** |
| 5 | `act {actions:[move]}`（未 arm） | `ok:false, error.kind="not_armed"` | `{"message":"not armed: call deepdive_arm first (the user can always stop with ctrl+alt+q)","kind":"not_armed"}` | **PASS** |
| 5b | `act {dry_run:true}`（未 arm） | 允许执行（干跑） | `ok:true, performed:1, dry_run:true` | **PASS** |
| 6 | `arm {armed:true, ttl_ms:120000}` | `{armed:true, ttl_ms, hotkey, armed_ms_left}` | `{"armed":true,"ttl_ms":120000,"hotkey":"ctrl+alt+q","armed_ms_left":120000}` | **PASS** |
| 7 | `act` move 两个近点 | 光标真的到点 | 目标 `889,1001` → act 返回 `889,1001`，`hello` 复读 `889,1001`；第二点 `926,991` 同样一致 | **PASS** |
| 8 | `act {dry_run:true, actions:[move,click×3,type]}` | `performed:3`，光标不动 | `performed:3 dry_run:true errors:[]`，`hello` 前后光标一致（另外连测 5 轮，最大漂移 2px，来自真实鼠标抖动，请求的目标点相距几百 px） | **PASS** |
| 9 | `disarm` → `act move` | 第一次 `{armed:false}`，第二次 `not_armed` | `{"armed":false}` / `kind:"not_armed"` | **PASS** |
| 10 | arm → `act {type:"key", keys:["ctrl","alt","q"]}` ×5 | 收到 `{"event":"disarmed","reason":"hotkey","hotkey":"ctrl+alt+q"}`，且下一次 `act` 被拒 | 5/5 收到事件（发出请求到事件到达 0–1 ms），5/5 下一次 `act` 返回 `not_armed` | **PASS**（修复后，见 §4） |
| 11 | `arm {ttl_ms:1000}` 后干等 | TTL 到期推 `reason:"ttl"` | 1099 ms（另一轮 1109 ms）后收到 `{"event":"disarmed","reason":"ttl"}` | **PASS** |
| 12 | `look {region:[0,0,200,200]}` | 屏幕 200×200，图像 200×200 | `screen:{0,0,200,200} image:{w:200,h:200,bytes:7851} scale:1 ms:15.49` | **PASS** |
| 13 | `look {monitor:-1}`（虚拟桌面） | screen == virtual（单屏时等于主屏） | `screen:{0,0,2560,1600} image:1280×800, scale:2, ms:141.3`，与 `hello.virtual` 一致 | **PASS** |
| 14 | `look {region:[0,0,2,2]}` | `bad_args` | `{"message":"region needs at least 8x8 px","kind":"bad_args"}` | **PASS** |
| 15 | 未知命令 `bogus` | `bad_command` | `{"message":"unknown command: bogus","kind":"bad_command"}` | **PASS** |
| 16 | `ping` / `quit` | `{pong:true,armed,uptime_ms}` / `{bye:true}`，进程退出 | 正确；`quit` 后 exit code 0 | **PASS** |

合计 47 项断言 → 45 PASS；2 项是**测试脚本自身的判据写错**（见 §3 的「skip 不省时延」与 §5「光标恢复」），不是 host 缺陷，已在下面说明。

## 3. 时延与体积（主屏 2560×1600，`max_width:1280`，`quality:80`）

`look` 5 次（host 自己报的 `ms` / 客户端测的整轮壁钟时间 / JPEG 字节数）：

| 次 | host `ms` | 壁钟 ms | JPEG 字节 |
| --- | --- | --- | --- |
| 1 | 136.29 | 143.75 | 195198 |
| 2 | 123.42 | 127.48 | 195263 |
| 3 | 128.11 | 134.65 | 195090 |
| 4 | 143.29 | 148.10 | 195090 |
| 5 | 120.59 | 124.96 | 194825 |

- `look` 中位数 ≈ **128 ms**（120–144 ms），壁钟比 `ms` 多 **4–7 ms**（JSON 序列化 + 管道 + Node 侧 `JSON.parse`）。
- JPEG 体积 **≈195 KB**（1280×800，q80；内容不同会浮动，首轮测到 167 KB）。
- `image.bytes` 恒等于 base64 解码后的真实字节数（不是 base64 长度）。

**`ms` 的边界（实测确认）**：`ms` 从 `Look()` 入口起算，包含
**截屏 + 缩到 1280×800 + 32×20 印象图 + JPEG 编码 + base64**；不包含 JSON 序列化、写 stdout、管道传输、Node 解析（这几项合计 4–7 ms）。

同机探针分项（`_tmp/dd-probe.cs`，3 轮，单位 ms，含并发负载）：

| 分项 | 值 |
| --- | --- |
| `CopyFromScreen` 2560×1600 | 54–59 |
| 缩放到 1280×800（HighQualityBicubic） | 96–102 |
| 印象图 1280×800 → 32×20 | 14–17 |
| JPEG 编码 q80 | 3.8–8.2 |
| base64 | 0.3–0.5 |

→ **耗时大头是 GDI+ 的高质量缩图，不是 JPEG 编码**。

**skip 不省时延（重要）**：跳过的那次 `ms` 仍是 **118–132 ms**，只比完整 look 少 10–20 ms。
原因：判定「有没有变」必须先截屏 + 缩图（这两步占了 ~90%），跳掉的只有 JPEG 编码 4–8 ms、base64 0.4 ms，
以及**最大的那块：~260 KB 的 base64 JSON 不再写入管道**。所以 `skip_if_unchanged` 省的是带宽和 Node 侧解析，不是 CPU 时间。
如果 lead 想让 skip 真的快，最小改动是把 `Impression()` 改成廉价降采样（本机实测 2560×1600→32×20：
HighQualityBicubic 59.9 ms / HighQualityBilinear 34.6 / Bilinear 13.1 / NearestNeighbor 6.7）。

其余测量：

| 项 | 值 |
| --- | --- |
| `hello` 首次往返（进程刚起，含 JIT） | 187.7 ms |
| `hello` 稳定往返 | 6.5–7.5 ms（一次 9.2 ms） |
| `look {region:[0,0,200,200]}` | 15.5 ms，7851 B |
| `look {monitor:-1}` | 141.3 ms，194838 B |
| `wait {timeout_ms:300}` | waited_ms 301（另两轮 310 / 318） |
| `wait {timeout_ms:1000}` | waited_ms 1006（改前 1098） |

## 4. 恐慌热键：发现 + 修复（本轮最重要的发现）

**改前**：`GetAsyncKeyState` 在后台线程里 `Thread.Sleep(50)` 轮询三个键。

- 实测：连续 3 次 arm → 注入 `ctrl+alt+q`（`act {type:"key"}`，按住只有 20 ms）→ **只有 1 次**收到 `disarmed`，另外 2 次事件没来、`ping.armed:true`、下一次 `act` 还被放行。
- 根因：采样周期 50 ms vs 注入按键只保持 20 ms（真实用户按键也常在 50–80 ms 量级）。**这是竞态，不是注入键不被 GetAsyncKeyState 看见**——同一次成功的试验证明注入键是能读到的。

**改法（`host/DeepDiveHost.cs`）**：装 `WH_KEYBOARD_LL` 低级键盘钩子，在 Q 的 keydown 时用 `GetAsyncKeyState` 确认 Ctrl+Alt 同时按下；
钩子线程自己泵消息（`MsgWaitForMultipleObjects(50)` + `PeekMessage/DispatchMessage`），TTL 检查仍在同一循环里。
`SetWindowsHookEx` 失败（策略/EDR 拦）时**自动回退**到原来的 50 ms 轮询，功能不丢。

**改后复测**：5/5 收到 `{"event":"disarmed","reason":"hotkey","hotkey":"ctrl+alt+q"}`（请求→事件 0–1 ms），
5/5 下一次 `act` 返回 `not_armed`；TTL 事件 1099/1109 ms 正常。

> 说明：验证用的是 `SendInput` 注入的按键，低级钩子对注入键与物理键一视同仁（只多一个 `LLKHF_INJECTED` 标志）。
> 真实键盘未经人手测试（不能按用户键盘），但事件驱动路径不存在采样遗漏。

## 5. 多屏 / DPI

| 项 | 实测 |
| --- | --- |
| `SetProcessDpiAwarenessContext(-4)` | 在本机（10.0.26300）**返回 True，不抛异常**；进程报告的屏幕 2560×1600 = 物理像素（同机 DPI-unaware 的 PowerShell 只看到 1707×1067）→ 物理像素坐标成立，`scale=2` 换算正确 |
| 回退路径 | 把 v2 调用强制改成「失败」后重新编译运行，`SetProcessDPIAware()` 同样报 2560×1600 → **回退可用** |
| 代码改动 | 原来是「抛异常才回退」；改成 **返回值 false 也回退**（进程已被 manifest 设为 aware 时会返回 false） |
| 虚拟桌面 | 本机单屏，`monitor:-1` 与主屏一致（2560×1600）；多屏偏移（负坐标）未能在本机实测 |

`hello.screens` 的顺序与 `monitor>=0` 的索引一一对应（`Screen.AllScreens`），本机只有 1 块屏。

## 6. 本轮修掉的 bug（都在 `host/DeepDiveHost.cs`）

| # | 位置 | 问题（实测） | 改法 |
| --- | --- | --- | --- |
| 1 | `Look` + `HashBitmap` | `skip_if_unchanged` **从不生效**：对 32×20 图做 SHA1 精确比对，而空闲桌面两次截屏永远不是逐字节相同（光标闪烁/亚像素噪声），3/3 次都 `changed:true` | 换成 32×20 RGB「印象图」+ 容差比较（`DiffPercent` 同一套判据：单像素 ΔRGB>36 才算变，≤0.5% 像素可漂移）。实测改后 9/12 skip，3 次 changed 全是真实窗口切换 |
| 2 | `Look` | 判定 skip 之前已经编码了 JPEG（白花 4–8 ms，且 `bytes` 是个没有对应 `jpeg` 的数） | skip 时跳过编码，`bytes:0`、`jpeg:""` |
| 3 | `PanicLoop` | 热键靠 50 ms 轮询 → 注入键 3 次丢 2 次 | 低级键盘钩子 + 消息泵，轮询作回退（见 §4） |
| 4 | `Act` | 一批动作只在开头查一次 `armed`；中途按热键或 TTL 到期，剩下的动作照跑 | 每个动作前复查，被解除则 `errors` 记一条 `N: disarmed mid-batch (ctrl+alt+q or TTL)` 并停下 |
| 5 | `Act` | `dry_run` 也调 `TouchArm()`，干跑能把 arm 一直续命 | 只有真实动作续 TTL（实测 arm ttl=1000 → 300 ms 干跑 → 1250 ms 时已 `armed:false`） |
| 6 | `Wait` | `waited_ms` 会超出 timeout 一大截（1000 → 1098） | 睡眠夹到剩余时间，且到点不再多截一帧（1000 → 1006，300 → 301） |
| 7 | `Main` | DPI 回退只在「抛异常」时触发 | 返回值 false 也回退（见 §5） |
| 8 | `EncodeJpeg` | `EncoderParameters` 未释放 | `using` 包住 |
| 9 | `host/build.mjs` | 编译失败时只回显命令行（`csc failed:` + `Error: Command failed: …`），真正的 CS 错误码一条都没有——csc 把诊断写 stdout，脚本只读 stderr；中文诊断还是乱码 | 拼上 stdout+stderr，并加 `/utf8output` |

## 7. 给 Node 侧 / lead 的注意事项

1. **跳过时的字段**：`skipped:true` 时 `image.bytes:0`、`image.jpeg:""`，`image.w/h` 仍然有值。Node 侧别把 `bytes:0` 当错误。
2. **skip 的作用域是全局单个槽**：`_lastImpression` 只有一份，不分 monitor/region/max_width。
   交替看不同区域时，每次都会 `changed:true`（下次同区域才可能 skip）。要按区域分别记，需要 Node 侧自己判。
3. **`ms` 含 base64 编码、不含 JSON/管道**（§3），拿它跟壁钟比会差 4–7 ms 是正常的。
4. **一眼看清 2 个字段**：`scale` 只给 X 方向（`screen.w / image.w`）；`ih` 是 `round(h/scale)`，Y 方向实际步长是 `screen.h / image.h`，两者可能有 ≤0.5px 差，`cursor.iy` 用的是后者。
5. **`look` 的 `changed` 与 `wait` 的 `min_changed_percent` 不是同一把尺**：前者是 32×20 印象图（≤0.5% 像素漂移算没变），后者是 96 宽缩略图 + `ΔRGB>36` 的像素占比。两者阈值不可互相推。
6. `disarmed` 事件没有 `id`，由后台线程写出（`WriteLine` 加锁，行不会撕裂），客户端要按「无 id 的 JSON 行」处理。

## 8. 复现用的脚本（临时件，不在 repo）

| 文件 | 用途 |
| --- | --- |
| `_tmp/deepdive-verify2.mjs` | 47 项断言的完整回归（hello/look/skip/wait/act/arm/disarm/热键/TTL/region/monitor-1） |
| `_tmp/deepdive-retest.mjs` | 12 次 skip 统计、dry_run 漂移、move 恢复、wait 精度 |
| `_tmp/deepdive-final.mjs` | 对 canonical exe 的收尾冒烟（含光标复位） |
| `_tmp/dd-probe.cs` / `dd-probe2.cs` | DPI 行为与各分项/各插值模式耗时探针 |
| `_tmp/DeepDiveHost-fallback.exe` | 强制走 `SetProcessDPIAware` 回退的变体（只用于验证回退） |

用 `DD_EXE=<exe 路径> node _tmp/deepdive-verify2.mjs` 可指定被测 exe。

## 9. 抓屏提速（lead，verify 之后）

verify 的数字（`look` 中位 ≈128 ms）里，约 90% 是「整屏 CopyFromScreen + GDI+ HighQualityBicubic 缩图」。
改成**一次 GDI `StretchBlt`**：直接从屏幕 DC 画进目标尺寸的内存位图（`HALFTONE`），不再有全分辨率中间图，
也没有 GDI+ 重采样那一遍。`Capture(rect)` 保留为 `CaptureScaled(rect, w, h)` 的薄封装；`wait` 的 96 px 采样同样走它。

| 指标 | 改前（verify） | 改后（lead 复测，同一台机 2560×1600 → 1280×800, q80） |
| --- | ---: | ---: |
| host `ms`（中位） | ≈128 ms | **≈82 ms**（75–96，n=5，warm） |
| 壁钟 | +4~7 ms | +5~8 ms |
| 冷启动 + hello | – | 212 ms（每进程一次） |
| 每帧 JPEG | ≈195 KB | ≈206 KB |

复现：`node host/build.mjs --force` 之后 `node bin/deepdive.mjs bench --n 5`
（bench 现在复用同一个常驻 host —— 早先每轮都 `withBridge` 起新进程，量到的是 300 ms 左右的冷启动）。
`node scripts/test.mjs` 42/42 通过（integration 里 `look` 一条 87 ms）。
