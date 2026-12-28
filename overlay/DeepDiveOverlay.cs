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
//       /r:System.Windows.Forms.dll /r:System.Drawing.dll
//       /r:System.Web.Extensions.dll /r:System.Speech.dll
//       /out:bin\DeepDiveOverlay.exe DeepDiveOverlay.cs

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
        public bool Smoke;
        public bool Version;
    }

    // ---- resolved configuration -------------------------------------------
    internal sealed class Config
    {
        public string Model = "deepseek-v4.1-flash";
        public string BaseUrl = "";
        public string ApiKey = "";
        public string Session = "";
        public string Hotkey = "ctrl+space";
        public int MaxWidth = 1280;
        public string ModelSource = "default";
        public string BaseUrlSource = "none";
        public string ApiKeySource = "none";
        public string SessionSource = "none";
        public string HotkeySource = "default";
        public string WidthSource = "default";
        public string DshHome = "";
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

        private static readonly Color ColBg = Color.FromArgb(0x0E, 0x13, 0x1A);
        private static readonly Color ColField = Color.FromArgb(0x18, 0x21, 0x2C);
        private static readonly Color ColBorder = Color.FromArgb(0x2A, 0x39, 0x4A);
        private static readonly Color ColFocus = Color.FromArgb(0x4C, 0x8D, 0xFF);
        private static readonly Color ColText = Color.FromArgb(0xE6, 0xED, 0xF3);
        private static readonly Color ColMuted = Color.FromArgb(0x7E, 0x8B, 0x99);
        private static readonly Color ColHint = Color.FromArgb(0x55, 0x62, 0x70);
        private static readonly Color ColButton = Color.FromArgb(0x1A, 0x24, 0x31);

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
  {""type"":""wait"",""ms"":500}
一次可以给 0~8 个动作。用 done:true 表示任务完成（最后一轮 actions 可为空）。
看不见的、拿不准的就再看一次：actions 为空、done:false 就会继续下一步。";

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
        private Panel _dot;
        private Panel _field;
        private TextBox _input;
        private Label _hint;
        private Label _status;
        private Button _stopBtn;
        private Button _micBtn;
        private System.Windows.Forms.Timer _pollTimer;
        private System.Windows.Forms.Timer _blinkTimer;
        private System.Windows.Forms.Timer _smokeTimer;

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
        private bool _focused;

        public OverlayForm(Config cfg, bool smoke)
        {
            _cfg = cfg;
            _smoke = smoke;
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = ColBg;
            ClientSize = new Size(560, 74);
            KeyPreview = true;
            Text = "DeepDive Overlay";
            Font = PickFont("Microsoft YaHei UI", 9f);
            BuildUi();
            ApplyRoundedRegions();
            PlaceTopCenter();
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

        // ---- layout -------------------------------------------------------
        private void BuildUi()
        {
            _dot = new Panel();
            _dot.Location = new Point(12, 19);
            _dot.Size = new Size(14, 14);
            _dot.BackColor = ColBg;
            _dot.TabStop = false;
            _dot.Paint += OnDotPaint;
            Controls.Add(_dot);

            _field = new Panel();
            _field.Location = new Point(34, 10);
            _field.Size = new Size(400, 30);
            _field.BackColor = ColField;
            _field.Paint += OnFieldPaint;
            Controls.Add(_field);

            _input = new TextBox();
            _input.BorderStyle = BorderStyle.None;
            _input.BackColor = ColField;
            _input.ForeColor = ColText;
            _input.Font = PickFont("Microsoft YaHei UI", 10f);
            _input.MaxLength = 2000;
            _input.Location = new Point(8, 5);
            _input.Width = 384;
            _input.TextChanged += OnInputTextChanged;
            _input.GotFocus += OnInputGotFocus;
            _input.LostFocus += OnInputLostFocus;
            _field.Controls.Add(_input);
            int iy = (30 - _input.Height) / 2;
            if (iy < 0) iy = 0;
            _input.Location = new Point(8, iy);

            _hint = new Label();
            _hint.AutoSize = false;
            _hint.Location = new Point(6, 0);
            _hint.Size = new Size(392, 30);
            _hint.TextAlign = ContentAlignment.MiddleLeft;
            _hint.BackColor = ColField;
            _hint.ForeColor = ColHint;
            _hint.Font = PickFont("Microsoft YaHei UI", 9f);
            _hint.Cursor = Cursors.IBeam;
            _hint.Text = "想让 DeepDive 做什么？  Enter 开始 · Esc Esc 停";
            _hint.Click += OnHintClick;
            _field.Controls.Add(_hint);
            _hint.BringToFront();

            _stopBtn = MakeButton("停止", new Point(442, 11), new Size(52, 28), PickFont("Microsoft YaHei UI", 9f));
            _stopBtn.Click += OnStopClick;
            Controls.Add(_stopBtn);

            _micBtn = MakeButton("🎙", new Point(500, 11), new Size(48, 28), PickFont("Segoe UI Emoji", 10f));
            _micBtn.Click += OnMicClick;
            Controls.Add(_micBtn);

            _status = new Label();
            _status.AutoSize = false;
            _status.Location = new Point(14, 48);
            _status.Size = new Size(532, 20);
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.BackColor = ColBg;
            _status.ForeColor = ColMuted;
            _status.Font = PickFont("Microsoft YaHei UI", 8.5f);
            _status.Text = "就绪 · " + DisplayHotkey(_cfg.Hotkey) + " 唤醒";
            Controls.Add(_status);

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
        }

        private Button MakeButton(string text, Point location, Size size, Font font)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = location;
            b.Size = size;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x27, 0x36, 0x48);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x33, 0x44, 0x59);
            b.BackColor = ColButton;
            b.ForeColor = ColText;
            b.Font = font;
            b.TabStop = false;
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void OnFieldPaint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, _field.Width - 1, _field.Height - 1);
            using (GraphicsPath path = RoundedPath(r, 13))
            using (Pen p = new Pen(_focused ? ColFocus : ColBorder, 1.4f))
            {
                e.Graphics.DrawPath(p, path);
            }
        }

        private static GraphicsPath RoundedPath(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private void ApplyRoundedRegions()
        {
            if (Width > 8 && Height > 8)
            {
                using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, Width, Height), 16))
                    Region = new Region(p);
            }
            if (_field != null && _field.Width > 4)
            {
                using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, _field.Width, _field.Height), 13))
                    _field.Region = new Region(p);
            }
            RoundButton(_stopBtn);
            RoundButton(_micBtn);
        }

        private static void RoundButton(Button b)
        {
            if (b == null || b.Width < 4) return;
            using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, b.Width, b.Height), 8))
                b.Region = new Region(p);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRoundedRegions();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        private void OnDotPaint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(DotColor()))
            {
                e.Graphics.FillEllipse(b, 0, 0, _dot.Width - 1, _dot.Height - 1);
            }
        }

        private Color DotColor()
        {
            switch (_phase)
            {
                case PHASE_WORKING:
                    return _blink ? Color.FromArgb(0x4F, 0xE3, 0x6A) : Color.FromArgb(0x1F, 0x7A, 0x3C);
                case PHASE_PAUSED:
                    return Color.FromArgb(0xD2, 0x99, 0x22);
                case PHASE_DONE:
                    return Color.FromArgb(0x3F, 0xB9, 0x50);
                case PHASE_ERROR:
                    return Color.FromArgb(0xF8, 0x51, 0x49);
                default:
                    return Color.FromArgb(0x5A, 0x66, 0x72);
            }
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
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                ToggleBar();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _stop = true;
            try { _pollTimer.Stop(); } catch { }
            try { _blinkTimer.Stop(); } catch { }
            StopVoiceHard();
            base.OnFormClosing(e);
        }

        private void RegisterHotkey()
        {
            int mods, vk;
            if (!ParseHotkey(_cfg.Hotkey, out mods, out vk))
            {
                SetStatus("热键无法解析: " + _cfg.Hotkey);
                return;
            }
            if (!RegisterHotKey(Handle, HOTKEY_ID, mods | MOD_NOREPEAT, vk))
            {
                // Registration can fail when another app owns the chord; the
                // bar still answers to Esc Esc / Ctrl+Alt+Q once it is up.
            }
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
            if (spec == null || spec.Trim().Length == 0) return "Ctrl+Space";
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
            if (outParts.Count == 0) return "Ctrl+Space";
            return string.Join("+", outParts.ToArray());
        }

        private void PlaceTopCenter()
        {
            Screen scr = Screen.FromPoint(CursorPos());
            Rectangle wa = scr.WorkingArea;
            int x = wa.X + (wa.Width - Width) / 2;
            int y = wa.Y + 12;
            Location = new Point(x, y);
        }

        public void ShowBar()
        {
            PlaceTopCenter();
            Show();
            TopMost = true;
            Activate();
            try { _input.Focus(); } catch { }
        }

        private void ToggleBar()
        {
            if (Visible) Hide();
            else ShowBar();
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
            if (_status != null && !_status.IsDisposed) _status.Text = text == null ? "" : text;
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
            if (_dot != null && !_dot.IsDisposed) _dot.Invalidate();
        }

        private void OnBlinkTick(object sender, EventArgs e)
        {
            if (_phase == PHASE_WORKING)
            {
                _blink = !_blink;
                if (_dot != null && !_dot.IsDisposed) _dot.Invalidate();
            }
            else if (_blink)
            {
                _blink = false;
                if (_dot != null && !_dot.IsDisposed) _dot.Invalidate();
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
            _focused = true;
            if (_hint != null) _hint.Visible = false;
            if (_field != null) _field.Invalidate();
        }

        private void OnInputLostFocus(object sender, EventArgs e)
        {
            _focused = false;
            if (_hint != null && _input != null) _hint.Visible = _input.Text.Length == 0;
            if (_field != null) _field.Invalidate();
        }

        private void OnInputTextChanged(object sender, EventArgs e)
        {
            if (_hint != null && _input != null)
                _hint.Visible = _input.Text.Length == 0 && !_input.Focused;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Enter)
            {
                Submit();
                return true;
            }
            if (k == Keys.Escape)
            {
                int now = Environment.TickCount;
                if (_lastEscTick != 0 && unchecked(now - _lastEscTick) <= 800)
                {
                    _lastEscTick = 0;
                    StopTask();
                }
                else
                {
                    _lastEscTick = now;
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnStopClick(object sender, EventArgs e)
        {
            StopTask();
        }

        private void OnMicClick(object sender, EventArgs e)
        {
            ToggleVoice();
        }

        private void Submit()
        {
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

        // ---- voice (best effort) ------------------------------------------
        private void ToggleVoice()
        {
            if (_voiceOn)
            {
                StopVoice();
                SetStatus("已停止语音");
                return;
            }
            if (!TryStartVoice())
            {
                SetStatus("本机没有可用的语音识别");
            }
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
                    _recognizer = eng;
                }
                _recognizer.RecognizeAsync(RecognizeMode.Multiple);
                _voiceOn = true;
                if (_micBtn != null) _micBtn.BackColor = Color.FromArgb(0x1F, 0x3A, 0x2A);
                SetStatus("正在听… 说完自动提交");
                return true;
            }
            catch
            {
                try { if (_recognizer != null) _recognizer.Dispose(); } catch { }
                _recognizer = null;
                _voiceOn = false;
                if (_micBtn != null) _micBtn.BackColor = ColButton;
                return false;
            }
        }

        private void StopVoice()
        {
            _voiceOn = false;
            if (_micBtn != null) _micBtn.BackColor = ColButton;
            try { if (_recognizer != null) _recognizer.RecognizeAsyncStop(); } catch { }
        }

        private void StopVoiceHard()
        {
            _voiceOn = false;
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

        private void VoiceResult(string text)
        {
            if (IsDisposed) return;
            StopVoice();
            _input.Text = text;
            _input.SelectionStart = _input.Text.Length;
            Submit();
        }

        // ---- the agent loop ------------------------------------------------
        private void AgentLoop(string task)
        {
            List<object> messages = new List<object>();
            string note = null;
            int step = 0;
            int endPhase = PHASE_IDLE;
            try
            {
                Point start = CursorPos();
                _agentX = start.X;
                _agentY = start.Y;
                messages.Add(TextMessage("system", SystemPrompt));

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
                    lock (_queue)
                    {
                        while (_queue.Count > 0) h.Append("\n用户补充: ").Append(_queue.Dequeue());
                    }
                    if (note != null)
                    {
                        h.Append('\n').Append(note);
                        note = null;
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

                    string last = "";
                    int count = 0;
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
                            last = ExecuteAction(act, rect, iw, ih);
                            SetStatus(StatusLine(thought, step, last));
                        }
                    }
                    if (_stop) break;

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
                _busy = false;
                SetPhase(_stop ? PHASE_IDLE : endPhase);
            }
        }

        private static string StatusLine(string thought, int step, string lastAction)
        {
            string s = "思考: " + Trunc(thought, 110) + " · 第 " + step + " 步";
            if (lastAction != null && lastAction.Length > 0) s += " · " + lastAction;
            return s;
        }

        // Pause while the *user* is moving the mouse: the cursor left the spot
        // where we last put it, so wait until it has been still for 700 ms.
        private bool CheckPause()
        {
            Point p = CursorPos();
            if (Math.Abs(p.X - _agentX) <= 4 && Math.Abs(p.Y - _agentY) <= 4) return false;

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
            _agentX = lx;
            _agentY = ly;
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

        private void MoveTo(int x, int y)
        {
            if (!SetCursorPos(x, y))
                throw new Exception("SetCursorPos 失败 (Win32 " + Marshal.GetLastWin32Error() + ")");
            _agentX = x;
            _agentY = y;
        }

        private void ClickAt(int x, int y, string button, int count)
        {
            uint down, up;
            ButtonFlags(button, out down, out up);
            MoveTo(x, y);
            Thread.Sleep(15);
            for (int i = 0; i < count; i++)
            {
                SendMouse(down, 0);
                Thread.Sleep(8);
                SendMouse(up, 0);
                Thread.Sleep(8);
            }
        }

        private void DragTo(Point from, Point to, int durationMs)
        {
            MoveTo(from.X, from.Y);
            Thread.Sleep(30);
            SendMouse(MOUSEEVENTF_LEFTDOWN, 0);
            Thread.Sleep(30);
            int steps = Math.Max(2, durationMs / 16);
            for (int i = 1; i <= steps; i++)
            {
                if (_stop) break;
                int x = from.X + (int)Math.Round((to.X - from.X) * (double)i / steps);
                int y = from.Y + (int)Math.Round((to.Y - from.Y) * (double)i / steps);
                SetCursorPos(x, y);
                _agentX = x;
                _agentY = y;
                Thread.Sleep(Math.Max(1, durationMs / steps));
            }
            Thread.Sleep(30);
            SendMouse(MOUSEEVENTF_LEFTUP, 0);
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
                    Thread.Sleep(2);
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
            Thread.Sleep(20);
            FlushInputs(up);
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
        private string ExecuteAction(Dictionary<string, object> act, Rectangle rect, int iw, int ih)
        {
            string type = Str(act, "type").ToLowerInvariant();
            switch (type)
            {
                case "move":
                    {
                        int x = MapX(ReqInt(act, "x"), rect, iw);
                        int y = MapY(ReqInt(act, "y"), rect, ih);
                        MoveTo(x, y);
                        return "move " + x + "," + y;
                    }
                case "click":
                    {
                        int x = MapX(ReqInt(act, "x"), rect, iw);
                        int y = MapY(ReqInt(act, "y"), rect, ih);
                        string button = Str(act, "button");
                        if (button.Length == 0) button = "left";
                        int count = Clamp(IntOf(act, "count", 1), 1, 5);
                        ClickAt(x, y, button, count);
                        return "click " + x + "," + y + " ×" + count;
                    }
                case "drag":
                    {
                        Point from = MapPoint(act, "from", rect, iw, ih);
                        Point to = MapPoint(act, "to", rect, iw, ih);
                        int dur = Clamp(IntOf(act, "duration_ms", 300), 20, 5000);
                        DragTo(from, to, dur);
                        return "drag " + from.X + "," + from.Y + " → " + to.X + "," + to.Y;
                    }
                case "scroll":
                    {
                        if (act.ContainsKey("x") && act.ContainsKey("y"))
                            MoveTo(MapX(ReqInt(act, "x"), rect, iw), MapY(ReqInt(act, "y"), rect, ih));
                        int dy = IntOf(act, "dy", 0);
                        int dx = IntOf(act, "dx", 0);
                        ScrollBy(dx, dy);
                        return "scroll dy=" + dy + " dx=" + dx;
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
                case "wait":
                    {
                        int ms = Clamp(IntOf(act, "ms", 100), 0, 15000);
                        SleepInterruptible(ms);
                        return "wait " + ms + "ms";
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

    // ---- entry point ------------------------------------------------------
    internal static class Program
    {
        public const string VERSION = "0.1.0";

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

        private static void WriteOut(string line)
        {
            try
            {
                Console.Out.Write(line);
                Console.Out.Write("\n");
                Console.Out.Flush();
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
                else if (a == "--smoke") o.Smoke = true;
                else if (a == "--version") o.Version = true;
            }
            return o;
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

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            OverlayForm form = new OverlayForm(cfg, opt.Smoke);
            // Force handle creation so the global hotkey is live while the bar
            // is still hidden (the hotkey is the only way to bring it up).
            IntPtr handle = form.Handle;
            if (handle == IntPtr.Zero) return 2;
            if (opt.Smoke) form.ShowBar();
            Application.Run(new ApplicationContext(form));
            return 0;
        }
    }
}
