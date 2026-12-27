# 参与 DeepDive

先读 [SPEC.md](SPEC.md)：协议、工具形状、字段语义都在那里，实现与文档都以它为准；实现和 SPEC 不一致时，改 SPEC（记一条变更说明）或者改实现，别让两边长期漂着。

## 风格约定

| 项 | 要求 |
| --- | --- |
| 运行时 | Node >= 20，ESM（`"type": "module"`），`.js`/`.mjs` 一律 ESM |
| 依赖 | **零第三方 npm 包**，不新增 `dependencies`；host 只链 Windows 自带的 .NET Framework 程序集 |
| 平台 | 插件层与平台无关；`host/` 是 Windows only（`csc.exe` + Win32） |
| 注释语言 | 代码注释英文；文档与面向用户的文案中文或中英双语 |
| 路径 | 路径可能含中文与空格 —— 一律用 `execFile`/`spawn` 的数组参数，不拼 shell 字符串；手敲命令自己加引号 |
| 纯函数 | `lib/coords.js`、`lib/guard.js` 保持无副作用、无 I/O、无定时器，方便单测 |
| 状态 | 需要跨调用记忆的放 host（`_armed` / `_lastHash` / `_lookSeq`），插件只做换算与编排 |
| 错误 | host 抛错一律带 `kind`（`bad_args` / `not_armed` / `capture_failed` / `sendinput_failed` …，全表见 [docs/architecture.md](docs/architecture.md#错误-kind)）；面向模型的消息要能直接告诉他下一步做什么 |

## 跑测试

```powershell
node --test test/                 # 全部测试；Windows 集成测试在非 Windows 平台自行跳过
node --test test/coords.test.mjs  # 只跑一个文件
node host/build.mjs --force       # 改了 host/DeepDiveHost.cs 之后强制重编
node bin/deepdive.mjs --help      # CLI：doctor / look / act / wait / arm / disarm / bench / install
node bin/deepdive.mjs doctor      # 平台、csc、host 启动、截图/坐标/arm 链路自检
```

- 桥接测试用 `test/fake-host.mjs`（一个用 Node 写的假 host），因此能在任何平台跑：请求/响应配对、超时、崩溃后重启、事件回调。
- Windows 集成测试用**真** host：`hello`、`look`（JPEG 魔数、尺寸）、`wait`（短超时 → `changed:false`）、未 arm 的 `act` 被拒、`arm` 后 `move` 让光标真的动、`disarm` 后再被拒。
- 提 PR 前在 Windows 上把 `node --test test/` 与 `node bin/deepdive.mjs doctor` 都跑过一遍；CI 也就跑这三条（`unit` 两档 Node + `windows` 一档）。

## 加一个工具（模型能看到的）

工具是「registry-ready」形状的对象，返回给 DSH 的 `ctx.tools.register(...)`。**不要 import 任何 `@deepseek-ai/*` 包**（这样 `link:` 安装才成立），本地写一个 `defineTool` 包装即可。

1. **改 SPEC**：在 §2「工具」里加一行（args / 返回 / 给模型看的摘要必须含什么）。
2. **在 `lib/index.js` 里注册**（`makeTools(ctx)` 返回的工具数组就是 `apply()` 注册的那 4 个，新工具加进去）：

```js
const ping = defineTool({
  name: "deepdive_ping",
  description: "Return a short health summary of the DeepDive host (armed, uptime).",
  parameters: {
    type: "object",
    properties: { verbose: { type: "boolean" } },
    required: [],
    additionalProperties: false,
  },
  output: {
    schema: { type: "object", additionalProperties: true },   // 值形状：{ digest, ... }
    render: (args, value) => [{ type: "text", text: value.digest }],
  },
  timeoutMs: 20000,
  isConcurrencySafe: () => false,
  async execute(args, exec) {
    throwIfAborted(exec);
    const r = await ensureBridge().request("ping", {}, { timeoutMs: 10000 });
    return { armed: r.armed === true, uptime_ms: r.uptime_ms ?? 0,
             digest: `DeepDive ping · armed=${r.armed === true} · uptime ${r.uptime_ms ?? 0} ms` };
  },
});
```

   要点：`parameters` 只写 JSON Schema 子集（`type` / `oneOf` / `properties` / `required` / `additionalProperties` / `items` / `enum` / `const`）；`execute` 收 `exec.signal`（`AbortSignal`，可选）；要往模型交出图像时 `render()` 才用 `{type:"image", attachment}`，而且附件必须先经 `ctx.get("attachments").saveImage({ data, mediaType:"image/jpeg", name })` 拿到 `{attachmentId, bytes, width, height}`（`attachments` 可能晚挂载：`ctx.inject(["attachments"], cb)`，`attachments` 整个不在就退回写临时文件并把路径印进 digest）。碰屏幕状态/光标/`lastShot` 的工具请在 `defineTool` 里加 `isConcurrencySafe: () => false`。返回值一律是 `{ ...字段, digest }`：`digest` 是那条中文摘要行，`render()` 把它变成 text part（`deepdive_look` 额外再加 image part），其余字段只给日志与测试用。
3. **如果是模型行为要跟着变**（例如「动之前必须先 look」），同步改 `systemPrompt` 的 `GUIDANCE` 段。
4. **加测试**：`test/<工具>.test.mjs`，用 `test/fake-host.mjs` 打桩，断言参数校验与渲染输出。
5. **改文档**：README 工具表 + [docs/architecture.md](docs/architecture.md) 的协议/生命周期小节。

## 加一个 action 类型（`deepdive_act` 里的那种）

一次改四处，缺一处都不算完成。

**① host：`DoAction`（`host/DeepDiveHost.cs`）**

```csharp
case "move_by":
    {
        int dx = GetInt(act, "dx", 0), dy = GetInt(act, "dy", 0);
        if (!dry)
        {
            POINT cur;
            GetCursorPos(out cur);
            MoveTo(cur.X + dx, cur.Y + dy);
        }
        break;
    }
```

约定：`dry` 为真时**只校验、不产生输入**；参数用 `RequireInt`（必填）或 `GetInt`（带默认）取，越界用 `Clamp`；未知类型照现有写法抛 `new DeepDiveException("unknown action type: " + type, "bad_args")`。

**② SPEC：§1 的 `act` action 表**

| type | 字段 |
| --- | --- |
| `move_by` | `dx?:int, dy?:int`（相对当前光标，屏幕像素） |

**③ 测试：`test/` 里补一条**

单测层（任何平台）：参数结构在插件层被接受 / 被拒。

```js
import test from "node:test";
import assert from "node:assert/strict";
import { assertActions, toScreenActions, imageToScreen } from "../lib/coords.js";

test("move_by passes the plugin-side validation", () => {
  assert.doesNotThrow(() => assertActions([{ type: "move_by", dx: 10, dy: -5 }]));
});

test("move_by is not a coordinate type, so x/y stay untouched", () => {
  const shot = { screen: { x: 0, y: 0, w: 2560, h: 1440 }, image: { w: 1280, h: 720 } };
  const out = toScreenActions([{ type: "move_by", dx: 10, dy: -5 }], shot, "image");
  assert.equal(out[0].dx, 10); // 只有 move/click/drag/scroll 的 x/y/from/to 会被换算
  assert.equal(imageToScreen({ x: 100, y: 200 }, shot).x, 200);
});
```

Windows 集成层（真 host）：`arm` → `act [{type:"move_by", dx:20, dy:0}]` → 用 `hello` 或 `act` 回包里的 `cursor` 断言光标确实移动了；再补一条未 arm 时被拒（`kind:"not_armed"`）。

**④ 文档**：更新 [docs/architecture.md](docs/architecture.md) 的 action 表，以及 README 工具表里 `deepdive_act` 那一行的能力列表。

若新动作需要插件侧换算坐标，记得用 `image → screen` 的同一套公式（见 [docs/architecture.md](docs/architecture.md#8-坐标换算速查)），不要另造一套映射。

## 提交

- 一个 PR 一件事：加工具、加动作、修 bug 分开提。
- 提交信息写清「改了什么 + 为什么」；涉及协议字段就贴上 SPEC 的对应行。
- PR 描述里给出验证方式：跑了哪些命令、结果如何（Windows 上的 `doctor` 输出贴关键几行即可）。
- 改 `host/DeepDiveHost.cs` 记得附上 `node host/build.mjs --force` 之后的产物大小与可用性检查；`host/bin/` 是构建产物，不入库。

## 报问题

用 `.github/ISSUE_TEMPLATE/` 里的模板。带这些信息最省时间：Windows 版本、`node --version`、`node bin/deepdive.mjs doctor` 的输出、复现的确切工具调用（含参数）、以及 `kind`（错误类型）。
