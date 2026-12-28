// DeepDiveOverlay — the "Skydive feel" front end for DeepDive.
//
// One always-running Windows bar (no tray icon): press Ctrl+Space, type a request,
// and the DeepSeek model through the DSH allowance watches the screen (GDI
// StretchBlt screenshot → JPEG → base64) and drives mouse and keyboard itself.
// You can queue new instructions while it works; Stop ends the task instantly.
//
// Single self-contained file, C# 5 only (csc 4.0.30319): no string interpolation,
// no ?. , no nameof, no expression-bodied members.
//
// Build:
//   csc /nologo /target:winexe /optimize+ /platform:anycpu /utf8output
//       /codepage:65001
//       /lib:<dir with System.Speech.dll>
//       /lib:%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF
//       /r:System.Windows.Forms.dll /r:System.Drawing.dll
//       /r:System.Web.Extensions.dll /r:System.Speech.dll
//       /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll
//       /out:bin\DeepDiveOverlay.exe DeepDiveOverlay.cs
// (overlay/build.mjs wires all of the references and /lib paths up.)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace DeepDive
{
    // ---- CLI options ------------------------------------------------------
    internal sealed class Options
    {
        public string Model;
        public string BaseUrl;
        public string Hotkey;
        public int MaxWidth;
        public string PrintConfigPath;
        public string UiaDumpPath;
        public string ActPath;
        public bool Smoke;
        public bool Version;
        public bool Voice;
        // SPEC6: --show <state> [--show-ms <ms>] puts the bar into one visual
        // state (no model call) and exits after the timer.
        public string Show;
        public int ShowMs;
    }

    // ---- resolved configuration -------------------------------------------
    internal sealed class Config
    {
        public string Model = "deepseek-v4.1-flash";
        public string BaseUrl = "";
        public string ApiKey = "";
        public string Session = "";
        public string Hotkey = "ctrl+alt+space";
        public int MaxWidth = 1280;
        public string ModelSource = "default";
        public string BaseUrlSource = "none";
        public string ApiKeySource = "none";
        public string SessionSource = "none";
        public string HotkeySource = "default";
        public string WidthSource = "default";
        public string DshHome = "";
        public string ActionSpeed = "balanced";
        public int ActionDelayMs = 80;
        public int ClickHoldMs = 15;
        public string ActionSpeedSource = "default";
        public string InstructionsPath = "";
    }

    // ---- config resolution (mirror lib/llm.js) ----------------------------
    internal static class ConfigResolver
    {
        private static string Env(string name)
        {
            try
            {
                string v = Environment.GetEnvironmentVariable(name);
                if (v == null) return null;
                v = v.Trim();
                return v.Length == 0 ? null : v;
            }
            catch { return null; }
        }

        private static string Unquote(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            if (s.Length >= 2)
            {
                char a = s[0], b = s[s.Length - 1];
                if ((a == '"' && b == '"') || (a == '\'' && b == '\''))
                    s = s.Substring(1, s.Length - 2);
            }
            int hash = s.IndexOf(" #", StringComparison.Ordinal);
            if (hash > 0) s = s.Substring(0, hash);
            return s.Trim();
        }

        private static string DshHome()
        {
            string h = Env("DSH_HOME");
            if (h != null) return h;
            string up = Env("USERPROFILE");
            if (up == null) up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up == null || up.Length == 0) return "";
            return Path.Combine(up, ".dsh");
        }

        private static string ScanCredentialFile(string path)
        {
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string t = lines[i].TrimStart();
                    if (!t.StartsWith("OPENCODE_GO_API_KEY:", StringComparison.Ordinal)) continue;
                    string v = Unquote(t.Substring("OPENCODE_GO_API_KEY:".Length));
                    if (v != null && v.Length > 0) return v;
                }
            }
            catch { }
            return null;
        }

        private static string FindKey(string home, out string source)
        {
            source = null;
            if (home.Length == 0) return null;
            string[] names = new string[] { "credentials.yaml", ".credentials.yaml" };
            for (int i = 0; i < names.Length; i++)
            {
                string path = Path.Combine(home, names[i]);
                if (!File.Exists(path)) continue;
                string key = ScanCredentialFile(path);
                if (key != null)
                {
                    source = path;
                    return key;
                }
            }
            return null;
        }

        // Only the opencode-go provider block: its baseURL and the optional
        // x-opencode-session header value.
        private static void ScanProviderBlock(string path, out string baseUrl, out string session)
        {
            baseUrl = null; session = null;
            string[] lines;
            try { lines = File.ReadAllLines(path, Encoding.UTF8); }
            catch { return; }

            int start = -1, indent = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimEnd();
                string trimmed = t.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                if (trimmed.StartsWith("opencode-go:", StringComparison.Ordinal))
                {
                    start = i;
                    indent = t.Length - trimmed.Length;
                    break;
                }
            }
            if (start < 0) return;

            for (int i = start + 1; i < lines.Length; i++)
            {
                string t = lines[i].TrimEnd();
                string trimmed = t.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                int ind = t.Length - trimmed.Length;
                if (ind <= indent) break;
                if (trimmed.StartsWith("baseURL:", StringComparison.Ordinal))
                {
                    baseUrl = Unquote(trimmed.Substring("baseURL:".Length));
                }
                else if (trimmed.StartsWith("x-opencode-session:", StringComparison.Ordinal))
                {
                    session = Unquote(trimmed.Substring("x-opencode-session:".Length));
                }
            }
            if (baseUrl != null) baseUrl = baseUrl.TrimEnd('/');
        }

        private static void FindProvider(string home, out string baseUrl, out string session, out string source)
        {
            baseUrl = null; session = null; source = null;
            if (home.Length == 0) return;

            List<string> candidates = new List<string>();
            string profiles = Path.Combine(home, "profiles");
            if (Directory.Exists(profiles))
            {
                string[] preferred = new string[] { "desktop", "web", "headless", "acp" };
                for (int i = 0; i < preferred.Length; i++)
                {
                    string f = Path.Combine(Path.Combine(profiles, preferred[i]), "cordis.patch.yml");
                    if (File.Exists(f)) candidates.Add(f);
                }
                try
                {
                    string[] dirs = Directory.GetDirectories(profiles);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string f = Path.Combine(dirs[i], "cordis.patch.yml");
                        if (File.Exists(f) && !candidates.Contains(f)) candidates.Add(f);
                    }
                }
                catch { }
            }
            string top = Path.Combine(home, "cordis.patch.yml");
            if (File.Exists(top)) candidates.Add(top);

            for (int i = 0; i < candidates.Count; i++)
            {
                string bu, se;
                ScanProviderBlock(candidates[i], out bu, out se);
                if (bu != null && bu.Length > 0)
                {
                    baseUrl = bu;
                    session = se;
                    source = candidates[i];
                    return;
                }
            }
        }

        public static Config Load(Options opt)
        {
            Config c = new Config();
            c.DshHome = DshHome();

            // 3. DSH allowance (lowest precedence of the three, applied first)
            string keySource;
            string key = FindKey(c.DshHome, out keySource);
            if (key != null)
            {
                c.ApiKey = key;
                c.ApiKeySource = keySource;
            }
            string bu, se, src;
            FindProvider(c.DshHome, out bu, out se, out src);
            if (bu != null)
            {
                c.BaseUrl = bu;
                c.BaseUrlSource = src;
            }
            if (se != null)
            {
                c.Session = se;
                c.SessionSource = src;
            }

            // 2. environment
            string ev = Env("DEEPDIVE_API_KEY");
            if (ev != null) { c.ApiKey = ev; c.ApiKeySource = "env:DEEPDIVE_API_KEY"; }
            ev = Env("DEEPDIVE_API_BASE");
            if (ev != null) { c.BaseUrl = ev; c.BaseUrlSource = "env:DEEPDIVE_API_BASE"; }
            ev = Env("DEEPDIVE_MODEL");
            if (ev != null) { c.Model = ev; c.ModelSource = "env:DEEPDIVE_MODEL"; }
            ev = Env("DEEPDIVE_HOTKEY");
            if (ev != null) { c.Hotkey = ev; c.HotkeySource = "env:DEEPDIVE_HOTKEY"; }
            ev = Env("DEEPDIVE_ACTION_SPEED");
            if (ev != null)
            {
                ApplyActionSpeed(c, ev);
                c.ActionSpeedSource = "env:DEEPDIVE_ACTION_SPEED";
            }
            else
            {
                ApplyActionSpeed(c, "balanced");
            }
            c.InstructionsPath = InstructionsFile();

            // 1b. Agent card settings files (SPEC6): ~/.deepdive/model.txt and
            // ~/.deepdive/speed.txt beat the environment, flags still win.
            string mf = ModelFile();
            string mv = ReadSetting(mf);
            if (mv != null) { c.Model = mv; c.ModelSource = mf; }
            string sf = SpeedFile();
            string sv = ReadSetting(sf);
            if (sv != null)
            {
                ApplyActionSpeed(c, sv);
                c.ActionSpeedSource = sf;
            }

            // 1. flags
            if (opt != null)
            {
                if (opt.Model != null && opt.Model.Length > 0) { c.Model = opt.Model; c.ModelSource = "flag:--model"; }
                if (opt.BaseUrl != null && opt.BaseUrl.Length > 0) { c.BaseUrl = opt.BaseUrl; c.BaseUrlSource = "flag:--base-url"; }
                if (opt.Hotkey != null && opt.Hotkey.Length > 0) { c.Hotkey = opt.Hotkey; c.HotkeySource = "flag:--hotkey"; }
                if (opt.MaxWidth > 0) { c.MaxWidth = opt.MaxWidth; c.WidthSource = "flag:--max-width"; }
            }
            if (c.BaseUrl != null) c.BaseUrl = c.BaseUrl.TrimEnd('/');
            return c;
        }

        private static void ApplyActionSpeed(Config c, string name)
        {
            string s = (name == null ? "" : name).Trim().ToLowerInvariant();
            if (s == "deliberate") { c.ActionSpeed = "deliberate"; c.ActionDelayMs = 180; c.ClickHoldMs = 40; return; }
            if (s == "fast") { c.ActionSpeed = "fast"; c.ActionDelayMs = 25; c.ClickHoldMs = 5; return; }
            c.ActionSpeed = "balanced";
            c.ActionDelayMs = 80;
            c.ClickHoldMs = 15;
        }

        // Public wrapper for the Agent card: writes _cfg.ActionDelayMs /
        // ClickHoldMs in place, so a running bar picks the new pace up at the
        // next action without a restart.
        public static void SetActionSpeed(Config c, string name)
        {
            if (c == null) return;
            ApplyActionSpeed(c, name);
        }

        private static string UserHome()
        {
            string up = Env("USERPROFILE");
            if (up == null || up.Length == 0) up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return up == null ? "" : up;
        }

        public static string ModelFile()
        {
            string up = UserHome();
            return up.Length == 0 ? "" : Path.Combine(Path.Combine(up, ".deepdive"), "model.txt");
        }

        public static string SpeedFile()
        {
            string up = UserHome();
            return up.Length == 0 ? "" : Path.Combine(Path.Combine(up, ".deepdive"), "speed.txt");
        }

        // First non-empty, non-comment line; null when the file is missing or blank.
        public static string ReadSetting(string path)
        {
            try
            {
                if (path == null || path.Length == 0) return null;
                if (!File.Exists(path)) return null;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string t = lines[i] == null ? "" : lines[i].Trim();
                    if (t.Length == 0) continue;
                    if (t.StartsWith("#", StringComparison.Ordinal)) continue;
                    return t;
                }
            }
            catch { }
            return null;
        }

        public static void WriteSetting(string path, string value)
        {
            try
            {
                if (path == null || path.Length == 0) return;
                string dir = Path.GetDirectoryName(path);
                if (dir != null && dir.Length > 0 && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, (value == null ? "" : value) + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        // %USERPROFILE%\.deepdive\instructions.md — re-read at every task start.
        public static string InstructionsFile()
        {
            string up = Env("USERPROFILE");
            if (up == null || up.Length == 0) up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up == null || up.Length == 0) return "";
            return Path.Combine(Path.Combine(Path.Combine(up, ".deepdive"), "instructions.md"));
        }

        public static string ReadInstructions(string path)
        {
            try
            {
                if (path == null || path.Length == 0) return "";
                if (!File.Exists(path)) return "";
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (text == null) return "";
                text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
                if (text.Length > 2000) text = text.Substring(0, 2000);
                return text;
            }
            catch { return ""; }
        }

        public static string MaskKey(string key)
        {
            if (key == null || key.Length == 0) return "(none)";
            string head = key.Length > 12 ? key.Substring(0, 6) : "";
            return head + "…(" + key.Length + " chars)";
        }

        public static Dictionary<string, object> Describe(Config c)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["version"] = Program.VERSION;
            d["model"] = c.Model;
            d["base_url"] = c.BaseUrl;
            d["hotkey"] = c.Hotkey;
            d["max_width"] = c.MaxWidth;
            d["api_key"] = MaskKey(c.ApiKey);
            d["api_key_present"] = c.ApiKey != null && c.ApiKey.Length > 0;
            d["api_key_source"] = c.ApiKeySource;
            d["base_url_source"] = c.BaseUrlSource;
            d["model_source"] = c.ModelSource;
            d["hotkey_source"] = c.HotkeySource;
            d["max_width_source"] = c.WidthSource;
            d["x_opencode_session"] = c.Session;
            d["dsh_home"] = c.DshHome;
            d["action_speed"] = c.ActionSpeed;
            d["action_delay_ms"] = c.ActionDelayMs;
            d["click_hold_ms"] = c.ClickHoldMs;
            d["action_speed_source"] = c.ActionSpeedSource;
            d["instructions_path"] = c.InstructionsPath;
            return d;
        }
    }

    // ---- Win32 ------------------------------------------------------------
    internal sealed class OverlayForm : Form
    {
        public const int PHASE_IDLE = 0;
        public const int PHASE_WORKING = 1;
        public const int PHASE_PAUSED = 2;
        public const int PHASE_DONE = 3;
        public const int PHASE_ERROR = 4;

        private const int HOTKEY_ID = 0x4D44;
        private const int HOTKEY_ID2 = 0x4D45;
        private const int HOTKEY_ID3 = 0x4D46;  // Ctrl+Alt+Q  panic (alias)
        private const int HOTKEY_ID4 = 0x4D47;  // Ctrl+Alt+Esc panic (alias)
        private const int MOD_ALT = 0x0001;
        private const int MOD_CONTROL = 0x0002;
        private const int MOD_SHIFT = 0x0004;
        private const int MOD_WIN = 0x0008;
        private const int MOD_NOREPEAT = 0x4000;
        private const int WM_HOTKEY = 0x0312;

        private const int MAX_STEPS = 40;
        private const int MAX_ACTIONS = 8;
        private const int MAX_TOKENS = 1200;
        private const int HTTP_TIMEOUT_MS = 120000;
        private const int PAUSE_SETTLE_MS = 700;

        // Skydive palette (SPEC4): dark glass capsule #272727, placeholder #686868,
        // caption #747474, white text.
        private static readonly Color ColBg = Color.FromArgb(0x27, 0x27, 0x27);
        private static readonly Color ColText = Color.White;
        private static readonly Color ColMuted = Color.FromArgb(0x9C, 0x9C, 0x9C);
        private static readonly Color ColHint = Color.FromArgb(0x68, 0x68, 0x68);
        private static readonly Color ColCaption = Color.FromArgb(0x74, 0x74, 0x74);
        private static readonly Color ColButton = Color.FromArgb(0x27, 0x27, 0x27);

        // SPEC4 geometry, DIP (multiplied by dpi/96 * zoom at layout time).
        private const int PANEL_W_DIP = 600;
        private const int PANEL_H_DIP = 136;
        private const int PANEL_GROW_DIP = 300;
        private const int TRANSCRIPT_CARD_Y_DIP = 130;
        private const int TRANSCRIPT_MAX_H_DIP = 230;
        private const int TRANSCRIPT_MAX_LINES = 200;
        private const int CLOSE_DISC_DIP = 40;
        private const int CAP_X_DIP = 20;
        private const int CAP_Y_DIP = 16;
        private const int CAP_W_DIP = 560;
        private const int CAP_H_DIP = 56;
        private const int STAT_X_DIP = 20;
        private const int STAT_Y_DIP = 80;
        private const int STAT_W_DIP = 560;
        private const int STAT_H_DIP = 40;
        private const int BTN_DIP = 38;
        private const float ZOOM_MIN = 0.7f;
        private const float ZOOM_MAX = 1.6f;

        private const string SystemPrompt = @"你是 DeepDive，一个能看屏幕、并替用户操作 Windows 电脑的助手（和 Skydive 一样的用法）。
每一步你都会收到一张当前屏幕的截图。请用 JSON 回答，不要输出 JSON 以外的内容：
{""thought"": ""一句话说明你要做什么"", ""actions"": [ ... ], ""done"": false}
actions 里每个动作是一个对象，坐标一律是这张截图里的像素坐标（截图尺寸会写在每步说明里）：
  {""type"":""move"",""x"":1,""y"":2}
  {""type"":""click"",""x"":1,""y"":2,""button"":""left"",""count"":1}
  {""type"":""drag"",""from"":{""x"":..,""y"":..},""to"":{""x"":..,""y"":..},""duration_ms"":300}
  {""type"":""scroll"",""x"":..,""y"":..,""dy"":3,""dx"":0}
  {""type"":""type"",""text"":""你好""}
  {""type"":""key"",""keys"":[""ctrl"",""shift"",""s""]}
  {""type"":""click_text"",""text"":""保存"",""role"":""button"",""index"":0,""count"":1}
  {""type"":""set_text"",""text"":""文档"",""value"":""要输入的文字""}
  {""type"":""focus_window"",""title"":""记事本""}
  {""type"":""launch"",""target"":""notepad""}
  {""type"":""paste"",""text"":""要粘贴的文字""}
  {""type"":""clipboard_get""}
  {""type"":""list_windows""}
  {""type"":""wait"",""ms"":500}
一次可以给 0~8 个动作。用 done:true 表示任务完成（最后一轮 actions 可为空）。
每步说明里会附一段 [UI] 控件清单（当前前台窗口，控件名 + 类型 + 屏幕坐标 @x,y wxh）。
能用 click_text / set_text / focus_window / launch / paste 就别硬猜坐标；坐标类动作才用截图里量出来的像素。
set_text 只改 Edit/Document 控件的值；click_text 的 text 是包含匹配（不分大小写），role 可填 button/edit/menuitem/tabitem/hyperlink/checkbox/radio/listitem。
clipboard_get 读当前剪贴板文本、list_windows 列当前可见窗口标题，两者的结果会以「上一步结果: …」写进下一步的说明里。
看不见的、拿不准的就再看一次：actions 为空、done:false 就会继续下一步。
窗口标题可能是英文（如 Notepad、无标题 - Notepad）也可能带前缀，一律以 [UI] 清单里的名字为准；找不到窗口时错误信息会列出当前可见窗口。
某个动作失败时不要放弃：错误会以「动作 X 失败: …」附在下一步里，照着提示换正确的标题/控件名/坐标再试。
用户用中文提问就用中文回答，用英文提问就用英文回答。";

        // ---- Win32 --------------------------------------------------------
        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x1000;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        // ---- virtual pointer: window messages (never moves the system cursor) ----
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_LBUTTONDBLCLK = 0x0203;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_RBUTTONDBLCLK = 0x0206;
        private const uint WM_MBUTTONDOWN = 0x0207;
        private const uint WM_MBUTTONUP = 0x0208;
        private const uint WM_MBUTTONDBLCLK = 0x0209;
        private const uint WM_MOUSEWHEEL = 0x020A;
        private const uint WM_MOUSEHWHEEL = 0x020E;
        private const int MK_LBUTTON = 0x0001;
        private const int MK_RBUTTON = 0x0002;
        private const int MK_MBUTTON = 0x0010;
        private const uint CWP_SKIPINVISIBLE = 0x0001;
        private const uint CWP_SKIPDISABLED = 0x0002;
        private const uint CWP_SKIPTRANSPARENT = 0x0004;

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")]
        private static extern IntPtr ChildWindowFromPointEx(IntPtr hwndParent, Point pt, uint flags);
        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref Point pt);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        // GDI capture + downscale in one StretchBlt (same approach as the host).
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
            IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")]
        private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, out Point pt);
        private const int HALFTONE = 4;
        private const uint SRCCOPY = 0x00CC0020;

        // ---- UI -----------------------------------------------------------
        private readonly Config _cfg;
        private readonly bool _smoke;
        private TextBox _input;
        private Label _hint;
        private GlyphButton _stopBtn;
        private GlyphButton _micBtn;
        private Font _fontInput;
        private Font _fontCaption;
        private Font _fontStatus;
        private System.Windows.Forms.Timer _pollTimer;
        private System.Windows.Forms.Timer _blinkTimer;
        private System.Windows.Forms.Timer _smokeTimer;

        // ---- layout / paint state -----------------------------------------
        private float _dpi = 1f;
        private float _zoom = 1f;
        private bool _layingOut;
        private string _statusText = "";
        private bool _dragging;
        private Point _dragStart;
        private Point _dragOrigin;
        private bool _cursorEnabled = true;
        private int _cursorSpawn;

        // ---- state --------------------------------------------------------
        private readonly JavaScriptSerializer _json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 100 };
        private readonly Queue<string> _queue = new Queue<string>();
        private volatile bool _stop;
        private volatile bool _busy;
        private int _phase = PHASE_IDLE;
        private bool _blink;
        private int _lastEscTick;
        private int _agentX;
        private int _agentY;
        private SpeechRecognitionEngine _recognizer;
        private bool _voiceOn;
        // ---- SPEC5: listening state / output card / transcript -----------
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private System.Windows.Forms.Timer _animTimer;
        private Font _fontEars;        // "I'm all ears…" 17pt semibold
        private Font _fontHyp;         // live hypothesis 16pt
        private Font _fontCardHead;    // "输出" 12pt
        private Font _fontCardLine;    // transcript lines 12pt
        private bool _listening;
        private string _hypothesis = "";
        private long _hypothesisSince;
        private volatile float _sample;   // 0..1 from AudioLevelUpdated
        private float _level;             // 0..1 eased (0.12 s)
        private bool _expanded;
        private bool _hasOutput;
        private readonly List<string> _transcript = new List<string>();
        private readonly object _transcriptLock = new object();
        // Last known position of the USER's system cursor. CheckPause compares
        // GetCursorPos against this to tell whether the user moved the mouse.
        private int _lastSysX;
        private int _lastSysY;
        private bool _hasLastSys;
        // ---- SPEC6: idle pill row / Agent card / tray / --show ------------
        private Font _fontPill;        // 16pt semibold model capsule
        private Font _fontPillSmall;   // 13pt hotkey capsule
        private List<IdlePill> _idlePills;
        private string _shapeKey;
        private long _statusUntil;     // timed status (ms on _clock); 0 = none
        private AgentCardWindow _card;
        private int _cardClosedTick;
        private bool _showMode;
        private System.Windows.Forms.Timer _showTimer;

        internal const int PILL_KIND_MODEL = 0;
        internal const int PILL_KIND_HOTKEY = 1;
        internal const int PILL_KIND_GEAR = 2;
        internal const int PILL_KIND_WARN = 3;
        private const int PILL_H_DIP = 40;
        private const int PILL_GAP_DIP = 8;
        private const int PILL_PAD_DIP = 18;
        private const int GEAR_DIP = 40;

        internal sealed class IdlePill
        {
            public int Kind;
            public string Text;
            public RectangleF R;
        }

        public OverlayForm(Config cfg, bool smoke) : this(cfg, smoke, false)
        {
        }

        // headless: no window, no timers — used by --act so the same
        // ExecuteAction/RunAction code runs without opening the overlay.
        // With DEEPDIVE_TEST_CURSOR=1 the cursor companion is shown anyway.
        private OverlayForm(Config cfg, bool smoke, bool headless)
        {
            _cfg = cfg;
            _smoke = smoke;
            _cursorEnabled = !headless || EnvFlag("DEEPDIVE_TEST_CURSOR");
            if (headless) return;
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = ColBg;
            KeyPreview = true;
            // The bar repaints at ~20 fps while listening / running; without a
            // back buffer every Invalidate() flashes the whole rounded window.
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint, true);
            DoubleBuffered = true;
            Text = "DeepDive Overlay";
            Font = PickFont("Microsoft YaHei UI", 9f);
            _dpi = DetectDpi();
            _zoom = LoadZoom();
            BuildUi();
            ApplyLayout();
            PlaceInitial();
        }

        // Headless runner for --act: actions execute through the exact same
        // ExecuteAction/RunAction path, with no overlay window and no model.
        public static OverlayForm CreateHeadless(Config cfg)
        {
            return new OverlayForm(cfg, false, true);
        }

        private static bool EnvFlag(string name)
        {
            try
            {
                string v = Environment.GetEnvironmentVariable(name);
                if (v == null) return false;
                v = v.Trim().ToLowerInvariant();
                return v.Length > 0 && v != "0" && v != "false" && v != "no" && v != "off";
            }
            catch { return false; }
        }

        // ---- agent cursor plumbing ----------------------------------------
        // The companion lives in its own always-on-top layered window driven by
        // CursorCompanion (see the bottom of this file). These three calls are
        // the only contact points from the action loop.
        private void CursorShow(int sx, int sy)
        {
            if (!_cursorEnabled) return;
            // First spawn of a task sits down-right of the real cursor (36 DIP);
            // every further spawn steps by another 24 / 28 DIP.
            int ox = 36 + 24 * _cursorSpawn;
            int oy = 36 + 28 * _cursorSpawn;
            _cursorSpawn++;
            Point p = new Point(sx + ox, sy + oy);
            Rectangle vs = SystemInformation.VirtualScreen;
            if (p.X < vs.Left + 60) p.X = vs.Left + 60;
            if (p.Y < vs.Top + 60) p.Y = vs.Top + 60;
            if (p.X > vs.Right - 80) p.X = vs.Right - 80;
            if (p.Y > vs.Bottom - 80) p.Y = vs.Bottom - 80;
            CursorCompanion.BeginRun(p.X, p.Y);
        }

        private void CursorHide()
        {
            if (!_cursorEnabled) return;
            CursorCompanion.EndRun();
        }

        private void CursorSlide(int sx, int sy)
        {
            if (!_cursorEnabled) return;
            CursorCompanion.Point(sx, sy);
        }

        // Record a system cursor position we ourselves just created (only the
        // real fallback path ever touches the system pointer), so CheckPause
        // does not mistake it for user motion.
        private void SyncSysCursor(int x, int y)
        {
            _lastSysX = x;
            _lastSysY = y;
            _hasLastSys = true;
        }

        // ---- fonts --------------------------------------------------------
        private static Font PickFont(string family, float size)
        {
            try
            {
                FontFamily ff = new FontFamily(family);
                return new Font(ff, size);
            }
            catch { }
            try { return new Font("Segoe UI", size); }
            catch { }
            return new Font(FontFamily.GenericSansSerif, size);
        }

        private static Font PickFont(string family, float size, FontStyle style)
        {
            try
            {
                FontFamily ff = new FontFamily(family);
                return new Font(ff, size, style);
            }
            catch { }
            try { return new Font("Segoe UI", size, style); }
            catch { }
            return new Font(FontFamily.GenericSansSerif, size, style);
        }

        // Point sizes scale with the zoom only: GDI+ already renders a point size
        // at the device DPI, so fonts need no extra dpi factor.
        private Font UiFont(float pt, bool semibold)
        {
            float size = pt * _zoom;
            if (semibold)
            {
                Font f = PickFont("Microsoft YaHei UI", size, FontStyle.Bold);
                return f;
            }
            return PickFont("Microsoft YaHei UI", size, FontStyle.Regular);
        }

        private int S(float dip)
        {
            return (int)Math.Round(dip * _dpi * _zoom);
        }

        private static float DetectDpi()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float d = g.DpiX / 96f;
                    if (d < 0.5f || d > 4f) return 1f;
                    return d;
                }
            }
            catch { return 1f; }
        }

        // ---- remembered zoom / position ------------------------------------
        private static string ConfigDir()
        {
            string up = Environment.GetEnvironmentVariable("USERPROFILE");
            if (up == null || up.Length == 0) up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up == null || up.Length == 0) return "";
            return Path.Combine(up, ".deepdive");
        }

        private static string PosFile()
        {
            string d = ConfigDir();
            return d.Length == 0 ? "" : Path.Combine(d, "overlay-pos.txt");
        }

        private static string ScaleFile()
        {
            string d = ConfigDir();
            return d.Length == 0 ? "" : Path.Combine(d, "overlay-scale.txt");
        }

        private static float LoadZoom()
        {
            try
            {
                string f = ScaleFile();
                if (f.Length == 0 || !File.Exists(f)) return 1f;
                float v;
                if (!float.TryParse(File.ReadAllText(f).Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out v)) return 1f;
                if (v < ZOOM_MIN) v = ZOOM_MIN;
                if (v > ZOOM_MAX) v = ZOOM_MAX;
                return v;
            }
            catch { return 1f; }
        }

        private void SaveZoom()
        {
            try
            {
                string f = ScaleFile();
                if (f.Length == 0) return;
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, _zoom.ToString("0.0", CultureInfo.InvariantCulture) + "\n",
                    new UTF8Encoding(false));
            }
            catch { }
        }

        private static bool LoadPos(out Point p)
        {
            p = Point.Empty;
            try
            {
                string f = PosFile();
                if (f.Length == 0 || !File.Exists(f)) return false;
                string[] parts = File.ReadAllText(f).Trim()
                    .Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return false;
                int x, y;
                if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) return false;
                if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y)) return false;
                p = new Point(x, y);
                return true;
            }
            catch { return false; }
        }

        private void SavePos()
        {
            try
            {
                string f = PosFile();
                if (f.Length == 0) return;
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, Location.X + "," + Location.Y + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        // ---- layout -------------------------------------------------------
        private void BuildUi()
        {
            _input = new TextBox();
            _input.BorderStyle = BorderStyle.None;
            _input.BackColor = ColBg;
            _input.ForeColor = ColText;
            _input.MaxLength = 2000;
            _input.TabStop = true;
            _input.TextChanged += OnInputTextChanged;
            _input.GotFocus += OnInputGotFocus;
            _input.LostFocus += OnInputLostFocus;
            Controls.Add(_input);

            _hint = new Label();
            _hint.AutoSize = false;
            _hint.BackColor = ColBg;
            _hint.ForeColor = ColHint;
            _hint.TextAlign = ContentAlignment.MiddleLeft;
            _hint.Cursor = Cursors.IBeam;
            _hint.Text = "Tell DeepDive what to do";
            _hint.Click += OnHintClick;
            Controls.Add(_hint);
            _hint.BringToFront();

            _micBtn = new GlyphButton();
            _micBtn.Kind = GlyphButton.KindMic;
            _micBtn.Click += OnMicClick;
            Controls.Add(_micBtn);

            _stopBtn = new GlyphButton();
            _stopBtn.Kind = GlyphButton.KindStop;
            _stopBtn.Click += OnStopClick;
            Controls.Add(_stopBtn);

            MouseDown += OnBarMouseDown;
            MouseMove += OnBarMouseMove;
            MouseUp += OnBarMouseUp;

            // SPEC6: idle clears the status text so the pill row takes over.
            _statusText = "";

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 50;
            _pollTimer.Tick += OnPollTick;
            _pollTimer.Start();

            _blinkTimer = new System.Windows.Forms.Timer();
            _blinkTimer.Interval = 500;
            _blinkTimer.Tick += OnBlinkTick;
            _blinkTimer.Start();

            _smokeTimer = new System.Windows.Forms.Timer();
            _smokeTimer.Interval = 1500;
            _smokeTimer.Tick += OnSmokeTick;
            if (_smoke) Shown += OnFirstShown;

            // 30 Hz repaint clock: the listening level meter and the running
            // shimmer both move, everything else stays still.
            _animTimer = new System.Windows.Forms.Timer();
            _animTimer.Interval = 50;
            _animTimer.Tick += OnAnimTick;
            _animTimer.Start();
        }

        // Everything in SPEC4 is a DIP number: px = dip * dpi/96 * zoom.
        private void ApplyLayout()
        {
            if (_layingOut || _input == null) return;
            _layingOut = true;
            try
            {
                int panelH = PANEL_H_DIP + (_expanded ? PANEL_GROW_DIP : 0);
                ClientSize = new Size(S(PANEL_W_DIP), S(panelH));
                BackColor = ColBg;

                // Fonts are swapped, never disposed: WinForms keeps a cache of the
                // control's font handle and Font.ToHfont() on a disposed Font
                // throws ArgumentException. A zoom change only creates three.
                Font fIn = UiFont(17f, false);
                Font fCap = UiFont(11f, true);
                Font fStat = UiFont(16f, true);
                _fontInput = fIn;
                _fontCaption = fCap;
                _fontStatus = fStat;
                _fontEars = UiFont(17f, true);
                _fontHyp = UiFont(16f, false);
                _fontCardHead = UiFont(12f, true);
                _fontCardLine = UiFont(12f, false);
                _fontPill = UiFont(16f, true);
                _fontPillSmall = UiFont(13f, false);
                _idlePills = null;

                _input.Font = fIn;
                _input.BackColor = ColBg;
                _input.ForeColor = ColText;
                int capX = S(CAP_X_DIP);
                int capY = S(CAP_Y_DIP);
                int inX = capX + S(22);
                int inW = S(430);
                int inY = capY + S(24);
                int inH = _input.PreferredHeight;
                _input.SetBounds(inX, inY, inW, inH);

                _hint.Font = fIn;
                _hint.BackColor = ColBg;
                _hint.ForeColor = ColHint;
                _hint.SetBounds(inX + 1, inY, inW - 2, inH);

                _micBtn.SetBounds(capX + S(464), capY + S(9), S(BTN_DIP), S(BTN_DIP));
                _stopBtn.SetBounds(capX + S(514), capY + S(9), S(BTN_DIP), S(BTN_DIP));

                // The window is the three pills: capsule + status row (or the
                // idle pill row, SPEC6), plus the transcript card while expanded.
                _shapeKey = null;
                ApplyRegion();
            }
            finally { _layingOut = false; }
            Invalidate(true);
        }

        // ---- SPEC6: window shape -------------------------------------------
        // Rebuilt whenever the row it shows changes (idle pills vs status pill).
        // Only assigns Region when the shape actually changed: a Region swap
        // repaints the whole window.
        private void ApplyRegion()
        {
            if (_input == null) return;
            string key = ShapeKey();
            if (key == _shapeKey) return;
            _shapeKey = key;
            try
            {
                using (GraphicsPath both = new GraphicsPath())
                {
                    using (GraphicsPath a = Gfx.RoundRect(
                        new RectangleF(S(CAP_X_DIP), S(CAP_Y_DIP), S(CAP_W_DIP), S(CAP_H_DIP)), S(28)))
                        both.AddPath(a, false);
                    if (IdleRowActive())
                    {
                        List<IdlePill> pills = LayoutIdleRow();
                        for (int i = 0; i < pills.Count; i++)
                        {
                            RectangleF rr = pills[i].R;
                            if (pills[i].Kind == PILL_KIND_GEAR)
                            {
                                using (GraphicsPath d = new GraphicsPath())
                                {
                                    d.AddEllipse(rr);
                                    both.AddPath(d, false);
                                }
                            }
                            else
                            {
                                using (GraphicsPath p = Gfx.RoundRect(rr, rr.Height / 2f))
                                    both.AddPath(p, false);
                            }
                        }
                    }
                    else
                    {
                        using (GraphicsPath b = Gfx.RoundRect(StatusRect(), S(20)))
                            both.AddPath(b, false);
                    }
                    if (_expanded)
                    {
                        using (GraphicsPath c = Gfx.RoundRect(TranscriptCardRect(), S(20)))
                            both.AddPath(c, false);
                    }
                    Region oldRegion = Region;
                    Region r = new Region(both);
                    Region = r;
                    if (oldRegion != null) { try { oldRegion.Dispose(); } catch { } }
                }
            }
            catch (Exception ex) { Diag.Log("region", ex); }
        }

        private string ShapeKey()
        {
            return (IdleRowActive() ? "I" : "S") + (_expanded ? "E" : "-");
        }

        // The idle pill row replaces the status pill when nothing is running,
        // no output card is up and no transient status message is showing.
        private bool IdleRowActive()
        {
            if (_listening || _busy || _hasOutput) return false;
            if (_phase != PHASE_IDLE) return false;
            return _statusText == null || _statusText.Length == 0;
        }

        // ---- SPEC6: idle pill row layout -----------------------------------
        // 40-DIP pills, 8 DIP apart, centred inside the 560 DIP status strip:
        // model capsule | hotkey capsule | 40 round gear disc (| ⚠ 未配置).
        private List<IdlePill> LayoutIdleRow()
        {
            if (_idlePills != null) return _idlePills;
            List<IdlePill> list = new List<IdlePill>();
            _idlePills = list;
            if (_fontPill == null || _fontPillSmall == null) return list;

            string model = _cfg.Model == null || _cfg.Model.Length == 0 ? "(未配置)" : _cfg.Model;
            string hot = "\u2318 " + DisplayHotkey(_cfg.Hotkey);
            string modelText = "\u25C8 " + model;
            bool warn = _cfg.ApiKey == null || _cfg.ApiKey.Length == 0 || _cfg.Model == null || _cfg.Model.Length == 0;

            float wModel, wHot, wWarn = 0f;
            try
            {
                float dpi = 96f * (_dpi <= 0.1f ? 1f : _dpi);
                using (Bitmap bmp = new Bitmap(4, 4))
                {
                    bmp.SetResolution(dpi, dpi);
                    using (Graphics g = Graphics.FromImage(bmp))
                    using (StringFormat sf = StringFormat.GenericTypographic)
                    {
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        wModel = g.MeasureString(modelText, _fontPill, 4096, sf).Width;
                        wHot = g.MeasureString(hot, _fontPillSmall, 4096, sf).Width;
                        if (warn) wWarn = g.MeasureString("\u26A0 未配置", _fontPillSmall, 4096, sf).Width;
                    }
                }
            }
            catch { wModel = S(220); wHot = S(150); }

            float pad = S(PILL_PAD_DIP);
            float gap = S(PILL_GAP_DIP);
            float h = S(PILL_H_DIP);
            float wM = wModel + pad * 2f;
            float wH = wHot + pad * 2f;
            float wG = S(GEAR_DIP);
            float wW = warn ? wWarn + pad * 2f : 0f;
            float total = wM + gap + wH + gap + wG + (warn ? gap + wW : 0f);

            float avail = S(STAT_W_DIP);
            if (total > avail)
            {
                // Shrink the model capsule first (its text gets ellipsised in paint).
                wM -= (total - avail) + 2f;
                if (wM < S(90)) wM = S(90);
                total = wM + gap + wH + gap + wG + (warn ? gap + wW : 0f);
            }

            float x = S(STAT_X_DIP) + (avail - total) / 2f;
            float y = S(STAT_Y_DIP);
            if (x < S(STAT_X_DIP)) x = S(STAT_X_DIP);

            IdlePill m = new IdlePill();
            m.Kind = PILL_KIND_MODEL;
            m.Text = modelText;
            m.R = new RectangleF(x, y, wM, h);
            list.Add(m);
            x += wM + gap;

            IdlePill k = new IdlePill();
            k.Kind = PILL_KIND_HOTKEY;
            k.Text = hot;
            k.R = new RectangleF(x, y, wH, h);
            list.Add(k);
            x += wH + gap;

            IdlePill gear = new IdlePill();
            gear.Kind = PILL_KIND_GEAR;
            gear.R = new RectangleF(x, y, wG, h);
            list.Add(gear);
            x += wG + gap;

            if (warn)
            {
                IdlePill p = new IdlePill();
                p.Kind = PILL_KIND_WARN;
                p.Text = "\u26A0 未配置";
                p.R = new RectangleF(x, y, wW, h);
                list.Add(p);
            }
            return list;
        }

        // ---- SPEC6: idle pill row paint ------------------------------------
        private void PaintIdleRow(Graphics g)
        {
            List<IdlePill> pills = LayoutIdleRow();
            for (int i = 0; i < pills.Count; i++)
            {
                IdlePill p = pills[i];
                if (p.Kind == PILL_KIND_GEAR)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                        g.FillEllipse(b, p.R);
                    using (Pen pen = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
                        g.DrawEllipse(pen, p.R);
                    PaintGear(g, p.R);
                    continue;
                }
                using (GraphicsPath path = Gfx.RoundRect(p.R, p.R.Height / 2f))
                {
                    using (SolidBrush b = new SolidBrush(ColBg)) g.FillPath(b, path);
                    using (Pen pen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f)) g.DrawPath(pen, path);
                }
                if (p.Kind == PILL_KIND_GEAR) continue;
                Font f = p.Kind == PILL_KIND_MODEL ? _fontPill : _fontPillSmall;
                if (f == null) continue;
                Color c = p.Kind == PILL_KIND_MODEL ? ColText : ColMuted;
                if (p.Kind == PILL_KIND_WARN) c = Color.FromArgb(0xE0, 0xB3, 0x4A);
                using (SolidBrush b = new SolidBrush(c))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Alignment = StringAlignment.Center;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    RectangleF tr = new RectangleF(p.R.X + S(10), p.R.Y, p.R.Width - S(20), p.R.Height);
                    g.DrawString(p.Text ?? "", f, b, tr, sf);
                }
            }
        }

        // 8-tooth gear in the middle of the 40 DIP disc: ring + teeth.
        private void PaintGear(Graphics g, RectangleF r)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float rad = r.Width * 0.20f;
            float hole = rad * 0.44f;
            Color c = Color.FromArgb(0xE0, 0xE6, 0xE6, 0xE6);
            using (SolidBrush b = new SolidBrush(c))
            {
                for (int i = 0; i < 8; i++)
                {
                    GraphicsState st = g.Save();
                    try
                    {
                        g.TranslateTransform(cx, cy);
                        g.RotateTransform(i * 45f);
                        float tw = rad * 0.34f, th = rad * 0.44f;
                        g.FillRectangle(b, -tw / 2f, -rad - th * 0.62f, tw, th);
                    }
                    finally { g.Restore(st); }
                }
                using (GraphicsPath ring = new GraphicsPath(FillMode.Alternate))
                {
                    ring.AddEllipse(cx - rad, cy - rad, rad * 2f, rad * 2f);
                    ring.AddEllipse(cx - hole, cy - hole, hole * 2f, hole * 2f);
                    g.FillPath(b, ring);
                }
            }
        }

        private void PlaceInitial()
        {
            Point p;
            if (LoadPos(out p))
            {
                Location = ClampToScreen(p);
                return;
            }
            PlaceTopCenter();
        }

        private Point ClampToScreen(Point loc)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            int maxX = vs.Right - Width;
            int maxY = vs.Bottom - Height;
            int x = loc.X, y = loc.Y;
            if (x < vs.Left) x = vs.Left;
            if (x > maxX) x = maxX;
            if (y < vs.Top) y = vs.Top;
            if (y > maxY) y = maxY;
            return new Point(x, y);
        }

        private void PlaceTopCenter()
        {
            Screen scr = Screen.FromPoint(CursorPos());
            Rectangle wa = scr.WorkingArea;
            int x = wa.X + (wa.Width - Width) / 2;
            int y = wa.Y + S(24);
            Location = ClampToScreen(new Point(x, y));
        }

        // ---- painting ------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            try
            {
                PaintBar(e.Graphics);
            }
            catch (Exception ex)
            {
                Diag.Log("bar-paint", ex);
            }
        }

        private void PaintBar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            // capsule
            RectangleF cap = new RectangleF(S(CAP_X_DIP), S(CAP_Y_DIP), S(CAP_W_DIP), S(CAP_H_DIP));
            using (GraphicsPath p = Gfx.RoundRect(cap, S(28)))
            {
                using (SolidBrush b = new SolidBrush(ColBg)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }

            if (_listening) PaintListenRow(g, cap);
            else PaintInputRow(g);

            if (IdleRowActive()) PaintIdleRow(g);
            else PaintStatus(g);
            if (_expanded) PaintTranscript(g);
        }

        // caption ("新任务" / "给正在跑的任务补充") — the normal input row.
        private void PaintInputRow(Graphics g)
        {
            if (_fontCaption == null) return;
            using (SolidBrush b = new SolidBrush(ColCaption))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Near;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                RectangleF r = new RectangleF(S(CAP_X_DIP + 22), S(CAP_Y_DIP + 4), S(CAP_W_DIP - 44), S(22));
                g.DrawString(_busy ? "给正在跑的任务补充" : "新任务", _fontCaption, b, r, sf);
            }
        }

        // ---- SPEC5: listening row (Skydive "listening") --------------------
        // Left "I'm all ears…" 17pt semibold, middle live hypothesis 16pt,
        // right the 6-bar level meter, bottom edge an accent glow clipped to the
        // capsule.
        private void PaintListenRow(Graphics g, RectangleF cap)
        {
            float cy = cap.Y + cap.Height / 2f;
            if (_fontEars != null)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xF2, 255, 255, 255)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Alignment = StringAlignment.Near;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    RectangleF r = new RectangleF(cap.X + S(22), cy - S(16), S(188), S(32));
                    g.DrawString("I'm all ears…", _fontEars, b, r, sf);
                }
            }
            string hyp = HypothesisDisplay();
            if (_fontHyp != null && hyp.Length > 0)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xE0, 255, 255, 255)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Alignment = StringAlignment.Near;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    RectangleF r = new RectangleF(cap.X + S(214), cy - S(15), S(196), S(30));
                    g.DrawString(hyp, _fontHyp, b, r, sf);
                }
            }
            DrawLevelMeter(g, cap.X + S(438), cy);
            PaintListenGlow(g, cap);
        }

        // Head-truncated: once 12 characters accumulate only the newest 11 are
        // shown, prefixed with an ellipsis, so the newest syllables stay visible.
        private string HypothesisDisplay()
        {
            string h = _hypothesis == null ? "" : _hypothesis;
            if (h.Length >= 12) h = "…" + h.Substring(h.Length - 11);
            return h;
        }

        // 6 bars, 3.5 DIP wide, 3 DIP apart, centred on the capsule midline,
        // 4..26 pt tall: h = 4 + 22 * v.
        private void DrawLevelMeter(Graphics g, float cx, float cy)
        {
            double t = _clock.ElapsedMilliseconds / 1000.0;
            float s = _level;
            float loud = (s - 0.12f) / 0.88f;
            if (loud < 0f) loud = 0f;
            if (loud > 1f) loud = 1f;
            float[] profile = new float[] { 0.55f, 0.85f, 1.0f, 0.92f, 0.72f, 0.5f };
            float bw = S(3.5f);
            float gap = S(3f);
            float total = 6f * bw + 5f * gap;
            float x0 = cx - total / 2f;
            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)Math.Round(255 * 0.62), Color.White)))
            {
                for (int i = 0; i < 6; i++)
                {
                    double breath = 0.14 + 0.14 * (0.5 + 0.5 * Math.Sin(2.2 * t + 0.8 * i));
                    double ripple = 0.5 + 0.5 * Math.Sin(6.0 * t + 1.1 * i);
                    double v = breath + loud * profile[i] * (0.7 + 0.3 * ripple);
                    if (v > 1.0) v = 1.0;
                    if (v < 0.0) v = 0.0;
                    float h = S((float)(4.0 + 22.0 * v));
                    RectangleF r = new RectangleF(x0 + i * (bw + gap), cy - h / 2f, bw, h);
                    using (GraphicsPath p = Gfx.RoundRect(r, bw / 2f))
                        g.FillPath(b, p);
                }
            }
        }

        // Accent glow on the capsule's bottom edge, clipped inside the capsule
        // (three stacked translucent rounded rects stand in for a blur).
        private void PaintListenGlow(Graphics g, RectangleF cap)
        {
            float strength = _level * 15.5f / 12f;
            if (strength > 1f) strength = 1f;
            if (strength <= 0.005f) return;
            GraphicsState st = g.Save();
            try
            {
                using (GraphicsPath clip = Gfx.RoundRect(cap, S(28)))
                    g.SetClip(clip, CombineMode.Intersect);
                for (int i = 0; i < 3; i++)
                {
                    float inset = S(6f + i * 10f);
                    float hgt = S(16f - i * 4f);
                    RectangleF r = new RectangleF(cap.X + inset, cap.Bottom - hgt,
                        cap.Width - inset * 2f, hgt * 2f);
                    int alpha = (int)Math.Round(strength * (64 - i * 18));
                    if (alpha < 1) continue;
                    using (GraphicsPath p = Gfx.RoundRect(r, hgt))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, Tint.Active.Value)))
                        g.FillPath(b, p);
                }
            }
            catch { }
            finally { g.Restore(st); }
        }

        // ---- status pill = the output card ---------------------------------
        private RectangleF StatusRect()
        {
            return new RectangleF(S(STAT_X_DIP), S(STAT_Y_DIP), S(STAT_W_DIP), S(STAT_H_DIP));
        }

        private RectangleF DiscRect()
        {
            float d = S(CLOSE_DISC_DIP);
            return new RectangleF(S(STAT_X_DIP) + S(STAT_W_DIP) - d - S(2), S(STAT_Y_DIP), d, d);
        }

        private RectangleF TranscriptCardRect()
        {
            return new RectangleF(S(20), S(TRANSCRIPT_CARD_Y_DIP), S(PANEL_W_DIP - 40), S(TRANSCRIPT_MAX_H_DIP));
        }

        private void PaintStatus(Graphics g)
        {
            RectangleF st = StatusRect();
            using (GraphicsPath p = Gfx.RoundRect(st, S(20)))
            {
                using (SolidBrush b = new SolidBrush(ColBg)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(18, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }
            if (_fontStatus == null) return;

            float right = st.Right - S(16);
            if (_hasOutput) right = DiscRect().X - S(8);

            float left = st.X + S(18);
            string glyph = PhaseGlyph();
            if (glyph.Length > 0)
            {
                using (SolidBrush gb = new SolidBrush(StatusColor()))
                using (StringFormat sf = StatusFormat())
                    g.DrawString(glyph, _fontStatus, gb, new RectangleF(left, st.Y, S(24), st.Height), sf);
                left += S(24);
            }

            string text = _statusText == null ? "" : _statusText;
            if (text.Length > 0)
            {
                RectangleF r = new RectangleF(left, st.Y, Math.Max(8f, right - left), st.Height);
                if (_phase == PHASE_WORKING) PaintShimmerText(g, r, text);
                else
                {
                    using (SolidBrush b = new SolidBrush(StatusColor()))
                    using (StringFormat sf = StatusFormat())
                        g.DrawString(text, _fontStatus, b, r, sf);
                }
            }

            if (_hasOutput) PaintCloseDisc(g);
        }

        private static StringFormat StatusFormat()
        {
            StringFormat sf = new StringFormat();
            sf.LineAlignment = StringAlignment.Center;
            sf.Alignment = StringAlignment.Near;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags |= StringFormatFlags.NoWrap;
            return sf;
        }

        // White 0.45 text plus a 96 DIP band that sweeps left→right every 1.8 s
        // (clip rect + a three-stop gradient drawn over the text).
        private void PaintShimmerText(Graphics g, RectangleF r, string text)
        {
            using (StringFormat sf = StatusFormat())
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb((int)Math.Round(255 * 0.45), 255, 255, 255)))
                    g.DrawString(text, _fontStatus, b, r, sf);

                float bandW = S(96);
                double t = _clock.ElapsedMilliseconds / 1800.0;
                float phase = (float)(t - Math.Floor(t));
                float bx = r.X - bandW + phase * (r.Width + bandW);
                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(new RectangleF(bx, r.Y, bandW, r.Height), CombineMode.Intersect);
                    using (LinearGradientBrush lb = new LinearGradientBrush(
                        new PointF(bx, r.Y), new PointF(bx + bandW, r.Y),
                        Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                    {
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[] {
                            Color.FromArgb(0, 255, 255, 255),
                            Color.FromArgb(210, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255) };
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        lb.InterpolationColors = cb;
                        g.DrawString(text, _fontStatus, lb, r, sf);
                    }
                }
                catch { }
                finally { g.Restore(st); }
            }
        }

        // 40 DIP round × at the trailing end, only once the run has ended.
        private void PaintCloseDisc(Graphics g)
        {
            RectangleF d = DiscRect();
            using (SolidBrush b = new SolidBrush(Color.FromArgb(24, 255, 255, 255)))
                g.FillEllipse(b, d);
            if (_fontStatus == null) return;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
            using (StringFormat sf = new StringFormat())
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Alignment = StringAlignment.Center;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString("×", _fontStatus, b, d, sf);
            }
        }

        // ---- transcript card ------------------------------------------------
        private void PaintTranscript(Graphics g)
        {
            RectangleF card = TranscriptCardRect();
            using (GraphicsPath p = Gfx.RoundRect(card, S(20)))
            {
                using (SolidBrush b = new SolidBrush(ColBg)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(18, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }

            float padX = S(18), padTop = S(12);
            float y = card.Y + padTop;
            string[] lines;
            lock (_transcriptLock)
            {
                lines = _transcript.ToArray();
            }

            if (_fontCardHead != null)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xB0, 255, 255, 255)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.LineAlignment = StringAlignment.Near;
                    sf.Alignment = StringAlignment.Near;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    float hh = _fontCardHead.GetHeight(g);
                    g.DrawString("输出", _fontCardHead, b,
                        new RectangleF(card.X + padX, y, card.Width - 2f * padX, hh), sf);
                    y += hh + S(6);
                }
            }
            if (_fontCardLine == null) return;

            float lineH = _fontCardLine.GetHeight(g) + S(4);
            float bottom = card.Bottom - S(10);
            float inner = bottom - y;
            if (inner < lineH) return;
            int visible = (int)(inner / lineH);
            if (visible < 1) visible = 1;
            int start = lines.Length > visible ? lines.Length - visible : 0;

            GraphicsState st = g.Save();
            try
            {
                using (GraphicsPath clip = Gfx.RoundRect(card, S(20)))
                    g.SetClip(clip, CombineMode.Intersect);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xD8, 255, 255, 255)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.LineAlignment = StringAlignment.Near;
                    sf.Alignment = StringAlignment.Near;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    float ly = y;
                    for (int i = start; i < lines.Length; i++)
                    {
                        g.DrawString(lines[i], _fontCardLine, b,
                            new RectangleF(card.X + padX, ly, card.Width - 2f * padX, lineH), sf);
                        ly += lineH;
                        if (ly > bottom) break;
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private string PhaseGlyph()
        {
            switch (_phase)
            {
                case PHASE_WORKING: return "\u2726";   // ✦ running
                case PHASE_PAUSED: return "\u21E5";    // ⇥ queued
                case PHASE_ERROR: return "\u26A0";     // ⚠ failed
                case PHASE_DONE: return "\u2713";      // ✓ done
                default: return "";
            }
        }

        private Color StatusColor()
        {
            switch (_phase)
            {
                case PHASE_WORKING: return Color.FromArgb(0xEC, 0xEC, 0xEC);
                case PHASE_PAUSED: return Color.FromArgb(0xE0, 0xB3, 0x4A);
                case PHASE_DONE: return Color.FromArgb(0x86, 0xE0, 0x8A);
                case PHASE_ERROR: return Color.FromArgb(0xFF, 0x8E, 0x86);
                default: return Color.FromArgb(0x9C, 0x9C, 0x9C);
            }
        }

        // ---- dragging ------------------------------------------------------
        private void OnBarMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // SPEC6 idle row: model capsule opens the Agent card, gear opens the
            // instructions file; the hotkey pill just drags the bar.
            if (IdleRowActive())
            {
                List<IdlePill> pills = LayoutIdleRow();
                for (int i = 0; i < pills.Count; i++)
                {
                    if (!pills[i].R.Contains(e.Location)) continue;
                    if (pills[i].Kind == PILL_KIND_MODEL) { ToggleAgentCard(); return; }
                    if (pills[i].Kind == PILL_KIND_GEAR) { OpenInstructions(); return; }
                    break;
                }
            }
            else
            {
                // The output card's × disc and body take precedence over dragging.
                if (_hasOutput && DiscRect().Contains(e.Location)) { DismissOutput(); return; }
                if (StatusRect().Contains(e.Location)) { ToggleTranscript(); return; }
            }
            _dragging = true;
            _dragStart = Cursor.Position;
            _dragOrigin = Location;
            Capture = true;
        }

        private void OnBarMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point sp = Cursor.Position;
            Location = ClampToScreen(new Point(
                _dragOrigin.X + (sp.X - _dragStart.X),
                _dragOrigin.Y + (sp.Y - _dragStart.Y)));
        }

        private void OnBarMouseUp(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            Capture = false;
            SavePos();
        }

        // ---- zoom ----------------------------------------------------------
        private void ZoomBy(float delta)
        {
            ZoomTo(_zoom + delta);
        }

        private void ZoomTo(float v)
        {
            v = (float)Math.Round(v * 10f) / 10f;
            if (v < ZOOM_MIN) v = ZOOM_MIN;
            if (v > ZOOM_MAX) v = ZOOM_MAX;
            if (Math.Abs(v - _zoom) < 0.001f) return;
            _zoom = v;
            Point loc = Location;
            ApplyLayout();
            Location = ClampToScreen(loc);
            SaveZoom();
        }

        // ---- window plumbing ----------------------------------------------
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotkey();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
            try { UnregisterHotKey(Handle, HOTKEY_ID2); } catch { }
            try { UnregisterHotKey(Handle, HOTKEY_ID3); } catch { }
            try { UnregisterHotKey(Handle, HOTKEY_ID4); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_ID || id == HOTKEY_ID2)
                {
                    ToggleBar();
                    return;
                }
                if (id == HOTKEY_ID3 || id == HOTKEY_ID4)
                {
                    // Ctrl+Alt+Q / Ctrl+Alt+Esc: the global emergency brake.
                    PanicStop();
                    return;
                }
            }
            base.WndProc(ref m);
        }

        private void PanicStop()
        {
            if (_listening) StopListening();
            if (_busy) StopTask();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _stop = true;
            try { _pollTimer.Stop(); } catch { }
            try { _blinkTimer.Stop(); } catch { }
            try { _animTimer.Stop(); } catch { }
            StopVoiceHard();
            try { CursorCompanion.HideNow(); } catch { }
            try { if (_card != null) { AgentCardWindow w = _card; _card = null; w.Close(); } } catch { }
            try { if (_showTimer != null) { _showTimer.Stop(); _showTimer.Dispose(); _showTimer = null; } } catch { }
            try { TrayIcon.Uninstall(); } catch { }
            // The remembered position is written when a drag ends; exiting does
            // not move the bar, so there is nothing to save here.
            base.OnFormClosing(e);
        }

        // Primary chord = --hotkey (default Ctrl+Alt+Space: MS Pinyin owns plain
        // Ctrl+Space on Windows). The historical Ctrl+Space is registered too
        // when it does not collide with the primary.
        private void RegisterHotkey()
        {
            int mods, vk;
            if (!ParseHotkey(_cfg.Hotkey, out mods, out vk))
            {
                SetStatus("热键无法解析: " + _cfg.Hotkey);
                return;
            }
            bool ok = RegisterHotKey(Handle, HOTKEY_ID, mods | MOD_NOREPEAT, vk);
            int err = Marshal.GetLastWin32Error();
            bool ok2 = false;
            if (!(vk == 0x20 && mods == MOD_CONTROL))
            {
                ok2 = RegisterHotKey(Handle, HOTKEY_ID2, MOD_CONTROL | MOD_NOREPEAT, 0x20);
            }
            // Panic aliases (SPEC5): Ctrl+Alt+Q kept for compatibility, plus
            // Ctrl+Alt+Esc. Both fail silently when another app owns the chord.
            bool ok3 = RegisterHotKey(Handle, HOTKEY_ID3, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x51);
            bool ok4 = RegisterHotKey(Handle, HOTKEY_ID4, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x1B);
            try
            {
                string d = ConfigDir();
                if (d.Length > 0)
                {
                    Directory.CreateDirectory(d);
                    File.WriteAllText(Path.Combine(d, "overlay-hotkey.txt"),
                        _cfg.Hotkey + "=" + (ok ? "ok" : "fail:" + err) + "\n" +
                        "ctrl+space=" + (ok2 ? "ok" : "fail") + "\n" +
                        "ctrl+alt+q=" + (ok3 ? "ok" : "fail") + "\n" +
                        "ctrl+alt+esc=" + (ok4 ? "ok" : "fail") + "\n",
                        new UTF8Encoding(false));
                }
            }
            catch { }
            if (!ok) SetStatus("热键被其他程序占用: " + DisplayHotkey(_cfg.Hotkey));
        }

        private static bool ParseHotkey(string spec, out int mods, out int vk)
        {
            mods = 0; vk = 0;
            if (spec == null) return false;
            spec = spec.Trim();
            if (spec.Length == 0) return false;
            string[] parts = spec.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].Trim().ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= MOD_CONTROL; break;
                    case "alt": mods |= MOD_ALT; break;
                    case "shift": mods |= MOD_SHIFT; break;
                    case "win": case "windows": case "super": mods |= MOD_WIN; break;
                    default: return false;
                }
            }
            vk = KeyVk(parts[parts.Length - 1]);
            return vk != 0;
        }

        private static string DisplayHotkey(string spec)
        {
            if (spec == null || spec.Trim().Length == 0) return "Ctrl+Alt+Space";
            string[] parts = spec.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> outParts = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) continue;
                string low = t.ToLowerInvariant();
                if (low == "ctrl" || low == "control") outParts.Add("Ctrl");
                else if (low == "alt") outParts.Add("Alt");
                else if (low == "shift") outParts.Add("Shift");
                else if (low == "win" || low == "windows" || low == "super") outParts.Add("Win");
                else if (low == "space") outParts.Add("Space");
                else outParts.Add(char.ToUpperInvariant(t[0]) + t.Substring(1));
            }
            if (outParts.Count == 0) return "Ctrl+Alt+Space";
            return string.Join("+", outParts.ToArray());
        }

        public void ShowBar()
        {
            ApplyLayout();
            Point loc = Location;
            if (loc.X <= -3000 || loc.Y <= -3000) PlaceTopCenter();
            Show();
            TopMost = true;
            ForceForeground();
            try { _input.Focus(); } catch { }
        }

        // SetForegroundWindow only succeeds for the process that owns the last
        // input event (a real hotkey press does). Attach to the foreground
        // thread's input queue first so a chord relayed by a helper still gives
        // the bar the keyboard.
        private void ForceForeground()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                uint pid;
                uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out pid);
                uint me = GetCurrentThreadId();
                bool attached = false;
                if (fgThread != 0 && fgThread != me)
                    attached = AttachThreadInput(fgThread, me, true);
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
                Activate();
                if (attached) AttachThreadInput(fgThread, me, false);
            }
            catch
            {
                try { Activate(); } catch { }
            }
        }

        private void ToggleBar()
        {
            if (Visible) Hide();
            else ShowBar();
        }

        private void HideBar()
        {
            if (Visible) Hide();
        }

        // Application.Run(ApplicationContext(form)) shows MainForm on its own:
        // the bar is summoned by the hotkey, so tuck it away right after the
        // first show (the handle, the hotkey and the cursor stay live).
        public void HideAtStartup()
        {
            Shown += delegate(object s, EventArgs e)
            {
                try { BeginInvoke(new Action(HideBar)); } catch { }
            };
        }

        private void OnFirstShown(object sender, EventArgs e)
        {
            if (_smoke) _smokeTimer.Start();
        }

        private void OnSmokeTick(object sender, EventArgs e)
        {
            _smokeTimer.Stop();
            Close();
        }

        // ---- status -------------------------------------------------------
        public void SetStatus(string text)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(SetStatus), text); } catch { }
                return;
            }
            _statusText = text == null ? "" : text;
            _statusUntil = 0;
            ApplyRegion();
            Invalidate();
        }

        // A transient status message: shows for ms, then falls back to the idle
        // pill row (SPEC6: "已切换到 <model>" for 3 s).
        public void SetStatusTimed(string text, int ms)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string, int>(SetStatusTimed), text, ms); } catch { }
                return;
            }
            _statusText = text == null ? "" : text;
            _statusUntil = _clock.ElapsedMilliseconds + (ms <= 0 ? 3000 : ms);
            ApplyRegion();
            Invalidate();
        }

        public void SetPhase(int phase)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<int>(SetPhase), phase); } catch { }
                return;
            }
            _phase = phase;
            _blink = phase == PHASE_WORKING;
            ApplyRegion();
            InvalidateStatus();
        }

        private void InvalidateStatus()
        {
            if (IsDisposed || _layingOut) return;
            try
            {
                Invalidate(new Rectangle(S(STAT_X_DIP), S(STAT_Y_DIP), S(STAT_W_DIP), S(STAT_H_DIP)));
            }
            catch { }
        }

        private void OnBlinkTick(object sender, EventArgs e)
        {
            if (_phase == PHASE_WORKING)
            {
                _blink = !_blink;
                InvalidateStatus();
            }
            else if (_blink)
            {
                _blink = false;
                InvalidateStatus();
            }
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            try
            {
                if (_busy && !_stop &&
                    (GetAsyncKeyState(0x11) & 0x8000) != 0 &&
                    (GetAsyncKeyState(0x12) & 0x8000) != 0 &&
                    (GetAsyncKeyState(0x51) & 0x8000) != 0)
                {
                    StopTask();
                }
            }
            catch { }
        }

        // ---- input box ----------------------------------------------------
        private void OnHintClick(object sender, EventArgs e)
        {
            try { _input.Focus(); } catch { }
        }

        private void OnInputGotFocus(object sender, EventArgs e)
        {
            // The placeholder stays up while the field is empty (Skydive keeps
            // "Tell DeepDive what to do" visible even when the bar is focused).
            if (_hint != null && _input != null) _hint.Visible = !_listening && _input.Text.Length == 0;
            Invalidate();
        }

        private void OnInputLostFocus(object sender, EventArgs e)
        {
            if (_hint != null && _input != null) _hint.Visible = !_listening && _input.Text.Length == 0;
            Invalidate();
        }

        private void OnInputTextChanged(object sender, EventArgs e)
        {
            if (_hint != null && _input != null)
                _hint.Visible = !_listening && _input.Text.Length == 0;
        }

        // Esc: running task -> stop it; idle -> collapse the bar.
        // Ctrl+N clears the input (a fresh task). Ctrl+= / Ctrl+- / Ctrl+0 zoom.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) == Keys.Control;
            if (k == Keys.Enter)
            {
                Submit();
                return true;
            }
            if (k == Keys.Escape)
            {
                _lastEscTick = Environment.TickCount;
                // Skydive layering: listening → task → transcript → hide.
                if (_listening) StopListening();
                else if (_busy) StopTask();
                else if (_expanded) SetExpanded(false);
                else HideBar();
                return true;
            }
            if (ctrl && k == Keys.N)
            {
                if (_input != null)
                {
                    _input.Text = "";
                    try { _input.Focus(); } catch { }
                }
                return true;
            }
            if (ctrl && (k == Keys.Oemplus || k == Keys.Add))
            {
                ZoomBy(0.1f);
                return true;
            }
            if (ctrl && (k == Keys.OemMinus || k == Keys.Subtract))
            {
                ZoomBy(-0.1f);
                return true;
            }
            if (ctrl && (k == Keys.D0 || k == Keys.NumPad0))
            {
                ZoomTo(1f);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnStopClick(object sender, EventArgs e)
        {
            if (_listening) { StopListening(); return; }
            StopTask();
        }

        private void OnMicClick(object sender, EventArgs e)
        {
            ToggleVoice();
        }

        // ---- output card / transcript (SPEC5) ------------------------------
        private void AddTranscript(string line)
        {
            if (line == null) return;
            line = line.Trim();
            if (line.Length == 0) return;
            lock (_transcriptLock)
            {
                _transcript.Add(line);
                while (_transcript.Count > TRANSCRIPT_MAX_LINES) _transcript.RemoveAt(0);
            }
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(new Action(InvalidateTranscript));
                else InvalidateTranscript();
            }
            catch { }
        }

        private void InvalidateTranscript()
        {
            if (IsDisposed) return;
            try
            {
                if (_expanded) Invalidate();
                else InvalidateStatus();
            }
            catch { }
        }

        // Grow / shrink the panel by 300 DIP, keeping the top edge and the
        // horizontal centre fixed.
        private void SetExpanded(bool expanded)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<bool>(SetExpanded), expanded); } catch { }
                return;
            }
            if (_expanded == expanded) return;
            int top = Top;
            _expanded = expanded;
            ApplyLayout();
            Location = new Point(Location.X, top);
            Invalidate();
        }

        private void ToggleTranscript()
        {
            if (_expanded) { SetExpanded(false); return; }
            int count;
            lock (_transcriptLock) { count = _transcript.Count; }
            if (count == 0 && !_hasOutput) return;
            SetExpanded(true);
        }

        // The × on the output card: back to the idle status line.
        private void DismissOutput()
        {
            _hasOutput = false;
            _phase = PHASE_IDLE;
            lock (_transcriptLock) { _transcript.Clear(); }
            // SPEC6: back to the idle pill row (no status text, no output card).
            _statusText = "";
            _statusUntil = 0;
            SetExpanded(false);
            ApplyRegion();
            Invalidate();
        }

        // ---- SPEC6: Agent card (model / speed dropdown) ---------------------
        private void ToggleAgentCard()
        {
            if (_card != null) { CloseAgentCard(); return; }
            // A click on the capsule while the card was up closes it (the card's
            // Deactivate already closed it a moment ago): do not reopen.
            if (_cardClosedTick != 0 && Environment.TickCount - _cardClosedTick < 400)
            {
                _cardClosedTick = 0;
                return;
            }
            ShowAgentCard();
        }

        private void ShowAgentCard()
        {
            if (_card != null) return;
            try
            {
                float px = S(CAP_X_DIP);
                float py = S(STAT_Y_DIP) + S(PILL_H_DIP) + S(6);
                List<IdlePill> pills = LayoutIdleRow();
                if (pills.Count > 0)
                {
                    px = pills[0].R.X;
                    py = pills[0].R.Y + pills[0].R.Height + S(6);
                }
                AgentCardWindow w = new AgentCardWindow(_cfg.Model, _cfg.ActionSpeed, _dpi * _zoom, _zoom);
                w.ModelChosen += OnCardModel;
                w.SpeedChosen += OnCardSpeed;
                w.CustomChosen += OnCardCustom;
                w.FormClosed += OnCardFormClosed;
                _card = w;
                w.ShowCard(new Point(Left + (int)Math.Round(px), Top + (int)Math.Round(py)));
            }
            catch (Exception ex)
            {
                Diag.Log("agent-card", ex);
                _card = null;
            }
        }

        private void OnCardFormClosed(object sender, FormClosedEventArgs e)
        {
            if (ReferenceEquals(sender, _card))
            {
                _card = null;
                _cardClosedTick = Environment.TickCount;
            }
        }

        private void CloseAgentCard()
        {
            AgentCardWindow w = _card;
            _card = null;
            _cardClosedTick = Environment.TickCount;
            if (w != null)
            {
                try { w.Close(); } catch { }
            }
        }

        private void OnCardModel(string model)
        {
            if (model == null || model.Length == 0) return;
            _cfg.Model = model;
            _cfg.ModelSource = ConfigResolver.ModelFile();
            ConfigResolver.WriteSetting(ConfigResolver.ModelFile(), model);
            CloseAgentCard();
            _idlePills = null;      // the model capsule text width changed
            ApplyRegion();
            SetStatusTimed("已切换到 " + model, 3000);
        }

        private void OnCardSpeed(string speed)
        {
            if (speed == null || speed.Length == 0) return;
            ConfigResolver.SetActionSpeed(_cfg, speed);
            ConfigResolver.WriteSetting(ConfigResolver.SpeedFile(), _cfg.ActionSpeed);
            CloseAgentCard();
            SetStatusTimed("动作速度: " + _cfg.ActionSpeed, 3000);
        }

        private void OnCardCustom()
        {
            CloseAgentCard();
            OpenInstructions();
        }

        // Opens (creating with a small template when missing) the instructions
        // file in Notepad: %USERPROFILE%\.deepdive\instructions.md.
        private void OpenInstructions()
        {
            try
            {
                string path = ConfigResolver.InstructionsFile();
                if (path == null || path.Length == 0) return;
                string dir = Path.GetDirectoryName(path);
                if (dir != null && dir.Length > 0 && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (!File.Exists(path))
                {
                    File.WriteAllText(path,
                        "# DeepDive 自定义指令\n" +
                        "# 每次开始任务前都会读这个文件（最多 2000 字）。\n" +
                        "# 例如：回答用中文；不要动任务栏；优先用控件名字点击。\n",
                        new UTF8Encoding(false));
                }
                ProcessStartInfo psi = new ProcessStartInfo("notepad.exe", "\"" + path + "\"");
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch (Exception ex) { Diag.Log("instructions", ex); }
        }

        public string HotkeyLabel { get { return DisplayHotkey(_cfg.Hotkey); } }

        // Tray "退出": stop the task, close the bar, end the process.
        public void ExitApp()
        {
            try { _stop = true; } catch { }
            try { PanicStop(); } catch { }
            try { CloseAgentCard(); } catch { }
            try { CursorCompanion.HideNow(); } catch { }
            try { Close(); } catch { }
            try { Application.Exit(); } catch { }
        }

        // ---- SPEC6: --show <state> [--show-ms <ms>] -------------------------
        // Puts the bar into one visual state with no model call and exits when
        // the timer fires.
        public void StartShow(string state, int ms)
        {
            _showMode = true;
            string st = (state == null ? "" : state).Trim().ToLowerInvariant();
            try
            {
                if (st == "companion")
                {
                    Rectangle vs = SystemInformation.VirtualScreen;
                    CursorCompanion.BeginRun(vs.X + vs.Width / 2, vs.Y + vs.Height / 2);
                }
                else
                {
                    ShowBar();
                    if (st == "listening") ShowListeningState();
                    else if (st == "running") SeedShowRunning();
                    else if (st == "done") SeedShowDone(PHASE_DONE);
                    else if (st == "error") SeedShowDone(PHASE_ERROR);
                    else if (st == "transcript") SeedShowTranscript();
                    else if (st == "menu") ShowAgentCard();
                }
            }
            catch (Exception ex) { Diag.Log("show", ex); }

            _showTimer = new System.Windows.Forms.Timer();
            _showTimer.Interval = ms < 200 ? 200 : ms;
            _showTimer.Tick += OnShowTick;
            _showTimer.Start();
        }

        private void OnShowTick(object sender, EventArgs e)
        {
            try { if (_showTimer != null) _showTimer.Stop(); } catch { }
            try { CloseAgentCard(); } catch { }
            try { CursorCompanion.HideNow(); } catch { }
            try { Close(); } catch { }
        }

        private void ShowListeningState()
        {
            EnterListening();
            if (_listening) return;
            // No speech engine / mic on this box: paint the same row anyway.
            _listening = true;
            _hypothesis = "把记事本里的内容读出来";
            _hypothesisSince = _clock.ElapsedMilliseconds;
            _sample = 0.55f;
            _level = 0.55f;
            if (_input != null) _input.Visible = false;
            if (_hint != null) _hint.Visible = false;
            if (_micBtn != null) { _micBtn.Active = true; _micBtn.Invalidate(); }
            _statusText = "";
            _statusUntil = 0;
            ApplyRegion();
            Invalidate();
        }

        private void SeedShowRunning()
        {
            lock (_transcriptLock) { _transcript.Clear(); }
            AddTranscript("思考: 先看一下当前桌面上有哪些窗口。");
            AddTranscript("→ list_windows → 记事本 | DeepDive Overlay | 设置");
            AddTranscript("思考: 切到记事本，把内容读出来。");
            _hasOutput = true;
            _phase = PHASE_WORKING;
            _blink = true;
            _statusText = "思考: 正在查看记事本窗口…";
            _statusUntil = 0;
            ApplyRegion();
            Invalidate();
        }

        private void SeedShowDone(int phase)
        {
            lock (_transcriptLock) { _transcript.Clear(); }
            AddTranscript("思考: 切到记事本，把内容读出来。");
            AddTranscript("→ focus_window 记事本");
            AddTranscript("→ clipboard_get → 这是一段测试文本");
            AddTranscript("→ 任务完成");
            _hasOutput = true;
            _phase = phase;
            _statusText = phase == PHASE_ERROR
                ? "失败: 模型请求超时 (HTTP 504)"
                : "完成: 已读到 3 个窗口";
            _statusUntil = 0;
            ApplyRegion();
            Invalidate();
        }

        private void SeedShowTranscript()
        {
            lock (_transcriptLock) { _transcript.Clear(); }
            AddTranscript("思考: 先看一下当前桌面上有哪些窗口。");
            AddTranscript("→ list_windows → 记事本 | DeepDive Overlay | 设置");
            AddTranscript("思考: 切到记事本，把内容读出来。");
            AddTranscript("→ focus_window 记事本");
            AddTranscript("→ clipboard_get → 这是一段测试文本");
            AddTranscript("思考: 已经拿到结果，任务完成。");
            _hasOutput = true;
            _phase = PHASE_DONE;
            _statusText = "完成: 已读到 3 个窗口";
            _statusUntil = 0;
            _expanded = true;
            ApplyLayout();
            Invalidate();
        }

        // DEEPDIVE_TEST_TRANSCRIPT=1: fake step flow so the expanded card can be
        // inspected without a model call.
        public void SeedTestTranscript()
        {
            AddTranscript("思考: 先看一下当前桌面上有哪些窗口。");
            AddTranscript("→ list_windows → 记事本 | DeepDive Overlay | 设置");
            AddTranscript("思考: 切到记事本，把内容读出来。");
            AddTranscript("→ focus_window 记事本");
            AddTranscript("→ clipboard_get → 这是一段测试文本");
            AddTranscript("思考: 已经拿到结果，任务完成。");
            _phase = PHASE_DONE;
            _statusText = "完成: 已读到 3 个窗口";
            _hasOutput = true;
            if (!_expanded) SetExpanded(true); else ApplyLayout();
            Invalidate();
        }

        private void Submit()
        {
            // --show states never call the model.
            if (_showMode) return;
            string text = _input == null || _input.Text == null ? "" : _input.Text.Trim();
            if (text.Length == 0) return;
            if (_busy)
            {
                if (_stop)
                {
                    SetStatus("正在停止…");
                    return;
                }
                lock (_queue) { _queue.Enqueue(text); }
                _input.Text = "";
                SetStatus("已补充指令，下一步生效: " + Trunc(text, 60));
                return;
            }
            _input.Text = "";
            StartTask(text);
        }

        private void StartTask(string task)
        {
            _stop = false;
            _busy = true;
            lock (_queue) { _queue.Clear(); }
            // a new task always starts with a clean, collapsed output card
            lock (_transcriptLock) { _transcript.Clear(); }
            _hasOutput = false;
            SetExpanded(false);
            SetPhase(PHASE_WORKING);
            SetStatus("开始: " + Trunc(task, 80));
            Thread t = new Thread(delegate() { AgentLoop(task); });
            t.IsBackground = true;
            t.Name = "deepdive-agent";
            t.Start();
        }

        private void StopTask()
        {
            if (!_busy) return;
            _stop = true;
            SetStatus("已停止");
            SetPhase(PHASE_IDLE);
        }

        // ---- voice: listening state (SPEC5) --------------------------------
        private void ToggleVoice()
        {
            if (_listening) { StopListening(); return; }
            EnterListening();
        }

        // Enter the Skydive listening row: "I'm all ears…" + live hypothesis +
        // the 6-bar level meter. --voice uses the same entry point.
        public void EnterListening()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(EnterListening)); } catch { }
                return;
            }
            if (_listening) return;
            if (!TryStartVoice())
            {
                SetStatus("本机没有可用的语音识别");
                return;
            }
            _listening = true;
            _hypothesis = "";
            _hypothesisSince = _clock.ElapsedMilliseconds;
            _level = 0f;
            if (_input != null) _input.Visible = false;
            if (_hint != null) _hint.Visible = false;
            if (_micBtn != null) { _micBtn.Active = true; _micBtn.Invalidate(); }
            SetStatus("正在听… 说完自动提交");
            Invalidate();
        }

        private void StopListening()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(StopListening)); } catch { }
                return;
            }
            if (!_listening) return;
            _listening = false;
            _hypothesis = "";
            _sample = 0f;
            _level = 0f;
            if (_input != null) _input.Visible = true;
            if (_hint != null) _hint.Visible = _input != null && _input.Text.Length == 0;
            if (_micBtn != null) { _micBtn.Active = false; _micBtn.Invalidate(); }
            _voiceOn = false;
            try { if (_recognizer != null) _recognizer.RecognizeAsyncStop(); } catch { }
            ApplyRegion();
            Invalidate();
        }

        private bool TryStartVoice()
        {
            try
            {
                if (_recognizer == null)
                {
                    SpeechRecognitionEngine eng = null;
                    try
                    {
                        RecognizerInfo chosen = null;
                        foreach (RecognizerInfo ri in SpeechRecognitionEngine.InstalledRecognizers())
                        {
                            if (ri.Culture != null && ri.Culture.Name == "zh-CN") { chosen = ri; break; }
                        }
                        if (chosen != null) eng = new SpeechRecognitionEngine(chosen);
                    }
                    catch { eng = null; }
                    if (eng == null)
                    {
                        try { eng = new SpeechRecognitionEngine(); }
                        catch { eng = null; }
                    }
                    if (eng == null) return false;
                    eng.LoadGrammar(new DictationGrammar());
                    eng.SetInputToDefaultAudioDevice();
                    eng.SpeechRecognized += OnSpeech;
                    eng.SpeechHypothesized += OnHypothesized;
                    eng.AudioLevelUpdated += OnAudioLevel;
                    _recognizer = eng;
                }
                _recognizer.RecognizeAsync(RecognizeMode.Multiple);
                _voiceOn = true;
                return true;
            }
            catch
            {
                try { if (_recognizer != null) _recognizer.Dispose(); } catch { }
                _recognizer = null;
                _voiceOn = false;
                if (_micBtn != null) { _micBtn.Active = false; _micBtn.Invalidate(); }
                return false;
            }
        }

        private void StopVoice()
        {
            _voiceOn = false;
            if (_micBtn != null) { _micBtn.Active = false; _micBtn.Invalidate(); }
            try { if (_recognizer != null) _recognizer.RecognizeAsyncStop(); } catch { }
        }

        private void StopVoiceHard()
        {
            _voiceOn = false;
            _listening = false;
            try
            {
                if (_recognizer != null)
                {
                    _recognizer.RecognizeAsyncCancel();
                    _recognizer.Dispose();
                }
            }
            catch { }
            _recognizer = null;
        }

        // AudioLevelUpdated fires on the recognizer's own thread: just store it.
        private void OnAudioLevel(object sender, AudioLevelUpdatedEventArgs e)
        {
            try
            {
                float v = e.AudioLevel / 100f;
                if (v < 0f) v = 0f;
                if (v > 1f) v = 1f;
                _sample = v;
            }
            catch { }
        }

        private void OnHypothesized(object sender, SpeechHypothesizedEventArgs e)
        {
            try
            {
                string text = e.Result == null ? "" : e.Result.Text;
                if (IsDisposed) return;
                BeginInvoke(new Action<string>(SetHypothesis), text == null ? "" : text.Trim());
            }
            catch { }
        }

        private void SetHypothesis(string text)
        {
            if (IsDisposed || !_listening) return;
            if (text == null) text = "";
            if (text == _hypothesis) return;
            _hypothesis = text;
            _hypothesisSince = _clock.ElapsedMilliseconds;
        }

        private void OnSpeech(object sender, SpeechRecognizedEventArgs e)
        {
            try
            {
                string text = e.Result == null ? "" : e.Result.Text;
                if (text == null || text.Trim().Length == 0) return;
                if (IsDisposed) return;
                BeginInvoke(new Action<string>(VoiceResult), text.Trim());
            }
            catch { }
        }

        // Final result: fill the input box and submit (running = a follow-up).
        private void VoiceResult(string text)
        {
            if (IsDisposed) return;
            if (_listening) StopListening();
            SubmitVoice(text);
        }

        private void SubmitVoice(string text)
        {
            if (_showMode) return;
            if (_input == null) return;
            _input.Text = text;
            _input.SelectionStart = _input.Text.Length;
            Submit();
        }

        // 30 Hz: eased level sample, the "stable hypothesis starts the job" rule,
        // and repaints for whichever region is moving.
        private void OnAnimTick(object sender, EventArgs e)
        {
            try
            {
                // SPEC6: a timed status ("已切换到 …") falls back to the idle row.
                if (_statusUntil > 0 && _clock.ElapsedMilliseconds >= _statusUntil)
                {
                    _statusUntil = 0;
                    _statusText = "";
                    ApplyRegion();
                    Invalidate();
                }
                if (_listening)
                {
                    // 0.12 s ease-out towards the latest sample.
                    _level = _sample + (_level - _sample) * (float)Math.Exp(-0.033 / 0.12);
                    if (_level < 0f) _level = 0f;
                    if (_level > 1f) _level = 1f;
                    if (!_showMode && _hypothesis.Length >= 2 &&
                        _clock.ElapsedMilliseconds - _hypothesisSince >= 1200)
                    {
                        string text = _hypothesis;
                        StopListening();
                        SubmitVoice(text);
                    }
                    InvalidateCapsule();
                }
                else if (_phase == PHASE_WORKING)
                {
                    InvalidateStatus();
                }
            }
            catch { }
        }

        private void InvalidateCapsule()
        {
            if (IsDisposed || _layingOut) return;
            try { Invalidate(new Rectangle(S(CAP_X_DIP), S(CAP_Y_DIP), S(CAP_W_DIP), S(CAP_H_DIP))); }
            catch { }
        }

        // ---- the agent loop ------------------------------------------------
        private void AgentLoop(string task)
        {
            List<object> messages = new List<object>();
            string note = null;
            string infoNote = null;
            int step = 0;
            int errStreak = 0;
            int endPhase = PHASE_IDLE;
            try
            {
                Point start = CursorPos();
                SyncSysCursor(start.X, start.Y);
                _agentX = start.X;
                _agentY = start.Y;
                try { CursorShow(_agentX, _agentY); } catch { }
                string sys = SystemPrompt;
                string instr = ConfigResolver.ReadInstructions(_cfg.InstructionsPath);
                if (instr.Length > 0) sys = sys + "\n\n用户的自定义指令：\n" + instr;
                messages.Add(TextMessage("system", sys));

                while (!_stop)
                {
                    if (step >= MAX_STEPS)
                    {
                        SetStatus("达到步数上限 (" + MAX_STEPS + ")");
                        endPhase = PHASE_IDLE;
                        break;
                    }

                    CheckPause();
                    if (_stop) break;

                    step++;
                    SetPhase(PHASE_WORKING);

                    Point cur = CursorPos();
                    Screen scr = Screen.FromPoint(cur);
                    Rectangle rect = scr.Bounds;
                    rect.Intersect(SystemInformation.VirtualScreen);
                    if (rect.Width < 8 || rect.Height < 8) throw new Exception("屏幕尺寸异常");

                    int iw = _cfg.MaxWidth < rect.Width ? _cfg.MaxWidth : rect.Width;
                    if (iw < 1) iw = 1;
                    int ih = Math.Max(1, (int)Math.Round((double)rect.Height * iw / rect.Width));

                    byte[] jpeg;
                    using (Bitmap shot = CaptureScaled(rect, iw, ih))
                    {
                        jpeg = EncodeJpeg(shot, 80);
                    }
                    string b64 = Convert.ToBase64String(jpeg);

                    // Only the newest screenshot stays in the conversation.
                    StripImages(messages);

                    StringBuilder h = new StringBuilder();
                    if (step == 1) h.Append("用户任务: ").Append(task).Append('\n');
                    h.Append("第 ").Append(step).Append(" 步 · 截图 ").Append(iw).Append('×').Append(ih)
                     .Append("，对应屏幕 ").Append(rect.Width).Append('×').Append(rect.Height)
                     .Append("（比例 ")
                     .Append(((double)rect.Width / iw).ToString("0.##", CultureInfo.InvariantCulture))
                     .Append("）");
                    string uiText = null;
                    try { uiText = UiAutomation.DigestText(UiAutomation.Snapshot()); }
                    catch (Exception uex) { uiText = "[UI] (不可用: " + Trunc(uex.Message, 100) + ")"; }
                    if (uiText != null && uiText.Length > 0) h.Append('\n').Append(uiText);
                    lock (_queue)
                    {
                        while (_queue.Count > 0) h.Append("\n用户补充: ").Append(_queue.Dequeue());
                    }
                    if (note != null)
                    {
                        h.Append('\n').Append(note);
                        note = null;
                    }
                    if (infoNote != null)
                    {
                        h.Append("\n上一步结果: ").Append(Trunc(infoNote, 1200));
                        infoNote = null;
                    }

                    messages.Add(ContentMessage("user", h.ToString(), b64));
                    PruneMessages(messages);

                    SetStatus("思考中… 第 " + step + " 步");
                    string content = Chat(messages, delegate(string t) { SetStatus("思考: " + Trunc(t, 110)); });
                    if (_stop) break;

                    string block = ExtractJsonObject(content);
                    Dictionary<string, object> reply = null;
                    if (block != null)
                    {
                        try { reply = _json.Deserialize<Dictionary<string, object>>(block); }
                        catch { reply = null; }
                    }
                    if (reply == null)
                    {
                        messages.Add(TextMessage("assistant", Trunc(content == null ? "" : content, 2000)));
                        SetStatus("回复无法解析: " + Trunc(content == null ? "(空)" : content, 110));
                        note = "请用 JSON 回答（只输出一个 {\"thought\":…,\"actions\":[…],\"done\":false}）。";
                        Thread.Sleep(800);
                        continue;
                    }

                    messages.Add(TextMessage("assistant", block));

                    string thought = Str(reply, "thought");
                    bool done = BoolOf(reply, "done");
                    List<object> actions = ListOf(reply, "actions");
                    AddTranscript("思考: " + Trunc(thought, 140));

                    string last = "";
                    int count = 0;
                    StringBuilder failed = new StringBuilder();
                    StringBuilder infoNotes = new StringBuilder();
                    if (actions != null)
                    {
                        for (int i = 0; i < actions.Count; i++)
                        {
                            if (_stop) break;
                            if (count >= MAX_ACTIONS) break;
                            Dictionary<string, object> act = actions[i] as Dictionary<string, object>;
                            if (act == null) continue;
                            count++;
                            CheckPause();
                            if (_stop) break;
                            SetPhase(PHASE_WORKING);
                            string actionType = Str(act, "type").ToLowerInvariant();
                            try
                            {
                                last = ExecuteAction(act, rect, iw, ih);
                                AddTranscript("→ " + Trunc(last, 110));
                                // Info actions (clipboard_get / list_windows) feed
                                // their result back into the next user message.
                                if (IsInfoAction(actionType))
                                {
                                    if (infoNotes.Length > 0) infoNotes.Append("；");
                                    infoNotes.Append(last);
                                }
                            }
                            catch (Exception aex)
                            {
                                last = "动作 " + Str(act, "type") + " 失败: " + Trunc(aex.Message, 160);
                                AddTranscript("→ " + Trunc(last, 110));
                                if (failed.Length > 0) failed.Append("；");
                                failed.Append(last);
                            }
                            SetStatus(StatusLine(thought, step, last));
                        }
                    }
                    if (infoNotes.Length > 0) infoNote = infoNotes.ToString();
                    if (_stop) break;

                    if (failed.Length > 0)
                    {
                        errStreak++;
                        note = "上一步有动作失败: " + Trunc(failed.ToString(), 400) +
                            "。请根据 [UI] 清单 / 候选名单换一种做法（正确的窗口标题、控件名或坐标），不要重复同样的失败动作。";
                        if (errStreak >= 3)
                        {
                            SetStatus("连续 " + errStreak + " 步动作失败: " + Trunc(failed.ToString(), 110));
                            endPhase = PHASE_ERROR;
                            break;
                        }
                    }
                    else
                    {
                        errStreak = 0;
                    }

                    if (last.Length == 0) last = done ? "（完成）" : "（继续观察）";
                    SetStatus(StatusLine(thought, step, last));

                    if (done)
                    {
                        SetStatus("完成: " + Trunc(thought, 110));
                        endPhase = PHASE_DONE;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus("出错了: " + Trunc(ex.Message, 160));
                endPhase = PHASE_ERROR;
            }
            finally
            {
                try { CursorHide(); } catch { }
                _busy = false;
                // the output card stays until × or the next task
                _hasOutput = true;
                SetPhase(_stop ? PHASE_IDLE : endPhase);
            }
        }

        private static string StatusLine(string thought, int step, string lastAction)
        {
            string s = "思考: " + Trunc(thought, 110) + " · 第 " + step + " 步";
            if (lastAction != null && lastAction.Length > 0) s += " · " + lastAction;
            return s;
        }

        // Pause while the *user* is moving the mouse. The agent's pointer is its
        // own now, so the system cursor only moves when the user moves it (or
        // during the brief real fallback, which syncs _lastSysX/_lastSysY).
        private bool CheckPause()
        {
            Point p = CursorPos();
            if (!_hasLastSys)
            {
                SyncSysCursor(p.X, p.Y);
                return false;
            }
            int dx = Math.Abs(p.X - _lastSysX);
            int dy = Math.Abs(p.Y - _lastSysY);
            SyncSysCursor(p.X, p.Y);
            if (dx <= 4 && dy <= 4) return false;

            SetPhase(PHASE_PAUSED);
            SetStatus("已暂停（检测到你动了鼠标）");
            int lx = p.X, ly = p.Y;
            Stopwatch still = Stopwatch.StartNew();
            while (!_stop)
            {
                Thread.Sleep(50);
                Point q = CursorPos();
                if (Math.Abs(q.X - lx) > 4 || Math.Abs(q.Y - ly) > 4)
                {
                    lx = q.X; ly = q.Y;
                    still.Restart();
                }
                else if (still.ElapsedMilliseconds >= PAUSE_SETTLE_MS)
                {
                    break;
                }
            }
            SyncSysCursor(lx, ly);
            if (!_stop) SetPhase(PHASE_WORKING);
            return true;
        }

        // ---- conversation helpers -----------------------------------------
        private static Dictionary<string, object> TextMessage(string role, string text)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["role"] = role;
            m["content"] = text;
            return m;
        }

        private static Dictionary<string, object> ContentMessage(string role, string text, string b64)
        {
            List<object> parts = new List<object>();
            Dictionary<string, object> tp = new Dictionary<string, object>();
            tp["type"] = "text";
            tp["text"] = text;
            parts.Add(tp);

            Dictionary<string, object> url = new Dictionary<string, object>();
            url["url"] = "data:image/jpeg;base64," + b64;
            Dictionary<string, object> ip = new Dictionary<string, object>();
            ip["type"] = "image_url";
            ip["image_url"] = url;
            parts.Add(ip);

            Dictionary<string, object> m = new Dictionary<string, object>();
            m["role"] = role;
            m["content"] = parts.ToArray();
            return m;
        }

        private static List<object> PartsOf(object content)
        {
            object[] arr = content as object[];
            if (arr != null) return new List<object>(arr);
            ArrayList al = content as ArrayList;
            if (al != null)
            {
                List<object> list = new List<object>();
                for (int i = 0; i < al.Count; i++) list.Add(al[i]);
                return list;
            }
            return null;
        }

        private static void StripImages(List<object> messages)
        {
            for (int i = 0; i < messages.Count; i++)
            {
                Dictionary<string, object> m = messages[i] as Dictionary<string, object>;
                if (m == null) continue;
                object c;
                if (!m.TryGetValue("content", out c) || c == null) continue;
                List<object> parts = PartsOf(c);
                if (parts == null) continue;
                bool changed = false;
                for (int j = 0; j < parts.Count; j++)
                {
                    Dictionary<string, object> p = parts[j] as Dictionary<string, object>;
                    if (p == null) continue;
                    object t;
                    if (!p.TryGetValue("type", out t) || t == null) continue;
                    if (Convert.ToString(t) != "image_url") continue;
                    Dictionary<string, object> rep = new Dictionary<string, object>();
                    rep["type"] = "text";
                    rep["text"] = "[earlier screenshot omitted]";
                    parts[j] = rep;
                    changed = true;
                }
                if (changed) m["content"] = parts.ToArray();
            }
        }

        private static void PruneMessages(List<object> messages)
        {
            const int KEEP_TAIL = 12;
            const int LIMIT = 40;
            if (messages.Count <= LIMIT) return;
            int remove = messages.Count - 1 - KEEP_TAIL;
            if (remove > 0) messages.RemoveRange(1, remove);
        }

        // The first balanced { ... } block, tolerating code fences around it.
        private static string ExtractJsonObject(string text)
        {
            if (text == null) return null;
            int start = text.IndexOf('{');
            while (start >= 0)
            {
                int depth = 0;
                bool inStr = false, esc = false;
                for (int i = start; i < text.Length; i++)
                {
                    char c = text[i];
                    if (inStr)
                    {
                        if (esc) esc = false;
                        else if (c == '\\') esc = true;
                        else if (c == '"') inStr = false;
                        continue;
                    }
                    if (c == '"') { inStr = true; continue; }
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) return text.Substring(start, i - start + 1);
                        if (depth < 0) break;
                    }
                }
                start = text.IndexOf('{', start + 1);
            }
            return null;
        }

        // ---- HTTP ---------------------------------------------------------
        private string Chat(List<object> messages, Action<string> partial)
        {
            if (_cfg.BaseUrl == null || _cfg.BaseUrl.Length == 0)
                throw new Exception("缺少 base URL（--base-url 或 DEEPDIVE_API_BASE）");
            if (_cfg.ApiKey == null || _cfg.ApiKey.Length == 0)
                throw new Exception("缺少 API key（DSH 凭证里没找到 OPENCODE_GO_API_KEY）");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["model"] = _cfg.Model;
            payload["messages"] = messages;
            payload["max_tokens"] = MAX_TOKENS;
            payload["stream"] = true;
            string reasoning = Environment.GetEnvironmentVariable("DEEPDIVE_REASONING");
            payload["reasoning_effort"] = string.IsNullOrEmpty(reasoning) ? "off" : reasoning;
            byte[] raw = Encoding.UTF8.GetBytes(_json.Serialize(payload));

            string url = _cfg.BaseUrl.TrimEnd('/') + "/chat/completions";
            HttpWebResponse resp = null;
            Exception lastError = null;
            for (int attempt = 0; attempt < 3 && resp == null; attempt++)
            {
                if (attempt > 0) Thread.Sleep(400);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Accept = "text/event-stream";
                req.UserAgent = "deepdive-overlay";
                req.Timeout = HTTP_TIMEOUT_MS;
                req.ReadWriteTimeout = HTTP_TIMEOUT_MS;
                req.AllowReadStreamBuffering = false;
                req.Proxy = ProxyForRequest();
                req.Headers.Set("Authorization", "Bearer " + _cfg.ApiKey);
                if (_cfg.Session != null && _cfg.Session.Length > 0)
                    req.Headers.Set("x-opencode-session", _cfg.Session);
                try
                {
                    using (Stream s = req.GetRequestStream()) { s.Write(raw, 0, raw.Length); }
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException wex)
                {
                    HttpWebResponse er = wex.Response as HttpWebResponse;
                    if (er == null)
                    {
                        lastError = new Exception("网络请求失败: " + wex.Message);
                        continue;
                    }
                    string detail = wex.Message;
                    try
                    {
                        using (er)
                        {
                            Stream es = er.GetResponseStream();
                            if (es != null)
                            {
                                using (StreamReader esr = new StreamReader(es, Encoding.UTF8))
                                    detail = "HTTP " + (int)er.StatusCode + " " + Trunc(esr.ReadToEnd(), 240);
                            }
                        }
                    }
                    catch { }
                    throw new Exception("网络请求失败: " + detail);
                }
            }
            if (resp == null) throw (lastError != null ? lastError : new Exception("网络请求失败"));

            StringBuilder content = new StringBuilder();
            StringBuilder reasoningBuf = new StringBuilder();
            StringBuilder rawText = new StringBuilder();
            bool sawSse = false;
            DateTime lastPartial = DateTime.MinValue;

            using (resp)
            {
                Stream rs = resp.GetResponseStream();
                using (StreamReader sr = new StreamReader(rs, Encoding.UTF8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.StartsWith("data:"))
                        {
                            sawSse = true;
                            string data = line.Substring(5).Trim();
                            if (data == "[DONE]") break;
                            if (data.Length == 0) continue;
                            Dictionary<string, object> chunk = null;
                            try { chunk = _json.Deserialize<Dictionary<string, object>>(data); } catch { }
                            if (chunk == null) continue;
                            List<object> choices = ListOf(chunk, "choices");
                            if (choices == null || choices.Count == 0) continue;
                            Dictionary<string, object> first = choices[0] as Dictionary<string, object>;
                            if (first == null) continue;
                            object dObj;
                            if (!first.TryGetValue("delta", out dObj)) continue;
                            Dictionary<string, object> delta = dObj as Dictionary<string, object>;
                            if (delta == null) continue;
                            string piece = TextField(delta, "content");
                            if (piece.Length > 0) content.Append(piece);
                            string rpiece = TextField(delta, "reasoning_content");
                            if (rpiece.Length > 0) reasoningBuf.Append(rpiece);
                            if (partial != null)
                            {
                                DateTime now = DateTime.UtcNow;
                                if ((now - lastPartial).TotalMilliseconds >= 120)
                                {
                                    lastPartial = now;
                                    string shown = content.Length > 0 ? content.ToString() : reasoningBuf.ToString();
                                    if (shown.Length > 0) partial(shown);
                                }
                            }
                            continue;
                        }
                        if (!sawSse) rawText.AppendLine(line);
                    }
                }
            }

            if (!sawSse) return ParseCompletion(rawText.ToString(), partial);

            string outText = content.ToString();
            if (outText.Trim().Length == 0) outText = reasoningBuf.ToString();
            return outText;
        }

        private static string TextField(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            string s = v as string;
            if (s != null) return s;
            return ContentText(v);
        }

        private string ParseCompletion(string text, Action<string> partial)
        {
            if (text == null || text.Trim().Length == 0) throw new Exception("返回为空");
            Dictionary<string, object> doc;
            try { doc = _json.Deserialize<Dictionary<string, object>>(text); }
            catch { throw new Exception("返回不是合法 JSON: " + Trunc(text, 200)); }
            if (doc == null) throw new Exception("返回为空");
            List<object> choices = ListOf(doc, "choices");
            if (choices == null || choices.Count == 0) throw new Exception("choices 为空: " + Trunc(text, 300));
            Dictionary<string, object> first = choices[0] as Dictionary<string, object>;
            if (first == null) throw new Exception("choices[0] 格式异常");
            object mo;
            Dictionary<string, object> msg = null;
            if (first.TryGetValue("message", out mo)) msg = mo as Dictionary<string, object>;
            if (msg == null) throw new Exception("choices[0].message 缺失");
            string content = TextField(msg, "content");
            if (content.Trim().Length == 0) content = TextField(msg, "reasoning_content");
            return content;
        }

        private static IWebProxy ProxyForRequest()
        {
            // Windows' system proxy is usually a local tunnel (Clash & co); .NET's
            // HttpWebRequest cannot always handshake through it. Default is a direct
            // connection; DEEPDIVE_PROXY=http://host:port puts a proxy back in play.
            string p = Environment.GetEnvironmentVariable("DEEPDIVE_PROXY");
            if (p != null && p.Trim().Length > 0)
            {
                try { return new WebProxy(p.Trim()); } catch { }
            }
            return null;
        }

        private static string ContentText(object o)
        {
            string s = o as string;
            if (s != null) return s;
            List<object> parts = PartsOf(o);
            if (parts != null)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < parts.Count; i++)
                {
                    Dictionary<string, object> d = parts[i] as Dictionary<string, object>;
                    if (d != null)
                    {
                        object t;
                        if (d.TryGetValue("text", out t) && t != null) sb.Append(Convert.ToString(t));
                    }
                    else if (parts[i] != null) sb.Append(Convert.ToString(parts[i]));
                }
                return sb.ToString();
            }
            return Convert.ToString(o);
        }

        // ---- capture ------------------------------------------------------
        private static Bitmap CaptureScaled(Rectangle rect, int width, int height)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) throw new Exception("GetDC 失败（桌面会话被锁？）");
            IntPtr memDc = IntPtr.Zero, hbmp = IntPtr.Zero, prev = IntPtr.Zero;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                hbmp = CreateCompatibleBitmap(screenDc, width, height);
                if (memDc == IntPtr.Zero || hbmp == IntPtr.Zero)
                    throw new Exception("CreateCompatibleBitmap 失败");
                prev = SelectObject(memDc, hbmp);
                SetStretchBltMode(memDc, HALFTONE);
                Point org;
                SetBrushOrgEx(memDc, 0, 0, out org);
                bool ok = StretchBlt(memDc, 0, 0, width, height, screenDc,
                    rect.X, rect.Y, rect.Width, rect.Height, SRCCOPY);
                SelectObject(memDc, prev);
                prev = IntPtr.Zero;
                if (!ok)
                    throw new Exception("StretchBlt 失败 (Win32 " + Marshal.GetLastWin32Error() + ")");
                using (Bitmap raw = Image.FromHbitmap(hbmp))
                {
                    return raw.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format24bppRgb);
                }
            }
            finally
            {
                if (prev != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, prev);
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static byte[] EncodeJpeg(Bitmap img, int quality)
        {
            ImageCodecInfo codec = null;
            ImageCodecInfo[] encoders = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < encoders.Length; i++)
            {
                if (encoders[i].MimeType == "image/jpeg") { codec = encoders[i]; break; }
            }
            if (codec == null) throw new Exception("没有可用的 JPEG 编码器");
            using (EncoderParameters pars = new EncoderParameters(1))
            {
                pars.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                using (MemoryStream ms = new MemoryStream())
                {
                    img.Save(ms, codec, pars);
                    return ms.ToArray();
                }
            }
        }

        // ---- input --------------------------------------------------------
        private static Point CursorPos()
        {
            Point p;
            if (!GetCursorPos(out p)) return new Point(0, 0);
            return p;
        }

        private void SendMouse(uint flags, uint data)
        {
            INPUT[] arr = new INPUT[1];
            arr[0].type = INPUT_MOUSE;
            arr[0].u.mi.dx = 0;
            arr[0].u.mi.dy = 0;
            arr[0].u.mi.mouseData = data;
            arr[0].u.mi.dwFlags = flags;
            arr[0].u.mi.time = 0;
            arr[0].u.mi.dwExtraInfo = IntPtr.Zero;
            uint sent = SendInput(1, arr, Marshal.SizeOf(typeof(INPUT)));
            if (sent != 1)
                throw new Exception("SendInput 失败 (Win32 " + Marshal.GetLastWin32Error() + ")");
        }

        private static void ButtonFlags(string button, out uint down, out uint up)
        {
            string b = (button == null ? "left" : button).ToLowerInvariant();
            if (b == "right") { down = MOUSEEVENTF_RIGHTDOWN; up = MOUSEEVENTF_RIGHTUP; return; }
            if (b == "middle") { down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; return; }
            down = MOUSEEVENTF_LEFTDOWN; up = MOUSEEVENTF_LEFTUP;
        }

        // Move only the agent's own pointer (the visual AgentCursor) and the
        // virtual position. Never touches the system cursor.
        private void VirtualMove(int x, int y)
        {
            _agentX = x;
            _agentY = y;
            try { CursorSlide(x, y); } catch { }
        }

        // Real system-pointer move — fallback paths only. Syncs the last-known
        // system cursor position so CheckPause never mistakes it for the user.
        private void MoveTo(int x, int y)
        {
            VirtualMove(x, y);
            if (!SetCursorPos(x, y))
                throw new Exception("SetCursorPos 失败 (Win32 " + Marshal.GetLastWin32Error() + ")");
            SyncSysCursor(x, y);
        }

        private static IntPtr MakeLParam(int x, int y)
        {
            return new IntPtr((y << 16) | (x & 0xFFFF));
        }

        // WindowFromPoint → ChildWindowFromPointEx descends to the deepest child
        // window at a screen point (client coordinates at every step).
        private static IntPtr DeepestChildAt(int sx, int sy)
        {
            IntPtr hwnd = WindowFromPoint(new Point(sx, sy));
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;
            for (int depth = 0; depth < 16; depth++)
            {
                Point c = new Point(sx, sy);
                if (!ScreenToClient(hwnd, ref c)) break;
                IntPtr child = ChildWindowFromPointEx(hwnd, c,
                    CWP_SKIPINVISIBLE | CWP_SKIPDISABLED | CWP_SKIPTRANSPARENT);
                if (child == IntPtr.Zero || child == hwnd) break;
                hwnd = child;
            }
            return hwnd;
        }

        private static bool TryUiaElementAction(AutomationElement el)
        {
            if (el == null) return false;
            try
            {
                object pat;
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out pat) && pat != null)
                {
                    try { ((InvokePattern)pat).Invoke(); return true; } catch { }
                }
                if (el.TryGetCurrentPattern(TogglePattern.Pattern, out pat) && pat != null)
                {
                    try { ((TogglePattern)pat).Toggle(); return true; } catch { }
                }
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pat) && pat != null)
                {
                    try { ((SelectionItemPattern)pat).Select(); return true; } catch { }
                }
                if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pat) && pat != null)
                {
                    try { ((ExpandCollapsePattern)pat).Expand(); return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        // (a) UI Automation at a screen point — no cursor movement at all.
        // Patterns only model a plain left click, so right/middle/multi-click
        // go straight to the window-message tier.
        private static bool TryUiaClickAt(int sx, int sy, string button, int count)
        {
            if (count != 1) return false;
            string b = (button == null || button.Length == 0 ? "left" : button).ToLowerInvariant();
            if (b != "left") return false;
            AutomationElement el;
            try { el = AutomationElement.FromPoint(new System.Windows.Point(sx, sy)); }
            catch { return false; }
            if (el == null) return false;
            if (TryUiaElementAction(el)) return true;
            // Text box / document: focus it (SetFocus) when it has a value.
            try
            {
                ControlType ct = el.Current.ControlType;
                if (ct == ControlType.Edit || ct == ControlType.Document)
                {
                    object pat;
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out pat) && pat != null)
                    {
                        try { el.SetFocus(); return true; } catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        // (b) Window messages: no cursor movement, works for menus/buttons that
        // ignore UIA patterns.
        private string TryPostClick(int sx, int sy, string button, int count)
        {
            string b = (button == null || button.Length == 0 ? "left" : button).ToLowerInvariant();
            uint downMsg, upMsg, dblMsg;
            int mk;
            if (b == "right") { downMsg = WM_RBUTTONDOWN; upMsg = WM_RBUTTONUP; dblMsg = WM_RBUTTONDBLCLK; mk = MK_RBUTTON; }
            else if (b == "middle") { downMsg = WM_MBUTTONDOWN; upMsg = WM_MBUTTONUP; dblMsg = WM_MBUTTONDBLCLK; mk = MK_MBUTTON; }
            else { downMsg = WM_LBUTTONDOWN; upMsg = WM_LBUTTONUP; dblMsg = WM_LBUTTONDBLCLK; mk = MK_LBUTTON; }
            IntPtr hwnd = DeepestChildAt(sx, sy);
            if (hwnd == IntPtr.Zero) return null;
            Point c = new Point(sx, sy);
            if (!ScreenToClient(hwnd, ref c)) return null;
            IntPtr lp = MakeLParam(c.X, c.Y);
            if (!PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lp)) return null;
            for (int i = 0; i < count; i++)
            {
                uint down = i == 0 ? downMsg : dblMsg;
                if (!PostMessage(hwnd, down, new IntPtr(mk), lp)) return null;
                Thread.Sleep(Math.Max(1, _cfg.ClickHoldMs));
                if (!PostMessage(hwnd, upMsg, IntPtr.Zero, lp)) return null;
                if (i < count - 1) Thread.Sleep(Math.Max(1, _cfg.ActionDelayMs));
            }
            if (!PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lp)) return null;
            return "post";
        }

        // (c) Fallback: borrow the real system pointer briefly and put it right
        // back, whatever happened.
        private string RealClick(int sx, int sy, string button, int count)
        {
            uint down, up;
            ButtonFlags(button, out down, out up);
            Point orig = CursorPos();
            try
            {
                VirtualMove(sx, sy);
                if (!SetCursorPos(sx, sy))
                    throw new Exception("SetCursorPos 失败 (Win32 " + Marshal.GetLastWin32Error() + ")");
                SyncSysCursor(sx, sy);
                Thread.Sleep(_cfg.ActionDelayMs);
                for (int i = 0; i < count; i++)
                {
                    SendMouse(down, 0);
                    Thread.Sleep(_cfg.ClickHoldMs);
                    SendMouse(up, 0);
                    if (i < count - 1) Thread.Sleep(_cfg.ActionDelayMs);
                }
            }
            finally
            {
                SetCursorPos(orig.X, orig.Y);
                SyncSysCursor(orig.X, orig.Y);
            }
            return "real";
        }

        // Unified click: UIA → window messages → real fallback. The agent's own
        // pointer slides to the target first (visual only).
        private string VirtualClick(int sx, int sy, string button, int count)
        {
            VirtualMove(sx, sy);
            if (TryUiaClickAt(sx, sy, button, count)) return "uia";
            string post = TryPostClick(sx, sy, button, count);
            if (post != null) return post;
            return RealClick(sx, sy, button, count);
        }

        private void DragTo(Point from, Point to, int durationMs)
        {
            MoveTo(from.X, from.Y);
            Thread.Sleep(_cfg.ActionDelayMs);
            SendMouse(MOUSEEVENTF_LEFTDOWN, 0);
            Thread.Sleep(_cfg.ActionDelayMs);
            int steps = Math.Max(2, durationMs / 16);
            for (int i = 1; i <= steps; i++)
            {
                if (_stop) break;
                int x = from.X + (int)Math.Round((to.X - from.X) * (double)i / steps);
                int y = from.Y + (int)Math.Round((to.Y - from.Y) * (double)i / steps);
                SetCursorPos(x, y);
                SyncSysCursor(x, y);
                _agentX = x;
                _agentY = y;
                Thread.Sleep(Math.Max(1, durationMs / steps));
            }
            Thread.Sleep(_cfg.ActionDelayMs);
            SendMouse(MOUSEEVENTF_LEFTUP, 0);
        }

        // PostMessage drag: down at from → 10 moves → up at to. Returns null when
        // the messages could not be posted (caller falls back to the real path).
        private string TryPostDrag(Point from, Point to, int durationMs)
        {
            IntPtr hwnd = DeepestChildAt(from.X, from.Y);
            if (hwnd == IntPtr.Zero) return null;
            Point c0 = new Point(from.X, from.Y);
            Point c1 = new Point(to.X, to.Y);
            if (!ScreenToClient(hwnd, ref c0)) return null;
            if (!ScreenToClient(hwnd, ref c1)) return null;
            if (!PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, MakeLParam(c0.X, c0.Y))) return null;
            if (!PostMessage(hwnd, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), MakeLParam(c0.X, c0.Y))) return null;
            Thread.Sleep(Math.Max(1, _cfg.ActionDelayMs));
            int steps = 10;
            int delay = Math.Max(1, durationMs / steps);
            for (int i = 1; i <= steps; i++)
            {
                int x = c0.X + (int)Math.Round((c1.X - c0.X) * (double)i / steps);
                int y = c0.Y + (int)Math.Round((c1.Y - c0.Y) * (double)i / steps);
                if (!PostMessage(hwnd, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), MakeLParam(x, y))) return null;
                Thread.Sleep(delay);
            }
            if (!PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, MakeLParam(c1.X, c1.Y))) return null;
            return "post";
        }

        // WM_MOUSEWHEEL / WM_MOUSEHWHEEL to the window at the point; lParam is
        // screen coordinates, the delta sits in the high word of wParam.
        private static string TryPostScroll(int sx, int sy, int dx, int dy)
        {
            IntPtr hwnd = DeepestChildAt(sx, sy);
            if (hwnd == IntPtr.Zero) return null;
            IntPtr lp = MakeLParam(sx, sy);
            if (dy != 0)
            {
                int wp = ((dy * 120) & 0xFFFF) << 16;
                if (!PostMessage(hwnd, WM_MOUSEWHEEL, new IntPtr(wp), lp)) return null;
            }
            if (dx != 0)
            {
                int wp = ((dx * 120) & 0xFFFF) << 16;
                if (!PostMessage(hwnd, WM_MOUSEHWHEEL, new IntPtr(wp), lp)) return null;
            }
            return "post";
        }

        private void ScrollBy(int dx, int dy)
        {
            if (dy != 0) SendMouse(MOUSEEVENTF_WHEEL, unchecked((uint)(dy * 120)));
            if (dx != 0) SendMouse(MOUSEEVENTF_HWHEEL, unchecked((uint)(dx * 120)));
        }

        private static void AddKey(List<INPUT> batch, ushort vk, bool up)
        {
            INPUT i = new INPUT();
            i.type = 1;
            i.u.ki.wVk = vk;
            i.u.ki.wScan = 0;
            i.u.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
            i.u.ki.time = 0;
            i.u.ki.dwExtraInfo = IntPtr.Zero;
            batch.Add(i);
        }

        private static void AddUnicode(List<INPUT> batch, ushort scan, bool up)
        {
            INPUT i = new INPUT();
            i.type = 1;
            i.u.ki.wVk = 0;
            i.u.ki.wScan = scan;
            i.u.ki.dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0);
            i.u.ki.time = 0;
            i.u.ki.dwExtraInfo = IntPtr.Zero;
            batch.Add(i);
        }

        private static void FlushInputs(List<INPUT> batch)
        {
            if (batch == null || batch.Count == 0) return;
            int sent = (int)SendInput((uint)batch.Count, batch.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            if (sent != batch.Count)
                throw new Exception("SendInput 只发送了 " + sent + "/" + batch.Count +
                    " 个事件 (Win32 " + Marshal.GetLastWin32Error() + ")");
        }

        private void TypeText(string text)
        {
            if (text == null || text.Length == 0) return;
            List<INPUT> batch = new List<INPUT>();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    AddKey(batch, 0x0D, false);
                    AddKey(batch, 0x0D, true);
                }
                else
                {
                    AddUnicode(batch, (ushort)ch, false);
                    AddUnicode(batch, (ushort)ch, true);
                }
                if (batch.Count >= 64)
                {
                    FlushInputs(batch);
                    batch.Clear();
                    Thread.Sleep(_cfg.ClickHoldMs);
                }
            }
            FlushInputs(batch);
        }

        private static ushort KeyVk(string name)
        {
            string n = (name == null ? "" : name).Trim().ToLowerInvariant();
            if (n.Length == 0) return 0;
            switch (n)
            {
                case "ctrl": case "control": return 0x11;
                case "shift": return 0x10;
                case "alt": case "menu": return 0x12;
                case "win": case "cmd": case "meta": case "super": return 0x5B;
                case "enter": case "return": return 0x0D;
                case "esc": case "escape": return 0x1B;
                case "tab": return 0x09;
                case "space": return 0x20;
                case "backspace": return 0x08;
                case "delete": case "del": return 0x2E;
                case "insert": case "ins": return 0x2D;
                case "home": return 0x24;
                case "end": return 0x23;
                case "pageup": case "pgup": return 0x21;
                case "pagedown": case "pgdn": return 0x22;
                case "up": case "arrowup": return 0x26;
                case "down": case "arrowdown": return 0x28;
                case "left": case "arrowleft": return 0x25;
                case "right": case "arrowright": return 0x27;
                case "printscreen": return 0x2C;
                case "capslock": return 0x14;
                case "minus": return 0xBD;
                case "plus": return 0xBB;
                case "comma": return 0xBC;
                case "period": return 0xBE;
                case "slash": return 0xBF;
                case "semicolon": return 0xBA;
                case "quote": return 0xDE;
                case "backslash": return 0xDC;
                case "bracketleft": return 0xDB;
                case "bracketright": return 0xDD;
                case "backtick": return 0xC0;
            }
            if (n.Length >= 2 && n[0] == 'f')
            {
                int fn;
                if (int.TryParse(n.Substring(1), out fn) && fn >= 1 && fn <= 12)
                    return (ushort)(0x70 + fn - 1);
            }
            if (n.Length == 1)
            {
                char c = char.ToUpperInvariant(n[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (ushort)c;
            }
            return 0;
        }

        private void Chord(List<string> keys)
        {
            if (keys == null || keys.Count == 0) throw new Exception("key 动作需要非空 keys[]");
            List<ushort> vks = new List<ushort>();
            for (int i = 0; i < keys.Count && i < 6; i++)
            {
                ushort vk = KeyVk(keys[i]);
                if (vk == 0) throw new Exception("未知按键名: " + keys[i]);
                vks.Add(vk);
            }
            List<INPUT> down = new List<INPUT>();
            List<INPUT> up = new List<INPUT>();
            for (int i = 0; i < vks.Count; i++) AddKey(down, vks[i], false);
            for (int i = vks.Count - 1; i >= 0; i--) AddKey(up, vks[i], true);
            FlushInputs(down);
            Thread.Sleep(_cfg.ClickHoldMs);
            FlushInputs(up);
        }

        // Ctrl+V friend: the clipboard must be written from an STA thread.
        private static void SetClipboardText(string text)
        {
            Exception err = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        try
                        {
                            Clipboard.SetText(text);
                            err = null;
                            return;
                        }
                        catch (Exception ex)
                        {
                            err = ex;
                            Thread.Sleep(60);
                        }
                    }
                }
                catch (Exception ex) { err = ex; }
            });
            try { t.SetApartmentState(ApartmentState.STA); } catch { }
            t.IsBackground = true;
            t.Name = "deepdive-clipboard";
            t.Start();
            t.Join(3000);
            if (err != null) throw new Exception("剪贴板写入失败: " + err.Message);
        }

        // Info actions whose result is worth handing back to the model.
        private static bool IsInfoAction(string type)
        {
            return type == "clipboard_get" || type == "list_windows";
        }

        // Clipboard read, also from an STA thread (WinForms Clipboard needs one).
        private static string ReadClipboardText()
        {
            string text = "";
            Exception err = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        try
                        {
                            if (Clipboard.ContainsText()) text = Clipboard.GetText() ?? "";
                            err = null;
                            return;
                        }
                        catch (Exception ex)
                        {
                            err = ex;
                            Thread.Sleep(60);
                        }
                    }
                }
                catch (Exception ex) { err = ex; }
            });
            try { t.SetApartmentState(ApartmentState.STA); } catch { }
            t.IsBackground = true;
            t.Name = "deepdive-clipboard-read";
            t.Start();
            t.Join(3000);
            if (err != null) throw new Exception("剪贴板读取失败: " + err.Message);
            return text;
        }

        private void SleepInterruptible(int ms)
        {
            int left = ms;
            while (left > 0 && !_stop)
            {
                int chunk = Math.Min(50, left);
                Thread.Sleep(chunk);
                left -= chunk;
            }
        }

        // ---- coordinate mapping (image px → screen px) ---------------------
        private static int MapX(int ix, Rectangle rect, int iw)
        {
            int x = rect.X + (int)Math.Round((double)ix * rect.Width / iw);
            if (x < rect.X) x = rect.X;
            if (x > rect.Right - 1) x = rect.Right - 1;
            return x;
        }

        private static int MapY(int iy, Rectangle rect, int ih)
        {
            int y = rect.Y + (int)Math.Round((double)iy * rect.Height / ih);
            if (y < rect.Y) y = rect.Y;
            if (y > rect.Bottom - 1) y = rect.Bottom - 1;
            return y;
        }

        private static Point MapPoint(Dictionary<string, object> act, string key, Rectangle rect, int iw, int ih)
        {
            object v;
            if (!act.TryGetValue(key, out v) || v == null) throw new Exception("缺少字段: " + key);
            Dictionary<string, object> d = v as Dictionary<string, object>;
            if (d != null)
            {
                return new Point(MapX(ReqInt(d, "x"), rect, iw), MapY(ReqInt(d, "y"), rect, ih));
            }
            List<object> arr = ListOf(act, key);
            if (arr != null && arr.Count == 2)
            {
                return new Point(MapX(ToInt(arr[0], 0), rect, iw), MapY(ToInt(arr[1], 0), rect, ih));
            }
            throw new Exception(key + " 需要 {x,y}");
        }

        // ---- action execution ---------------------------------------------
        internal string ExecuteAction(Dictionary<string, object> act, Rectangle rect, int iw, int ih)
        {
            string type = Str(act, "type").ToLowerInvariant();
            string result = RunAction(type, act, rect, iw, ih);
            // Inter-action pause (DEEPDIVE_ACTION_SPEED): deliberate/balanced/fast.
            if (type != "wait" && !_stop) SleepInterruptible(_cfg.ActionDelayMs);
            return result;
        }

        private string RunAction(string type, Dictionary<string, object> act, Rectangle rect, int iw, int ih)
        {
            switch (type)
            {
                case "move":
                    {
                        int x = MapX(ReqInt(act, "x"), rect, iw);
                        int y = MapY(ReqInt(act, "y"), rect, ih);
                        VirtualMove(x, y);
                        return "move 虚拟 (" + x + "," + y + ")";
                    }
                case "click":
                    {
                        int x = MapX(ReqInt(act, "x"), rect, iw);
                        int y = MapY(ReqInt(act, "y"), rect, ih);
                        string button = Str(act, "button");
                        if (button.Length == 0) button = "left";
                        int count = Clamp(IntOf(act, "count", 1), 1, 5);
                        string path = VirtualClick(x, y, button, count);
                        return "click " + x + "," + y + " ×" + count + " [" + path + "]";
                    }
                case "drag":
                    {
                        Point from = MapPoint(act, "from", rect, iw, ih);
                        Point to = MapPoint(act, "to", rect, iw, ih);
                        int dur = Clamp(IntOf(act, "duration_ms", 300), 20, 5000);
                        VirtualMove(from.X, from.Y);
                        string path = TryPostDrag(from, to, dur);
                        if (path == null)
                        {
                            DragTo(from, to, dur);
                            path = "real";
                        }
                        else
                        {
                            VirtualMove(to.X, to.Y);
                        }
                        return "drag " + from.X + "," + from.Y + " → " + to.X + "," + to.Y + " [" + path + "]";
                    }
                case "scroll":
                    {
                        bool hasPoint = act.ContainsKey("x") && act.ContainsKey("y");
                        int sx = 0, sy = 0;
                        if (hasPoint)
                        {
                            sx = MapX(ReqInt(act, "x"), rect, iw);
                            sy = MapY(ReqInt(act, "y"), rect, ih);
                            VirtualMove(sx, sy);
                        }
                        int dy = IntOf(act, "dy", 0);
                        int dx = IntOf(act, "dx", 0);
                        string path = hasPoint ? TryPostScroll(sx, sy, dx, dy) : null;
                        if (path == null)
                        {
                            if (hasPoint) MoveTo(sx, sy);
                            ScrollBy(dx, dy);
                            path = "real";
                        }
                        return "scroll dy=" + dy + " dx=" + dx + " [" + path + "]";
                    }
                case "type":
                    {
                        string text = Str(act, "text");
                        if (text.Length > 20000) throw new Exception("type 动作的文本超过 20000 字符");
                        TypeText(text);
                        return "type " + Trunc(text, 24);
                    }
                case "key":
                    {
                        List<string> keys = StringList(act, "keys");
                        if (keys == null || keys.Count == 0) throw new Exception("key 动作需要 keys[]");
                        Chord(keys);
                        return "key " + string.Join("+", keys.ToArray());
                    }
                case "click_text":
                    {
                        string text = Str(act, "text").Trim();
                        if (text.Length == 0) throw new Exception("click_text 需要 text");
                        string role = Str(act, "role").Trim();
                        int index = Clamp(IntOf(act, "index", 0), 0, 400);
                        string button = Str(act, "button").Trim();
                        if (button.Length == 0) button = "left";
                        int count = Clamp(IntOf(act, "count", 1), 1, 5);
                        UiSnapshot snap = UiAutomation.Snapshot();
                        List<UiMatch> hits = UiAutomation.Find(snap, text, role);
                        if (hits.Count <= index)
                        {
                            string cands = UiAutomation.Candidates(snap, text, role, 6);
                            throw new Exception("click_text 没找到「" + text + "」" +
                                (role.Length > 0 ? " (role=" + role + ")" : "") +
                                "；候选: " + (cands.Length > 0 ? cands : "(无)"));
                        }
                        UiMatch m = hits[index];
                        int cx = (int)Math.Round(m.X + m.W / 2.0);
                        int cy = (int)Math.Round(m.Y + m.H / 2.0);
                        VirtualMove(cx, cy);
                        string path = null;
                        if (count == 1 && button == "left" && TryUiaElementAction(m.Element)) path = "uia";
                        if (path == null) path = VirtualClick(cx, cy, button, count);
                        return "click_text " + text + " → " + m.Type + " " + Trunc(m.Name, 30) +
                            " @ " + cx + "," + cy + " [" + path + "]";
                    }
                case "set_text":
                    {
                        object rawValue;
                        if (!act.ContainsKey("value") || !act.TryGetValue("value", out rawValue) || rawValue == null)
                            throw new Exception("set_text 需要 value");
                        string value = Convert.ToString(rawValue);
                        string target = Str(act, "text").Trim();
                        UiMatch chosen = null;
                        if (target.Length > 0)
                        {
                            UiSnapshot snap = UiAutomation.Snapshot();
                            List<UiMatch> hits = UiAutomation.Find(snap, target, "edit");
                            if (hits.Count == 0) hits = UiAutomation.Find(snap, target, "document");
                            if (hits.Count > 0) chosen = hits[0];
                        }
                        AutomationElement el = null;
                        if (chosen != null) el = chosen.Element;
                        if (el == null) { try { el = AutomationElement.FocusedElement; } catch { el = null; } }
                        if (el == null)
                            throw new Exception("set_text 找不到可编辑控件" +
                                (target.Length > 0 ? "「" + target + "」" : "（前台窗口没有焦点元素）"));
                        bool applied = false;
                        try
                        {
                            object pat;
                            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out pat) && pat != null)
                            {
                                ValuePattern vp = (ValuePattern)pat;
                                if (!vp.Current.IsReadOnly) { vp.SetValue(value); applied = true; }
                            }
                        }
                        catch { applied = false; }
                        if (!applied)
                        {
                            try { el.SetFocus(); } catch { }
                            Thread.Sleep(_cfg.ActionDelayMs);
                            Chord(new List<string>(new string[] { "ctrl", "a" }));
                            TypeText(value);
                        }
                        return "set_text " + (chosen != null ? chosen.Type + " " + Trunc(chosen.Name, 24) : "焦点控件") +
                            " ← " + Trunc(value, 24);
                    }
                case "focus_window":
                    {
                        string title = Str(act, "title").Trim();
                        if (title.Length == 0) throw new Exception("focus_window 需要 title");
                        if (!UiAutomation.FocusWindow(title))
                            throw new Exception("找不到标题包含「" + title + "」的窗口。当前可见窗口: " + UiAutomation.WindowTitles(8));
                        Thread.Sleep(120);
                        return "focus_window " + title;
                    }
                case "launch":
                    {
                        string target = Str(act, "target").Trim();
                        if (target.Length == 0) throw new Exception("launch 需要 target");
                        bool started = false;
                        try
                        {
                            ProcessStartInfo psi = new ProcessStartInfo(target);
                            psi.UseShellExecute = true;
                            Process.Start(psi);
                            started = true;
                        }
                        catch { started = false; }
                        if (!started)
                        {
                            // Win+R fallback: win+r, wait 350 ms, type the target, Enter, wait 500 ms.
                            Chord(new List<string>(new string[] { "win", "r" }));
                            Thread.Sleep(350);
                            TypeText(target);
                            Chord(new List<string>(new string[] { "enter" }));
                            Thread.Sleep(500);
                        }
                        return "launch " + target + (started ? "" : " (Win+R)");
                    }
                case "paste":
                    {
                        object rawText;
                        if (!act.ContainsKey("text") || !act.TryGetValue("text", out rawText) || rawText == null)
                            throw new Exception("paste 需要 text");
                        string pasted = Convert.ToString(rawText);
                        SetClipboardText(pasted);
                        Thread.Sleep(_cfg.ActionDelayMs);
                        Chord(new List<string>(new string[] { "ctrl", "v" }));
                        return "paste " + Trunc(pasted, 30);
                    }
                case "wait":
                    {
                        int ms = Clamp(IntOf(act, "ms", 100), 0, 15000);
                        SleepInterruptible(ms);
                        return "wait " + ms + "ms";
                    }
                case "clipboard_get":
                    {
                        string text = ReadClipboardText();
                        text = (text == null ? "" : text).Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
                        if (text.Length > 2000) text = text.Substring(0, 2000);
                        return "clipboard_get: " + text;
                    }
                case "list_windows":
                    {
                        return "list_windows: " + UiAutomation.WindowTitles(15);
                    }
                default:
                    throw new Exception("未知动作类型: " + (type.Length == 0 ? "(空)" : type));
            }
        }

        // ---- JSON helpers -------------------------------------------------
        private static int Clamp(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private static string Trunc(string s, int n)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length <= n) return s;
            return s.Substring(0, n) + "…";
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            return Convert.ToString(v);
        }

        private static bool BoolOf(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return false;
            try
            {
                if (v is bool) return (bool)v;
                string s = v as string;
                if (s != null)
                {
                    s = s.Trim().ToLowerInvariant();
                    return s == "true" || s == "1" || s == "yes";
                }
                return Convert.ToBoolean(v);
            }
            catch { return false; }
        }

        private static int ToInt(object o, int fallback)
        {
            if (o == null) return fallback;
            try
            {
                string s = o as string;
                if (s != null)
                {
                    double sd;
                    if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out sd))
                        return (int)Math.Round(sd);
                    return int.Parse(s, CultureInfo.InvariantCulture);
                }
                return Convert.ToInt32(Math.Round(Convert.ToDouble(o, CultureInfo.InvariantCulture)));
            }
            catch { return fallback; }
        }

        private static int IntOf(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return fallback;
            return ToInt(v, fallback);
        }

        private static int ReqInt(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null)
                throw new Exception("缺少字段: " + key);
            return ToInt(v, 0);
        }

        private static List<object> ListOf(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            if (v is string) return null;
            return PartsOf(v);
        }

        private static List<string> StringList(Dictionary<string, object> d, string key)
        {
            List<object> raw = ListOf(d, key);
            if (raw == null) return null;
            List<string> outList = new List<string>();
            for (int i = 0; i < raw.Count; i++) outList.Add(Convert.ToString(raw[i]));
            return outList;
        }
    }

    // ---- local diagnostics -------------------------------------------------
    // Paint / timer code in a tray-less background bar must never raise the
    // modal ".NET Framework" crash dialog: every failure is I/O-logged to
    // %USERPROFILE%\.deepdive\overlay-error.log and the bar keeps running.
    internal static class Diag
    {
        public static void Log(string where, Exception ex)
        {
            try
            {
                string up = Environment.GetEnvironmentVariable("USERPROFILE");
                if (up == null || up.Length == 0) up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (up == null || up.Length == 0) return;
                string d = Path.Combine(up, ".deepdive");
                Directory.CreateDirectory(d);
                File.AppendAllText(Path.Combine(d, "overlay-error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + where + "] " +
                    (ex == null ? "(no exception)" : ex.ToString()) + "\n",
                    new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // ---- theme -------------------------------------------------------------
    // SPEC4: the DeepSeek tint is #4D6BFA; the other entries are reserved so a
    // different theme only has to switch Tint.Active.
    internal sealed class Tint
    {
        public readonly string Name;
        public readonly Color Value;

        public Tint(string name, int r, int g, int b)
        {
            Name = name;
            Value = Color.FromArgb(r, g, b);
        }

        public static readonly Tint DeepSeek = new Tint("deepseek", 0x4D, 0x6B, 0xFA);
        public static readonly Tint Teal = new Tint("teal", 15, 153, 158);
        public static readonly Tint Pink = new Tint("pink", 219, 77, 143);
        public static readonly Tint Amber = new Tint("amber", 219, 148, 26);
        public static readonly Tint Sky = new Tint("sky", 18, 148, 214);

        public static Tint Active { get { return DeepSeek; } }
    }

    // ---- drawing helpers shared by the bar and the cursor -------------------
    internal static class Gfx
    {
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d < 1f) d = 1f;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Scale(Color c, float f)
        {
            int r = (int)Math.Round(c.R * f);
            int g = (int)Math.Round(c.G * f);
            int b = (int)Math.Round(c.B * f);
            if (r < 0) r = 0; if (r > 255) r = 255;
            if (g < 0) g = 0; if (g > 255) g = 255;
            if (b < 0) b = 0; if (b > 255) b = 255;
            return Color.FromArgb(c.A, r, g, b);
        }
    }

    // ---- the round mic / stop buttons of the command capsule ----------------
    internal sealed class GlyphButton : Control
    {
        public const int KindMic = 0;
        public const int KindStop = 1;

        public int Kind = KindMic;
        public bool Active;
        private bool _hover;
        private bool _down;

        public GlyphButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float w = Width, h = Height;
            float d = Math.Min(w, h);
            RectangleF circle = new RectangleF((w - d) / 2f, (h - d) / 2f, d, d);

            if (Kind == KindMic)
            {
                int a = _down ? 96 : (_hover ? 76 : 42);
                if (Active) a = 130;
                Color fill = Active ? Color.FromArgb(120, 0x3F, 0xB9, 0x50) : Color.FromArgb(a, 255, 255, 255);
                using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, circle);
                using (SolidBrush b = new SolidBrush(Color.White))
                {
                    float bw = d * 0.072f;
                    float gap = d * 0.105f;
                    float[] hs = new float[] { 0.24f, 0.40f, 0.30f };
                    float total = 3f * bw + 2f * gap;
                    float x0 = (w - total) / 2f;
                    for (int i = 0; i < 3; i++)
                    {
                        float bh = d * hs[i];
                        float y0 = (h - bh) / 2f;
                        using (GraphicsPath p = Gfx.RoundRect(new RectangleF(x0 + i * (bw + gap), y0, bw, bh), bw / 2f))
                        using (SolidBrush s = new SolidBrush(Color.White))
                            g.FillPath(s, p);
                    }
                }
            }
            else
            {
                int wv = _down ? 232 : (_hover ? 255 : 246);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(wv, wv, wv)))
                    g.FillEllipse(b, circle);
                float sq = d * 12f / 38f;
                float rad = d * 3f / 38f;
                RectangleF q = new RectangleF((w - sq) / 2f, (h - sq) / 2f, sq, sq);
                using (GraphicsPath p = Gfx.RoundRect(q, rad))
                using (SolidBrush s = new SolidBrush(Color.FromArgb((int)Math.Round(255 * 0.85), Color.Black)))
                    g.FillPath(s, p);
            }
        }
    }

    // ---- cursor companion controller ----------------------------------------
    // A 210x64 DIP, click-through, always-on-top window with per-pixel alpha
    // (UpdateLayeredWindow + a 32bpp ARGB bitmap drawn with GDI+): the tinted
    // tail-less pointer, its aura / shadow / glow, and the "DeepDive" name tag.
    // It runs on its own STA thread; a 15 ms timer on that thread reads the
    // shared state below, eases the pointer (0.28 s ease-in-out) and hides it
    // when the idle timer runs out.
    internal static class CursorCompanion
    {
        public static readonly object Sync = new object();
        public static readonly Stopwatch Clock = Stopwatch.StartNew();

        // shared state, guarded by Sync
        public static bool Wanted;
        public static bool Hold;
        public static float CurX, CurY;
        public static float FromX, FromY, ToX, ToY;
        public static long AnimStart, AnimMs;
        public static bool Animating;
        public static long HideAt;

        private static bool _started;
        private static CursorWindow _window;
        private static readonly ManualResetEvent Ready = new ManualResetEvent(false);

        public static void EnsureStarted()
        {
            lock (Sync)
            {
                if (_started) return;
                _started = true;
            }
            try
            {
                Thread t = new Thread(CursorThread);
                t.IsBackground = true;
                t.Name = "deepdive-cursor";
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                Ready.WaitOne(2500);
            }
            catch { }
        }

        private static void CursorThread()
        {
            try
            {
                CursorWindow w = new CursorWindow();
                IntPtr h = w.Handle;
                _window = w;
                Ready.Set();
                Application.Run(new ApplicationContext(w));
            }
            catch
            {
                Ready.Set();
            }
        }

        // A task started with no point yet: appear at (sx, sy) and stay visible
        // for as long as the run lasts.
        public static void BeginRun(int sx, int sy)
        {
            EnsureStarted();
            lock (Sync)
            {
                Hold = true;
                Wanted = true;
                CurX = sx; CurY = sy;
                FromX = sx; FromY = sy;
                ToX = sx; ToY = sy;
                Animating = false;
                HideAt = 0;
            }
        }

        // A step point: glide there in 0.28 s. Outside a run the companion hides
        // 3.5 s after this last point.
        public static void Point(int sx, int sy)
        {
            EnsureStarted();
            lock (Sync)
            {
                long now = Clock.ElapsedMilliseconds;
                if (!Wanted)
                {
                    Wanted = true;
                    CurX = sx; CurY = sy;
                    FromX = sx; FromY = sy;
                    ToX = sx; ToY = sy;
                    Animating = false;
                }
                else
                {
                    FromX = CurX; FromY = CurY;
                    ToX = sx; ToY = sy;
                    AnimStart = now;
                    AnimMs = 280;
                    Animating = true;
                }
                HideAt = Hold ? 0 : now + 3500;
            }
        }

        public static void EndRun()
        {
            lock (Sync)
            {
                Hold = false;
                if (!Wanted) return;
                HideAt = Clock.ElapsedMilliseconds + 1800;
            }
        }

        public static void HideNow()
        {
            lock (Sync)
            {
                Wanted = false;
                Animating = false;
                Hold = false;
                HideAt = 0;
            }
        }
    }

    // ---- the companion window (per-pixel alpha) ------------------------------
    internal sealed class CursorWindow : Form
    {
        public const float W_DIP = 210f;
        public const float H_DIP = 64f;
        public const float TIP_DIP = 9f;

        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_HIDE = 0;
        private const int ULW_ALPHA = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int CX; public int CY; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")]
        private static extern int GetDpiForWindow(IntPtr hwnd);

        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private System.Windows.Forms.Timer _timer;
        private float _scale = 1f;
        private int _pxW = 1;
        private int _pxH = 1;
        private bool _shown;
        private int _lastTipX = int.MinValue;
        private int _lastTipY = int.MinValue;

        public CursorWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            Text = "DeepDive Cursor";
            Location = new Point(-4000, -4000);
            Size = new Size(1, 1);
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED;
                return cp;
            }
        }

        // UpdateLayeredWindow owns the pixels; the form never paints itself.
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dpi = 96;
                try { dpi = GetDpiForWindow(Handle); }
                catch { dpi = 96; }
                if (dpi <= 0) dpi = 96;
                _scale = dpi / 96f;
            }
            catch { _scale = 1f; }
            BuildSurface();
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 15;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { if (_timer != null) { _timer.Stop(); _timer.Dispose(); _timer = null; } } catch { }
            ReleaseSurface();
            base.OnHandleDestroyed(e);
        }

        private void ReleaseSurface()
        {
            try
            {
                if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
                if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
            }
            catch { }
            try { if (_hBmp != IntPtr.Zero) DeleteObject(_hBmp); } catch { }
            _memDc = IntPtr.Zero;
            _hBmp = IntPtr.Zero;
            _oldBmp = IntPtr.Zero;
        }

        private void BuildSurface()
        {
            float s = _scale;
            int w = (int)Math.Round(W_DIP * s);
            int h = (int)Math.Round(H_DIP * s);
            if (w < 8) w = 8;
            if (h < 8) h = 8;
            _pxW = w;
            _pxH = h;
            IntPtr hbmp;
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    try { PaintCompanion(g, s); }
                    catch (Exception ex) { Diag.Log("cursor-paint", ex); }
                }
                hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            }
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr old = SelectObject(mem, hbmp);
            ReleaseDC(IntPtr.Zero, screen);
            ReleaseSurface();
            _memDc = mem;
            _hBmp = hbmp;
            _oldBmp = old;
        }

        private static double EaseInOut(double t)
        {
            if (t < 0.5) return 4.0 * t * t * t;
            double u = -2.0 * t + 2.0;
            return 1.0 - (u * u * u) / 2.0;
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                TickOnce();
            }
            catch (Exception ex)
            {
                Diag.Log("cursor", ex);
            }
        }

        private void TickOnce()
        {
            lock (CursorCompanion.Sync)
            {
                long now = CursorCompanion.Clock.ElapsedMilliseconds;
                if (!CursorCompanion.Wanted)
                {
                    if (_shown)
                    {
                        ShowWindow(Handle, SW_HIDE);
                        _shown = false;
                        _lastTipX = int.MinValue;
                        _lastTipY = int.MinValue;
                    }
                    return;
                }
                if (CursorCompanion.Animating)
                {
                    long el = now - CursorCompanion.AnimStart;
                    double t = CursorCompanion.AnimMs <= 0 ? 1.0 : (double)el / CursorCompanion.AnimMs;
                    if (t < 0) t = 0;
                    if (t >= 1.0) { t = 1.0; CursorCompanion.Animating = false; }
                    double k2 = EaseInOut(t);
                    CursorCompanion.CurX = (float)(CursorCompanion.FromX +
                        (CursorCompanion.ToX - CursorCompanion.FromX) * k2);
                    CursorCompanion.CurY = (float)(CursorCompanion.FromY +
                        (CursorCompanion.ToY - CursorCompanion.FromY) * k2);
                }
                int tx = (int)Math.Round(CursorCompanion.CurX);
                int ty = (int)Math.Round(CursorCompanion.CurY);
                if (!_shown || tx != _lastTipX || ty != _lastTipY || CursorCompanion.Animating)
                {
                    Push(tx, ty);
                    _lastTipX = tx;
                    _lastTipY = ty;
                }
                if (!CursorCompanion.Hold && CursorCompanion.HideAt > 0 && now >= CursorCompanion.HideAt)
                {
                    CursorCompanion.Wanted = false;
                    CursorCompanion.HideAt = 0;
                    if (_shown)
                    {
                        ShowWindow(Handle, SW_HIDE);
                        _shown = false;
                    }
                }
            }
        }

        // Push the cached 32bpp surface at the screen position whose pointer tip
        // is (tipX, tipY): window top-left = tip - (9,9) DIP * dpi.
        private void Push(int tipX, int tipY)
        {
            if (_memDc == IntPtr.Zero) return;
            POINT dst;
            dst.X = (int)Math.Round(tipX - TIP_DIP * _scale);
            dst.Y = (int)Math.Round(tipY - TIP_DIP * _scale);
            SIZE size;
            size.CX = _pxW;
            size.CY = _pxH;
            POINT src;
            src.X = 0;
            src.Y = 0;
            BLENDFUNCTION bf;
            bf.BlendOp = 0;            // AC_SRC_OVER
            bf.BlendFlags = 0;
            bf.SourceConstantAlpha = 255;
            bf.AlphaFormat = 1;        // AC_SRC_ALPHA
            if (!_shown)
            {
                ShowWindow(Handle, SW_SHOWNOACTIVATE);
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                _shown = true;
            }
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref bf, ULW_ALPHA);
        }

        // ---- painting (DIP * scale, GDI+) ----------------------------------
        private static void PaintCompanion(Graphics g, float s)
        {
            Color tint = Tint.Active.Value;

            // two soft aura ellipses under the pointer (42x34 @ (-4,8), 26x20 @ (4,13))
            DrawAura(g, (6f - 4f) * s, (6f + 8f) * s, 42f * s, 34f * s, tint, 0.34f);
            DrawAura(g, (6f + 4f) * s, (6f + 13f) * s, 26f * s, 20f * s, tint, 0.68f);

            using (GraphicsPath path = PointerPath(s))
            {
                // black shadow (r2.5, y1.5) and tint glow (r8, y4)
                DrawHalo(g, path, 0f, 1.5f * s, 2.5f * s, Color.Black, 0.45f);
                DrawHalo(g, path, 0f, 4f * s, 8f * s, tint, 0.55f);

                RectangleF b = path.GetBounds();
                Color top = tint;
                Color bottom = Gfx.Scale(tint, 0.90f);
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new PointF(b.Left, b.Top - 1f), new PointF(b.Left, b.Bottom + 1f), top, bottom))
                {
                    g.FillPath(lb, path);
                }
                using (Pen pen = new Pen(Color.FromArgb((int)Math.Round(255 * 0.62), Color.White), 0.75f * s))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPath(pen, path);
                }
            }

            DrawNameTag(g, s, tint);
        }

        // Tail-less teardrop pointer: tip at (9,9), a 10 DIP radius body whose
        // two tangent lines meet the tip, spanning roughly 22 x 23 DIP.
        private static GraphicsPath PointerPath(float s)
        {
            float tx = 9f, ty = 9f;
            float cx = 20.5f, cy = 21.5f, r = 10f;
            float dx = cx - tx, dy = cy - ty;
            double d = Math.Sqrt(dx * dx + dy * dy);
            double a = Math.Asin(r / d);
            double baseAng = Math.Atan2(dy, dx);
            double a1 = baseAng + a;
            double a2 = baseAng - a;
            float p1x = (float)(cx + r * Math.Cos(a1));
            float p1y = (float)(cy + r * Math.Sin(a1));
            float p2x = (float)(cx + r * Math.Cos(a2));
            float p2y = (float)(cy + r * Math.Sin(a2));
            float deg1 = (float)(a1 * 180.0 / Math.PI);
            float sweep = (float)(360.0 - 2.0 * a * 180.0 / Math.PI);
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddLine(tx * s, ty * s, p1x * s, p1y * s);
            p.AddArc((cx - r) * s, (cy - r) * s, 2f * r * s, 2f * r * s, deg1, sweep);
            p.AddLine(p2x * s, p2y * s, tx * s, ty * s);
            p.CloseFigure();
            return p;
        }

        private static void DrawAura(Graphics g, float x, float y, float w, float h, Color c, float alpha)
        {
            if (w <= 0 || h <= 0) return;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(x, y, w, h);
                using (PathGradientBrush pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterColor = Color.FromArgb((int)Math.Round(255 * alpha), c);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    pgb.CenterPoint = new PointF(x + w * 0.5f, y + h * 0.5f);
                    g.FillPath(pgb, gp);
                }
            }
        }

        // Cheap blur: stacked outlines + fills of growing width, outermost first.
        private static void DrawHalo(Graphics g, GraphicsPath path, float dx, float dy, float blur,
            Color color, float alpha)
        {
            const int steps = 8;
            using (GraphicsPath p = (GraphicsPath)path.Clone())
            {
                if (dx != 0f || dy != 0f)
                {
                    using (Matrix m = new Matrix())
                    {
                        m.Translate(dx, dy);
                        p.Transform(m);
                    }
                }
                int a = (int)Math.Round(255 * alpha / steps * 0.9f);
                if (a < 1) a = 1;
                for (int i = steps; i >= 1; i--)
                {
                    float grow = blur * i / steps;
                    using (Pen pen = new Pen(Color.FromArgb(a, color), Math.Max(0.5f, grow * 2f)))
                    {
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPath(pen, p);
                    }
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(a, color)))
                        g.FillPath(b, p);
                }
            }
        }

        // Rounded name tag at (24,24): tint fill, white 11pt semibold text,
        // 8 x 3.5 DIP padding, 0.28 alpha white edge, black shadow r3 y1.5,
        // never wider than 168 DIP.
        private static void DrawNameTag(Graphics g, float s, Color tint)
        {
            string text = "DeepDive";
            Font font = null;
            try { font = new Font(new FontFamily("Segoe UI Semibold"), 11f, FontStyle.Regular); }
            catch { font = null; }
            if (font == null)
            {
                try { font = new Font(new FontFamily("Segoe UI"), 11f, FontStyle.Bold); }
                catch { font = null; }
            }
            if (font == null) font = new Font(FontFamily.GenericSansSerif, 11f, FontStyle.Bold);

            using (font)
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Center;
                SizeF ts = g.MeasureString(text, font, 10000, sf);
                float lh = font.GetHeight(g);
                if (ts.Height > lh) lh = ts.Height;
                float padX = 8f * s;
                float padY = 3.5f * s;
                float w = ts.Width + 2f * padX;
                float h = lh + 2f * padY;
                float maxW = 168f * s;
                if (w > maxW) w = maxW;
                float x = 24f * s;
                float y = 24f * s;
                using (GraphicsPath tag = Gfx.RoundRect(new RectangleF(x, y, w, h), h * 0.5f))
                {
                    DrawHalo(g, tag, 0f, 1.5f * s, 3f * s, Color.Black, 0.28f);
                    using (SolidBrush b = new SolidBrush(tint)) g.FillPath(b, tag);
                    using (Pen p = new Pen(Color.FromArgb((int)Math.Round(255 * 0.28), Color.White), 0.6f * s))
                    {
                        p.LineJoin = LineJoin.Round;
                        g.DrawPath(p, tag);
                    }
                }
                RectangleF tr = new RectangleF(x + padX, y, w - 2f * padX, h);
                if (ts.Width > w - 2f * padX)
                {
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags |= StringFormatFlags.NoClip;
                }
                using (SolidBrush tb = new SolidBrush(Color.White))
                    g.DrawString(text, font, tb, tr, sf);
            }
        }
    }

    // ---- UI Automation -----------------------------------------------------
    internal sealed class UiMatch
    {
        public AutomationElement Element;
        public string Name = "";
        public string Type = "";
        public double X;
        public double Y;
        public double W;
        public double H;
    }

    internal sealed class UiSnapshot
    {
        public string Window = "";
        public string Process = "";
        public int Pid;
        public string Error = "";
        public List<UiMatch> Matches = new List<UiMatch>();
    }

    internal static class UiAutomation
    {
        private const int MAX_DESCENDANTS = 400;
        private const int MAX_ELEMENT_LINES = 38;   // + header + "…（已截断）" = 40 lines
        private const int MAX_TOTAL_CHARS = 1600;
        private const int MAX_NAME_IN_LINE = 48;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private static int _selfPid = -1;

        private static int SelfPid()
        {
            if (_selfPid < 0)
            {
                try { _selfPid = Process.GetCurrentProcess().Id; }
                catch { _selfPid = 0; }
            }
            return _selfPid;
        }

        private static bool IsOwnWindow(IntPtr hwnd)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                return pid != 0 && (int)pid == SelfPid();
            }
            catch { return false; }
        }

        // The foreground window is our own bar right after the user submits a
        // request, and it is our agent cursor whenever nothing else took focus.
        // Neither describes the app being driven, so fall back to the topmost
        // visible window that belongs to another process.
        private static IntPtr TopWindowOfOtherProcess()
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    try
                    {
                        if (!IsWindowVisible(h)) return true;
                        if (IsOwnWindow(h)) return true;
                        if (WindowTitle(h).Length == 0) return true;
                        int ex = GetWindowLong(h, -20); // GWL_EXSTYLE
                        if ((ex & 0x00000080) != 0) return true; // WS_EX_TOOLWINDOW
                        if ((ex & 0x08000000) != 0) return true; // WS_EX_NOACTIVATE
                        RECT r;
                        if (!GetWindowRect(h, out r)) return true;
                        if (r.Right - r.Left < 40 || r.Bottom - r.Top < 40) return true;
                        found = h;
                        return false;
                    }
                    catch { return true; }
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static string Tidy(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\r' || c == '\n' || c == '\t' || c == ' ' || c == '\u00A0')
                {
                    if (sb.Length > 0) space = true;
                    continue;
                }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static string Short(string s, int n)
        {
            if (s == null) return "";
            s = Tidy(s);
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        private static string TypeName(ControlType ct)
        {
            if (ct == null) return "Element";
            string p = ct.ProgrammaticName;
            if (p == null || p.Length == 0) return "Element";
            int dot = p.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < p.Length) p = p.Substring(dot + 1);
            return p;
        }

        private static string WindowTitle(IntPtr hwnd)
        {
            try
            {
                StringBuilder sb = new StringBuilder(512);
                int n = GetWindowText(hwnd, sb, sb.Capacity);
                return n > 0 ? sb.ToString() : "";
            }
            catch { return ""; }
        }

        private static UiMatch MakeMatch(AutomationElement el, bool cached)
        {
            if (el == null) return null;
            string name;
            string kind;
            bool offscreen;
            System.Windows.Rect r;
            if (cached)
            {
                name = el.Cached.Name;
                offscreen = el.Cached.IsOffscreen;
                kind = TypeName(el.Cached.ControlType);
                r = el.Cached.BoundingRectangle;
            }
            else
            {
                name = el.Current.Name;
                offscreen = el.Current.IsOffscreen;
                kind = TypeName(el.Current.ControlType);
                r = el.Current.BoundingRectangle;
            }
            if (offscreen) return null;
            name = Tidy(name);
            if (name.Length == 0) return null;
            if (r.IsEmpty || double.IsNaN(r.X) || double.IsNaN(r.Width) ||
                double.IsInfinity(r.X) || double.IsInfinity(r.Width) || r.Width < 1 || r.Height < 1) return null;

            UiMatch m = new UiMatch();
            m.Element = el;
            m.Name = name;
            m.Type = kind;
            m.X = r.X;
            m.Y = r.Y;
            m.W = r.Width;
            m.H = r.Height;
            return m;
        }

        // Walk the foreground window's control view once, with a cache request so
        // every property read is one round trip in bulk rather than four per
        // element. Never throws: errors land in snapshot.Error.
        public static UiSnapshot Snapshot()
        {
            UiSnapshot s = new UiSnapshot();
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) { s.Error = "没有前台窗口"; return s; }
                if (IsOwnWindow(hwnd))
                {
                    IntPtr other = TopWindowOfOtherProcess();
                    if (other != IntPtr.Zero) hwnd = other;
                }
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) { s.Error = "前台窗口不可访问"; return s; }

                try { s.Window = Tidy(root.Current.Name); }
                catch { s.Window = WindowTitle(hwnd); }
                try
                {
                    s.Pid = root.Current.ProcessId;
                    if (s.Pid > 0) s.Process = Process.GetProcessById(s.Pid).ProcessName;
                }
                catch { }

                UiMatch rootMatch = null;
                try { rootMatch = MakeMatch(root, false); }
                catch { rootMatch = null; }
                if (rootMatch != null) s.Matches.Add(rootMatch);

                System.Windows.Automation.CacheRequest cr = new System.Windows.Automation.CacheRequest();
                cr.Add(AutomationElement.NameProperty);
                cr.Add(AutomationElement.ControlTypeProperty);
                cr.Add(AutomationElement.IsOffscreenProperty);
                cr.Add(AutomationElement.BoundingRectangleProperty);
                cr.TreeScope = TreeScope.Element;
                using (cr.Activate())
                {
                    Condition cond = new PropertyCondition(AutomationElement.IsControlElementProperty, true);
                    AutomationElementCollection all = root.FindAll(TreeScope.Descendants, cond);
                    if (all != null)
                    {
                        int limit = all.Count < MAX_DESCENDANTS ? all.Count : MAX_DESCENDANTS;
                        for (int i = 0; i < limit; i++)
                        {
                            UiMatch m = null;
                            try { m = MakeMatch(all[i], true); }
                            catch { m = null; }
                            if (m != null) s.Matches.Add(m);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                s.Error = Short(ex.Message, 140);
            }
            return s;
        }

        private static string Header(UiSnapshot s)
        {
            string w = Short(s.Window, 40);
            string p = Short(s.Process, 24);
            return "[UI] " + w + " (" + p + ", pid=" + s.Pid + ")  foreground — " + s.Matches.Count + " controls";
        }

        // The digest text appended to each user message: ≤40 lines, ≤1600 chars.
        public static string DigestText(UiSnapshot s)
        {
            if (s == null) return "[UI] (不可用: 没有数据)";
            if (s.Error != null && s.Error.Length > 0) return "[UI] (不可用: " + s.Error + ")";
            StringBuilder sb = new StringBuilder();
            try
            {
                sb.Append(Header(s));
                bool truncated = false;
                int lines = 0;
                for (int i = 0; i < s.Matches.Count; i++)
                {
                    UiMatch m = s.Matches[i];
                    string line = "  [" + m.Type + "] " + Short(m.Name, MAX_NAME_IN_LINE) +
                        " @ " + (int)Math.Round(m.X) + "," + (int)Math.Round(m.Y) + " " +
                        (int)Math.Round(m.W) + "x" + (int)Math.Round(m.H);
                    if (lines >= MAX_ELEMENT_LINES || sb.Length + line.Length + 1 + 16 > MAX_TOTAL_CHARS)
                    {
                        truncated = true;
                        break;
                    }
                    sb.Append('\n').Append(line);
                    lines++;
                }
                if (truncated)
                {
                    string tail = "\n  …（已截断）";
                    if (sb.Length + tail.Length <= MAX_TOTAL_CHARS) sb.Append(tail);
                }
                if (sb.Length > MAX_TOTAL_CHARS) sb.Length = MAX_TOTAL_CHARS;
            }
            catch (Exception ex)
            {
                return "[UI] (不可用: " + Short(ex.Message, 120) + ")";
            }
            return sb.ToString();
        }

        public static string DigestText()
        {
            return DigestText(Snapshot());
        }

        private static string NormalizeRole(string role)
        {
            string r = (role == null ? "" : role).Trim().ToLowerInvariant();
            if (r.StartsWith("controltype.")) r = r.Substring("controltype.".Length);
            switch (r)
            {
                case "btn": return "button";
                case "radio": return "radiobutton";
                case "check": return "checkbox";
                case "menu": return "menubar";
                case "item": return "listitem";
                case "link": return "hyperlink";
                case "textbox": return "edit";
                case "input": return "edit";
                case "tab": return "tabitem";
                case "window": return "window";
            }
            return r;
        }

        // Every match whose Name contains `text` (case-insensitive) and whose
        // ControlType matches `role` (empty role = any). Tree order preserved.
        public static List<UiMatch> Find(UiSnapshot s, string text, string role)
        {
            List<UiMatch> hits = new List<UiMatch>();
            if (s == null) return hits;
            string want = (text == null ? "" : text).Trim().ToLowerInvariant();
            string r = NormalizeRole(role);
            for (int i = 0; i < s.Matches.Count; i++)
            {
                UiMatch m = s.Matches[i];
                if (r.Length > 0 && m.Type.ToLowerInvariant() != r) continue;
                if (want.Length > 0 && m.Name.ToLowerInvariant().IndexOf(want, StringComparison.Ordinal) < 0) continue;
                hits.Add(m);
            }
            return hits;
        }

        private static int CommonRun(string a, string b)
        {
            int best = 0;
            int al = a.Length, bl = b.Length;
            for (int i = 0; i < al; i++)
            {
                for (int j = 0; j < bl; j++)
                {
                    int k = 0;
                    while (i + k < al && j + k < bl && a[i + k] == b[j + k]) k++;
                    if (k > best) best = k;
                }
            }
            return best;
        }

        // Closest-looking control names, for a readable "not found" error.
        public static string Candidates(UiSnapshot s, string text, string role, int max)
        {
            if (s == null) return "";
            string want = (text == null ? "" : text).Trim().ToLowerInvariant();
            string r = NormalizeRole(role);
            List<UiMatch> pool = new List<UiMatch>();
            for (int i = 0; i < s.Matches.Count; i++)
            {
                UiMatch m = s.Matches[i];
                if (r.Length > 0 && m.Type.ToLowerInvariant() != r) continue;
                pool.Add(m);
            }
            if (pool.Count == 0) return "";
            List<int> scores = new List<int>();
            for (int i = 0; i < pool.Count; i++)
                scores.Add(want.Length == 0 ? 0 : CommonRun(pool[i].Name.ToLowerInvariant(), want));
            List<int> order = new List<int>();
            for (int i = 0; i < pool.Count; i++) order.Add(i);
            order.Sort(delegate(int x, int y)
            {
                int c = scores[y].CompareTo(scores[x]);
                if (c != 0) return c;
                return x.CompareTo(y);
            });
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < order.Count && i < max; i++)
            {
                if (i > 0) sb.Append(" / ");
                UiMatch m = pool[order[i]];
                sb.Append('[').Append(m.Type).Append("] ").Append(Short(m.Name, 24));
            }
            return sb.ToString();
        }

        // ShowWindow(SW_RESTORE) + SetForegroundWindow on the first visible
        // top-level window whose title contains `title` (exact title wins).
        public static string WindowTitles(int max)
        {
            List<string> titles = new List<string>();
            try
            {
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    try
                    {
                        if (!IsWindowVisible(h)) return true;
                        string t = WindowTitle(h);
                        if (t == null) return true;
                        t = t.Trim();
                        if (t.Length == 0) return true;
                        if (!titles.Contains(t)) titles.Add(t);
                        if (titles.Count >= max) return false;
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            if (titles.Count == 0) return "（无）";
            return string.Join(" | ", titles.ToArray());
        }

        public static bool FocusWindow(string title)
        {
            string want = (title == null ? "" : title).Trim();
            if (want.Length == 0) return false;
            IntPtr exact = IntPtr.Zero;
            IntPtr contains = IntPtr.Zero;
            try
            {
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    try
                    {
                        if (!IsWindowVisible(h)) return true;
                        string t = WindowTitle(h);
                        if (t.Length == 0) return true;
                        if (string.Equals(t.Trim(), want, StringComparison.OrdinalIgnoreCase)) { exact = h; return false; }
                        if (contains == IntPtr.Zero && t.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) contains = h;
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { return false; }
            IntPtr target = exact != IntPtr.Zero ? exact : contains;
            if (target == IntPtr.Zero) return false;
            try
            {
                ShowWindow(target, 9);
                SetForegroundWindow(target);
                return true;
            }
            catch { return false; }
        }
    }

    // ---- SPEC6: the Agent card dropdown (model / action speed) --------------
    // 320 DIP wide, radius 18, dark glass; sits under the model capsule in its
    // own topmost window (the bar's Region does not cover it).
    internal sealed class AgentCardWindow : Form
    {
        public const int W_DIP = 320;
        private const int PAD_X_DIP = 12;
        private const int PAD_TOP_DIP = 12;
        private const int PAD_BOTTOM_DIP = 12;
        private const int HEAD_H_DIP = 26;
        private const int ROW_H_DIP = 28;
        private const int SECTION_GAP_DIP = 8;

        public static readonly string[] Models = new string[] {
            "deepseek-v4.1-flash", "gemini-4-argon", "gpt-6-luna", "claude-haiku-5-5", "grok-4.7" };
        public static readonly string[] Speeds = new string[] { "balanced", "deliberate", "fast" };

        private sealed class Row
        {
            public int Kind;   // 0 model, 1 speed, 2 custom, 3 section header
            public string Text;
            public RectangleF R;
        }

        private readonly float _s;
        private readonly float _zoom;
        private readonly string _model;
        private readonly string _speed;
        private readonly List<Row> _rows = new List<Row>();
        private Font _fontRow;
        private Font _fontHead;
        private float _bottom;
        private float _sepY;
        private int _hover = -1;
        private bool _wasActive;

        public event Action<string> ModelChosen;
        public event Action<string> SpeedChosen;
        public event Action CustomChosen;

        public AgentCardWindow(string model, string speed, float dpiScale, float zoom)
        {
            _s = dpiScale < 0.3f ? 1f : dpiScale;
            _zoom = zoom < 0.3f ? 1f : zoom;
            _model = model == null ? "" : model.Trim();
            _speed = speed == null ? "" : speed.Trim();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(0x27, 0x27, 0x27);
            KeyPreview = true;
            Text = "DeepDive Agent";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _fontRow = CardFont(13f * _zoom, false);
            _fontHead = CardFont(12f * _zoom, true);
            BuildRows();
            Size = new Size(Px(W_DIP), (int)Math.Ceiling(_bottom));
            try
            {
                using (GraphicsPath p = Gfx.RoundRect(new RectangleF(0, 0, Width, Height), Px(18f)))
                    Region = new Region(p);
            }
            catch { }
        }

        private int Px(float dip)
        {
            return (int)Math.Round(dip * _s);
        }

        private static Font CardFont(float pt, bool bold)
        {
            try
            {
                FontFamily ff = new FontFamily("Microsoft YaHei UI");
                return new Font(ff, pt, bold ? FontStyle.Bold : FontStyle.Regular);
            }
            catch { }
            try { return new Font("Segoe UI", pt, bold ? FontStyle.Bold : FontStyle.Regular); }
            catch { }
            return new Font(FontFamily.GenericSansSerif, pt, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        private void BuildRows()
        {
            float x = Px(PAD_X_DIP);
            float w = Px(W_DIP) - 2f * x;
            float y = Px(PAD_TOP_DIP);

            _rows.Add(Header("模型", x, y, w));
            y += Px(HEAD_H_DIP);
            for (int i = 0; i < Models.Length; i++)
            {
                _rows.Add(Item(0, Models[i], x, y, w));
                y += Px(ROW_H_DIP);
            }
            y += Px(SECTION_GAP_DIP);

            _rows.Add(Header("动作速度", x, y, w));
            y += Px(HEAD_H_DIP);
            for (int i = 0; i < Speeds.Length; i++)
            {
                _rows.Add(Item(1, Speeds[i], x, y, w));
                y += Px(ROW_H_DIP);
            }
            y += Px(SECTION_GAP_DIP);

            _sepY = y;
            y += 1f + Px(6f);
            _rows.Add(Item(2, "自定义指令…", x, y, w));
            y += Px(ROW_H_DIP);
            y += Px(PAD_BOTTOM_DIP);
            _bottom = y;
        }

        private static Row Header(string text, float x, float y, float w)
        {
            Row r = new Row();
            r.Kind = 3;
            r.Text = text;
            r.R = new RectangleF(x, y, w, 1f);
            return r;
        }

        private Row Item(int kind, string text, float x, float y, float w)
        {
            Row r = new Row();
            r.Kind = kind;
            r.Text = text;
            r.R = new RectangleF(x, y, w, Px(ROW_H_DIP));
            return r;
        }

        public void ShowCard(Point screenTopLeft)
        {
            try
            {
                Rectangle wa = Screen.FromPoint(screenTopLeft).WorkingArea;
                int x = screenTopLeft.X, y = screenTopLeft.Y;
                if (x + Width > wa.Right - 8) x = wa.Right - Width - 8;
                if (x < wa.Left + 8) x = wa.Left + 8;
                if (y + Height > wa.Bottom - 8) y = wa.Bottom - Height - 8;
                if (y < wa.Top + 8) y = wa.Top + 8;
                Location = new Point(x, y);
                Show();
                Activate();
            }
            catch (Exception ex) { Diag.Log("card-show", ex); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            using (GraphicsPath p = Gfx.RoundRect(new RectangleF(0, 0, Width, Height), Px(18f)))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x28, 0x28, 0x28))) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }
            using (Pen pen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f))
                g.DrawLine(pen, Px(PAD_X_DIP), _sepY, Width - Px(PAD_X_DIP), _sepY);

            for (int i = 0; i < _rows.Count; i++)
            {
                Row r = _rows[i];
                if (r.Kind == 3)
                {
                    DrawText(g, r.Text, _fontHead, Color.FromArgb(0x8C, 0x8C, 0x8C),
                        new RectangleF(r.R.X, r.R.Y, r.R.Width, Px(HEAD_H_DIP)));
                    continue;
                }
                if (i == _hover)
                {
                    RectangleF hr = new RectangleF(r.R.X - Px(4f), r.R.Y, r.R.Width + Px(8f), r.R.Height);
                    using (GraphicsPath hp = Gfx.RoundRect(hr, Px(9f)))
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(41, 255, 255, 255)))
                        g.FillPath(hb, hp);
                }
                bool active = (r.Kind == 0 && r.Text == _model) ||
                              (r.Kind == 1 && r.Text == _speed);
                float indent = r.Kind == 2 ? 0f : Px(20f);
                if (active)
                {
                    DrawText(g, "\u2713", _fontRow, Color.FromArgb(0xF2, 255, 255, 255),
                        new RectangleF(r.R.X, r.R.Y, Px(20f), r.R.Height));
                }
                DrawText(g, r.Text, _fontRow,
                    active ? Color.White : Color.FromArgb(0xDD, 0xDD, 0xDD),
                    new RectangleF(r.R.X + indent, r.R.Y, r.R.Width - indent, r.R.Height));
            }
        }

        private void DrawText(Graphics g, string text, Font f, Color c, RectangleF r)
        {
            if (text == null || f == null) return;
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Alignment = StringAlignment.Near;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(text, f, b, r, sf);
            }
        }

        private int Hit(Point p)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Kind == 3) continue;
                if (_rows[i].R.Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = Hit(e.Location);
            if (idx != _hover)
            {
                _hover = idx;
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = Hit(e.Location);
            if (idx < 0) return;
            Row r = _rows[idx];
            if (r.Kind == 0) { Action<string> h = ModelChosen; if (h != null) h(r.Text); }
            else if (r.Kind == 1) { Action<string> h2 = SpeedChosen; if (h2 != null) h2(r.Text); }
            else if (r.Kind == 2) { Action h3 = CustomChosen; if (h3 != null) h3(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Escape)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnActivated(EventArgs e)
        {
            _wasActive = true;
            base.OnActivated(e);
        }

        // Click anywhere outside the card activates someone else and closes it.
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_wasActive)
            {
                try { Close(); } catch { }
            }
        }
    }

    // ---- SPEC6: the tray icon ----------------------------------------------
    internal static class TrayIcon
    {
        private static NotifyIcon _notify;
        private static ContextMenuStrip _menu;
        private static Icon _icon;

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static void Install(OverlayForm form)
        {
            try
            {
                if (_notify != null) return;
                Icon ico = MakeIcon();
                ContextMenuStrip menu = new ContextMenuStrip();
                menu.Items.Add("DeepDive 唤醒 (" + form.HotkeyLabel + ")", null,
                    delegate(object s, EventArgs e) { try { form.ShowBar(); } catch { } });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("退出", null,
                    delegate(object s, EventArgs e) { try { form.ExitApp(); } catch { } });

                NotifyIcon ni = new NotifyIcon();
                ni.Icon = ico;
                ni.Text = "DeepDive";
                ni.ContextMenuStrip = menu;
                ni.MouseClick += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Left) { try { form.ShowBar(); } catch { } }
                };
                ni.DoubleClick += delegate(object s, EventArgs e)
                {
                    try { form.ShowBar(); } catch { }
                };
                ni.Visible = true;
                _icon = ico;
                _menu = menu;
                _notify = ni;
            }
            catch (Exception ex) { Diag.Log("tray", ex); }
        }

        public static void Uninstall()
        {
            try { if (_notify != null) { _notify.Visible = false; _notify.Dispose(); } } catch { }
            _notify = null;
            try { if (_menu != null) _menu.Dispose(); } catch { }
            _menu = null;
            try { if (_icon != null) _icon.Dispose(); } catch { }
            _icon = null;
        }

        // 16x16 blue drop with a white dot, drawn with GDI+.
        private static Icon MakeIcon()
        {
            using (Bitmap bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Color c = Tint.Active.Value;
                    using (SolidBrush b = new SolidBrush(c))
                    {
                        g.FillEllipse(b, 4f, 7f, 8f, 8f);
                        g.FillPolygon(b, new PointF[] {
                            new PointF(8f, 1.5f), new PointF(4.6f, 8f), new PointF(11.4f, 8f) });
                    }
                    using (SolidBrush w = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                        g.FillEllipse(w, 6.5f, 9.5f, 3f, 3f);
                }
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone();
                }
                finally { DestroyIcon(h); }
            }
        }
    }

    // ---- entry point ------------------------------------------------------
    internal static class Program
    {
        public const string VERSION = "0.7.0";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);
        [DllImport("kernel32.dll")]
        private static extern uint GetFileType(IntPtr hFile);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        // A winexe has no console of its own. When the parent redirected our
        // stdout (pipe / file) that handle is already usable; otherwise borrow
        // the parent's console so CLI flags can print into the terminal.
        private static bool EnsureOutputStream()
        {
            try
            {
                IntPtr h = GetStdHandle(-11);
                if (h == IntPtr.Zero || h == new IntPtr(-1)) return AttachConsoleSafely();
                uint t = GetFileType(h);
                // FILE_TYPE_DISK 1, FILE_TYPE_CHAR 2, FILE_TYPE_PIPE 3
                if (t == 1 || t == 2 || t == 3) return true;
            }
            catch { }
            return AttachConsoleSafely();
        }

        private static bool AttachConsoleSafely()
        {
            try { return AttachConsole(-1); }
            catch { return false; }
        }

        // stdout is UTF-8 on every path: when the handle is redirected there is
        // no console code page to switch (Console.OutputEncoding throws), so the
        // bytes are written through a UTF-8 writer directly.
        private static TextWriter _stdout;

        private static void WriteOut(string line)
        {
            try
            {
                if (_stdout == null)
                    _stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                _stdout.Write(line);
                _stdout.Write('\n');
                _stdout.Flush();
            }
            catch { }
        }

        private static string Next(string[] args, ref int i)
        {
            if (i + 1 >= args.Length) return "";
            i++;
            return args[i] == null ? "" : args[i];
        }

        private static int ClampInt(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private static bool EnvFlag(string name)
        {
            try
            {
                string v = Environment.GetEnvironmentVariable(name);
                if (v == null) return false;
                v = v.Trim().ToLowerInvariant();
                return v.Length > 0 && v != "0" && v != "false" && v != "no" && v != "off";
            }
            catch { return false; }
        }

        private static Options ParseArgs(string[] args)
        {
            Options o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] == null ? "" : args[i];
                string val = null;
                int eq = a.IndexOf('=');
                if (a.Length > 2 && a[0] == '-' && a[1] == '-' && eq > 2)
                {
                    val = a.Substring(eq + 1);
                    a = a.Substring(0, eq);
                }
                if (a == "--model") o.Model = val != null ? val : Next(args, ref i);
                else if (a == "--base-url") o.BaseUrl = val != null ? val : Next(args, ref i);
                else if (a == "--hotkey") o.Hotkey = val != null ? val : Next(args, ref i);
                else if (a == "--max-width")
                {
                    string s = val != null ? val : Next(args, ref i);
                    int w;
                    if (int.TryParse(s, out w) && w > 0) o.MaxWidth = ClampInt(w, 64, 4096);
                }
                else if (a == "--print-config") o.PrintConfigPath = val != null ? val : Next(args, ref i);
                else if (a == "--uia-dump") o.UiaDumpPath = val != null ? val : Next(args, ref i);
                else if (a == "--act") o.ActPath = val != null ? val : Next(args, ref i);
                else if (a == "--smoke") o.Smoke = true;
                else if (a == "--voice") o.Voice = true;
                else if (a == "--show") o.Show = val != null ? val : Next(args, ref i);
                else if (a == "--show-ms")
                {
                    string s = val != null ? val : Next(args, ref i);
                    int ms;
                    if (int.TryParse(s, out ms) && ms > 0) o.ShowMs = ClampInt(ms, 200, 600000);
                }
                else if (a == "--version") o.Version = true;
            }
            return o;
        }

        // --act <file.json>: run an action array through the exact same
        // ExecuteAction path, identity-mapped onto the whole virtual screen
        // (screen pixels in, screen pixels out), printing ok:/fail: per action.
        private static int RunActFile(string path, Config cfg)
        {
            string raw;
            string arg = path == null ? "" : path;
            // Accept either a path to a JSON file or the JSON array itself.
            if (arg.TrimStart().StartsWith("[", StringComparison.Ordinal))
            {
                raw = arg;
            }
            else
            {
                try { raw = File.ReadAllText(arg, Encoding.UTF8); }
                catch (Exception ex) { WriteOut("读取动作文件失败: " + ex.Message); return 1; }
            }
            if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
            List<object> list;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = int.MaxValue;
                js.RecursionLimit = 100;
                list = js.Deserialize<List<object>>(raw);
            }
            catch (Exception ex) { WriteOut("动作文件 JSON 解析失败: " + ex.Message); return 1; }
            if (list == null) { WriteOut("动作文件必须是 JSON 数组: [{...}, ...]"); return 1; }
            Rectangle rect = SystemInformation.VirtualScreen;
            int iw = rect.Width, ih = rect.Height;
            if (iw < 1 || ih < 1) { WriteOut("屏幕尺寸异常"); return 1; }
            OverlayForm runner = OverlayForm.CreateHeadless(cfg);
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> act = list[i] as Dictionary<string, object>;
                if (act == null)
                {
                    WriteOut("fail: [" + i + "] 不是动作对象");
                    continue;
                }
                try
                {
                    string r = runner.ExecuteAction(act, rect, iw, ih);
                    WriteOut("ok: " + r);
                }
                catch (Exception ex)
                {
                    WriteOut("fail: " + ex.Message);
                }
            }
            return 0;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // winexe: a console is only reachable through the parent process,
            // and only for the CLI-shaped invocations.
            EnsureOutputStream();
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            // .NET Framework 4.x can still negotiate TLS 1.0 by default; the model
            // endpoint only speaks TLS 1.2+. Spell it out.
            try
            {
                ServicePointManager.SecurityProtocol =
                    ServicePointManager.SecurityProtocol | SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            }
            catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }

            // Per-monitor-v2 awareness keeps screen coordinates, the StretchBlt
            // capture and SetCursorPos in the same physical-pixel space.
            bool a = false;
            try { a = SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { a = false; }
            if (!a) { try { SetProcessDPIAware(); } catch { } }

            Options opt = ParseArgs(args);
            Config cfg = ConfigResolver.Load(opt);

            if (opt.Version)
            {
                WriteOut("DeepDive Overlay " + VERSION);
                return 0;
            }

            if (opt.PrintConfigPath != null && opt.PrintConfigPath.Length > 0)
            {
                Dictionary<string, object> d = ConfigResolver.Describe(cfg);
                string json = new JavaScriptSerializer().Serialize(d);
                try
                {
                    File.WriteAllText(opt.PrintConfigPath, json + "\n", new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    WriteOut("写入失败: " + ex.Message);
                    return 1;
                }
                WriteOut(json);
                return 0;
            }

            if (opt.UiaDumpPath != null && opt.UiaDumpPath.Length > 0)
            {
                // Same digest code the agent loop uses, no screenshot, no model.
                UiSnapshot snap = UiAutomation.Snapshot();
                string digest = UiAutomation.DigestText(snap);
                List<string> lines = new List<string>();
                if (snap.Error == null || snap.Error.Length == 0)
                {
                    for (int i = 0; i < snap.Matches.Count; i++)
                    {
                        UiMatch m = snap.Matches[i];
                        lines.Add("[" + m.Type + "] " + m.Name + " @ " + (int)Math.Round(m.X) + "," +
                            (int)Math.Round(m.Y) + " " + (int)Math.Round(m.W) + "x" + (int)Math.Round(m.H));
                    }
                }
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["window"] = snap.Window;
                d["process"] = snap.Process;
                d["pid"] = snap.Pid;
                d["error"] = snap.Error;
                d["lines"] = lines;
                d["digest"] = digest;
                string json = new JavaScriptSerializer().Serialize(d);
                try
                {
                    File.WriteAllText(opt.UiaDumpPath, json + "\n", new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    WriteOut("写入失败: " + ex.Message);
                    return 1;
                }
                WriteOut(json);
                return 0;
            }

            if (opt.ActPath != null && opt.ActPath.Length > 0)
                return RunActFile(opt.ActPath, cfg);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                // Never let the modal ".NET Framework" crash dialog pop over the
                // user's work: log and keep the bar alive.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs te)
                {
                    Diag.Log("ui-thread", te.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ue)
                {
                    Diag.Log("unhandled", ue.ExceptionObject as Exception);
                };
            }
            catch { }
            OverlayForm form = new OverlayForm(cfg, opt.Smoke);
            // Force handle creation so the global hotkey is live while the bar
            // is still hidden (the hotkey is the only way to bring it up).
            IntPtr handle = form.Handle;
            if (handle == IntPtr.Zero) return 2;
            if (opt.Show != null && opt.Show.Length > 0)
            {
                // --show <state> [--show-ms <n>]: one visual state, no model call,
                // exits when the timer fires.
                form.StartShow(opt.Show, opt.ShowMs > 0 ? opt.ShowMs : 2500);
                Application.Run(new ApplicationContext(form));
                return 0;
            }
            TrayIcon.Install(form);
            bool testTranscript = EnvFlag("DEEPDIVE_TEST_TRANSCRIPT");
            if (opt.Voice)
            {
                // --voice: show the bar straight into the listening state.
                form.ShowBar();
                form.EnterListening();
            }
            else if (opt.Smoke || testTranscript) form.ShowBar();
            else form.HideAtStartup();
            if (testTranscript) form.SeedTestTranscript();
            Application.Run(new ApplicationContext(form));
            return 0;
        }
    }
}
