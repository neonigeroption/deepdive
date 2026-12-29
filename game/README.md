# DeepDive 0.8.0 游戏搭档

Windows 10/11 x64。当前适配《酒鬼女神的酒诡》1.0.0，使用已经安装的游戏。安装包不含游戏、存档、屏幕截图或模型凭据。

## 使用

1. 准备已配置 OpenCode Go 的 DeepSeek Harness。下载并运行 DeepDive.Game.exe，或运行 node bin/deepdive.mjs game。第一次点击「打开游戏」时选择游戏根目录的 PUKEY_GODDESS_SHOT_TRICK.exe。
2. 先等游戏加载到主菜单，必要时在游戏内确认开场提示。游戏在左边，聊天框放右边。进入游戏后点击聊天面板，让游戏保持可见、非最小化并在后台。点「让 AI 玩」。AI 会自己移动蓝色光标、判断和操作。每段最多 24 次判断。也可以「走一步」或「指给我看」。
3. 在输入框打字按回车。代玩中发送新消息会打断旧决策，回复后继续。只聊天时不会自动启动代玩。发送“暂停”、在面板按 Esc 或按全局 Ctrl+Alt+F9 可以停止。快捷键冲突时以面板提示为准。
4. 点「悬浮条」或按 Ctrl+G 回桌面模式，会暂停代玩。在悬浮条按 Ctrl+G、输入 /game 或在托盘选择游戏搭档可以返回。退出整个应用请用托盘的「退出」。

## 性能和边界

捕获只针对已匹配的游戏窗口。一次任务复用一个 Windows Graphics Capture 会话，只在需要时把最新帧读回内存。Windows 可在捕获期间显示一圈边框，任务结束后消失。画面变化决定等待时间。已有选择的后续移动及特征明确的酒瓶选择界面可走本地判断，其他步骤交给模型。

两个模式共用独立的分层指针。游戏内通过窗口消息发出单步操作，部分指向动作对应游戏的方向键和确认键。蓝色箭头是 AI 的目标提示。桌面悬浮条具有更广泛的桌面和键盘权限。底层 DSH host 的已授权操作仍可使用真实键鼠。

UE 游戏可能自行移动系统鼠标。自动选杯仅适配 1600 × 900 窗口模式，会短暂移动后台游戏窗口使固定选杯位置对齐，期间显示静帧，再恢复位置。窗口可能闪动或改变层级。选杯期间鼠标移动、缩放变化或动画可能导致操作取消或误判。点「自动选杯」可切回手动选杯。游戏照常自动存档，模型可能认错数字、按钮和回合。请勿在其他程序同时控制游戏时使用。

## 数据和配置

游戏模式将问题、少量近期对话和游戏客户区截图发给 OpenCode Go 的 deepseek-v4.1-flash。桌面模式可读取桌面屏幕和控件。请先关闭敏感内容。余额开关及额度遵循你的 Go 订阅设置。

程序读取 DSH 凭据目录中的 OPENCODE_GO_API_KEY。游戏位置保存在 %LOCALAPPDATA%\DeepDive\game-directory.txt，也可设置 DEEPDIVE_GAME_DIR。程序启动游戏时若没有 %LOCALAPPDATA%\PUKEY_GODDESS_SHOT_TRICK\Saved\Config\Windows\UINavSettings.ini，会创建该文件，将 [/Script/UINavigation.UINavSettings] 的 MoveMouseToButtonPosition 设为 None。原文件有其他配置时不会覆盖。若要撤回，退出游戏并移除由此程序生成的这一个文件。未改游戏二进制。

## 从源码构建

在仓库根目录使用 PowerShell。要求 .NET Framework 4.8、Windows 10/11 SDK，编译过程同时使用 overlay/DeepDiveOverlay.cs 和 game 下的源文件。

~~~powershell
.\game\build.ps1
.\game\build.ps1 -Test
.\game\build.ps1 -Benchmark
~~~

-Test 不访问网络、不操作游戏。-Benchmark 另开自绘的 1600 × 900 测试窗，只捕获该窗口并报告初始化与连续取图耗时。测试不包含模型延迟。
