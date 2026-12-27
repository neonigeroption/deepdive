// DeepDiveHost — the native half of DeepDive (DSH's Skydive).
//
// One resident Windows process that speaks newline-delimited JSON on stdio:
//   {"id":1,"cmd":"look","args":{...}}  ->  {"id":1,"ok":true,"result":{...}}
// It screenshots the desktop (GDI BitBlt), drives mouse and keyboard
// (SendInput), waits for pixels to change, and refuses to touch the machine
// unless it was explicitly armed.
//
// Deliberately written from scratch: no Skydive protocol, no Skydive code.
// It uses only the .NET Framework 4.x class library that ships with Windows,
// so `csc.exe` can build it into a single ~40 KB executable with no SDK.
//
// Build:  csc /target:exe /optimize+ /out:bin\DeepDiveHost.exe
//             /r:System.Windows.Forms.dll /r:System.Drawing.dll
//             /r:System.Web.Extensions.dll DeepDiveHost.cs

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DeepDive
{
    internal sealed class DeepDiveException : Exception
    {
        public readonly string Kind;
        public DeepDiveException(string message, string kind) : base(message) { Kind = kind; }
    }

    internal static class Host
    {
        // ---- Win32 ---------------------------------------------------------
        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x01000;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        // GDI: capture AND scale in one StretchBlt (much cheaper than a full-size
        // CopyFromScreen followed by a GDI+ bicubic resize).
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
        private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, out POINT pt);
        private const int HALFTONE = 4;
        private const uint SRCCOPY = 0x00CC0020;

        // Low-level keyboard hook: the panic chord must never depend on catching a
        // 20 ms key-down window with a 50 ms polling loop (a real press is short too).
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const uint QS_ALLINPUT = 0x04FF;
        private const uint PM_REMOVE = 0x0001;

        private delegate IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, KeyboardHookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")]
        private static extern uint MsgWaitForMultipleObjects(uint nCount, IntPtr[] pHandles, bool bWaitAll, uint dwMilliseconds, uint dwWakeMask);

        private static KeyboardHookProc _hookProc; // keep the delegate alive while the hook is installed

        // ---- state ---------------------------------------------------------
        private static readonly JavaScriptSerializer Json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
        private static readonly object OutLock = new object();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private static volatile bool _armed;
        private static double _armUntilMs;
        private static double _armTtlMs = 120000;
        private static int _lookSeq;

        // "Unchanged" is judged on a tiny impression, not on an exact hash: two grabs
        // of an idle screen are never byte-identical (caret blink, sub-pixel noise,
        // DWM rounding), so an exact hash reports "changed" forever.
        private static byte[] _lastImpression;
        private const int IMP_W = 32;
        private const int IMP_H = 20;
        private const int IMP_PIXEL_DELTA = 36;        // |dR|+|dG|+|dB| that counts as a real change
        private const double IMP_UNCHANGED_PERCENT = 0.5; // 3 of 640 impression px may drift

        private const string HOTKEY_NAME = "ctrl+alt+q";
        private const string VERSION = "0.1.0";

        // ---- helpers -------------------------------------------------------
        private static Dictionary<string, object> D(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        private static Dictionary<string, object> Err(string message, string kind)
        {
            return D("message", message, "kind", kind);
        }

        private static void WriteLine(string line)
        {
            lock (OutLock)
            {
                Console.Out.Write(line);
                Console.Out.Write("\n");
                Console.Out.Flush();
            }
        }

        private static void EmitEvent(string name, string reason)
        {
            WriteLine(Json.Serialize(D("event", name, "reason", reason, "hotkey", HOTKEY_NAME)));
        }

        private static int ToInt(object o, int fallback)
        {
            if (o == null) return fallback;
            try
            {
                if (o is string) return int.Parse((string)o);
                return Convert.ToInt32(o);
            }
            catch { return fallback; }
        }

        private static double ToDouble(object o, double fallback)
        {
            if (o == null) return fallback;
            try { return Convert.ToDouble(o); }
            catch { return fallback; }
        }

        private static bool ToBool(object o, bool fallback)
        {
            if (o == null) return fallback;
            try
            {
                if (o is bool) return (bool)o;
                if (o is string) return bool.Parse((string)o);
                return Convert.ToBoolean(o);
            }
            catch { return fallback; }
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return fallback;
            return ToInt(v, fallback);
        }

        private static double GetDouble(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return fallback;
            return ToDouble(v, fallback);
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return fallback;
            return ToBool(v, fallback);
        }

        private static string GetString(Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            return Convert.ToString(v);
        }

        private static int RequireInt(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null)
                throw new DeepDiveException("missing required field: " + key, "bad_args");
            try { return Convert.ToInt32(v); }
            catch { throw new DeepDiveException(key + " must be an integer", "bad_args"); }
        }

        private static List<object> GetList(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            object[] arr = v as object[];
            if (arr != null) return new List<object>(arr);
            ArrayList al = v as ArrayList;
            if (al != null)
            {
                var list = new List<object>();
                foreach (object o in al) list.Add(o);
                return list;
            }
            return null;
        }

        private static List<string> GetStringList(Dictionary<string, object> d, string key)
        {
            List<object> raw = GetList(d, key);
            if (raw == null) return null;
            var outList = new List<string>();
            foreach (object o in raw) outList.Add(Convert.ToString(o));
            return outList;
        }

        private static POINT GetPoint(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null)
                throw new DeepDiveException("missing required field: " + key, "bad_args");
            Dictionary<string, object> dd = v as Dictionary<string, object>;
            if (dd != null)
            {
                return new POINT { X = RequireInt(dd, "x"), Y = RequireInt(dd, "y") };
            }
            List<object> list = GetList(d, key);
            if (list != null && list.Count == 2)
            {
                return new POINT { X = ToInt(list[0], 0), Y = ToInt(list[1], 0) };
            }
            throw new DeepDiveException(key + " must be {x,y} or [x,y]", "bad_args");
        }

        // ---- arm state -----------------------------------------------------
        private static bool IsArmed()
        {
            if (!_armed) return false;
            if (Clock.ElapsedMilliseconds > _armUntilMs) { _armed = false; return false; }
            return true;
        }

        private static void TouchArm()
        {
            if (_armed) _armUntilMs = Clock.ElapsedMilliseconds + _armTtlMs;
        }

        private static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        // Disarm once and tell the client. Every stop path (hotkey, TTL) goes through here.
        private static void Disarm(string reason)
        {
            if (!_armed) return;
            _armed = false;
            EmitEvent("disarmed", reason);
        }

        // Called for every keystroke on the machine: keep it tiny and never throw.
        private static IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && _armed)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                            lParam, typeof(KBDLLHOOKSTRUCT));
                        if (k.vkCode == 0x51 && IsDown(0x11) && IsDown(0x12)) Disarm("hotkey");
                    }
                }
            }
            catch { /* a throwing hook callback would be fatal */ }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        private static void PanicLoop()
        {
            // Preferred path: an event-driven low-level hook sees the chord even when it
            // is held for a few milliseconds. Fall back to polling if the hook cannot
            // be installed (the hook API can be restricted by policy/EDR).
            IntPtr hook = IntPtr.Zero;
            try
            {
                _hookProc = OnKeyboardHook;
                hook = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
            }
            catch { hook = IntPtr.Zero; }
            if (hook == IntPtr.Zero) _hookProc = null;

            while (true)
            {
                try
                {
                    if (hook != IntPtr.Zero)
                    {
                        // Pump the hook's messages. The wait is capped so the TTL check
                        // still runs a few times per second.
                        MsgWaitForMultipleObjects(0, null, false, 50, QS_ALLINPUT);
                        MSG msg;
                        while (PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                        {
                            TranslateMessage(ref msg);
                            DispatchMessage(ref msg);
                        }
                    }
                    else
                    {
                        Thread.Sleep(50);
                        if (_armed && IsDown(0x11) && IsDown(0x12) && IsDown(0x51)) Disarm("hotkey");
                    }
                    if (_armed && Clock.ElapsedMilliseconds > _armUntilMs) Disarm("ttl");
                }
                catch { /* the panic loop must never die */ }
            }
        }

        // ---- capture -------------------------------------------------------
        // Capture the screen rectangle straight into a width×height bitmap with a
        // single StretchBlt: capture and downscale cost one GDI call, no
        // full-resolution intermediate, no GDI+ bicubic pass.
        private static Bitmap CaptureScaled(Rectangle rect, int width, int height)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                throw new DeepDiveException("GetDC failed — is the interactive desktop unlocked?", "capture_failed");
            IntPtr memDc = IntPtr.Zero, hbmp = IntPtr.Zero, prev = IntPtr.Zero;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                hbmp = CreateCompatibleBitmap(screenDc, width, height);
                if (memDc == IntPtr.Zero || hbmp == IntPtr.Zero)
                    throw new DeepDiveException("CreateCompatibleBitmap failed", "capture_failed");
                prev = SelectObject(memDc, hbmp);
                SetStretchBltMode(memDc, HALFTONE);
                POINT org;
                SetBrushOrgEx(memDc, 0, 0, out org);
                bool ok = StretchBlt(memDc, 0, 0, width, height, screenDc,
                    rect.X, rect.Y, rect.Width, rect.Height, SRCCOPY);
                SelectObject(memDc, prev);
                prev = IntPtr.Zero;
                if (!ok)
                    throw new DeepDiveException("StretchBlt failed (Win32 " + Marshal.GetLastWin32Error() +
                        ") — is the interactive desktop unlocked?", "capture_failed");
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

        private static Bitmap Capture(Rectangle rect)
        {
            return CaptureScaled(rect, rect.Width, rect.Height);
        }

        private static Bitmap Resize(Bitmap src, int w, int h)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return bmp;
        }

        private static byte[] RawBytes(Bitmap bmp)
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int len = data.Stride * data.Height;
                byte[] buf = new byte[len];
                Marshal.Copy(data.Scan0, buf, 0, len);
                return buf;
            }
            finally { bmp.UnlockBits(data); }
        }

        private static byte[] EncodeJpeg(Bitmap img, int quality)
        {
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.MimeType == "image/jpeg") { codec = c; break; }
            if (codec == null) throw new DeepDiveException("no JPEG encoder", "capture_failed");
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

        // A 32x20 RGB impression of the frame. Cheap, and stable against the noise
        // that makes an exact hash useless on a live desktop.
        private static byte[] Impression(Bitmap bmp)
        {
            using (Bitmap small = Resize(bmp, IMP_W, IMP_H))
            {
                return RawBytes(small);
            }
        }

        // True when the new impression is the same picture as the previous one.
        private static bool IsUnchanged(byte[] impression)
        {
            if (_lastImpression == null || _lastImpression.Length != impression.Length) return false;
            return DiffPercent(_lastImpression, impression) <= IMP_UNCHANGED_PERCENT;
        }

        private static Rectangle CaptureRect(Dictionary<string, object> a)
        {
            Rectangle rect;
            List<object> region = GetList(a, "region");
            if (region != null && region.Count == 4)
            {
                int x = ToInt(region[0], 0), y = ToInt(region[1], 0);
                int w = ToInt(region[2], 0), h = ToInt(region[3], 0);
                if (w < 8 || h < 8) throw new DeepDiveException("region needs at least 8x8 px", "bad_args");
                rect = new Rectangle(x, y, w, h);
            }
            else
            {
                int monitor = GetInt(a, "monitor", -2);
                Screen[] screens = Screen.AllScreens;
                if (monitor == -1) rect = SystemInformation.VirtualScreen;
                else if (monitor >= 0 && monitor < screens.Length) rect = screens[monitor].Bounds;
                else rect = Screen.PrimaryScreen.Bounds;
            }
            Rectangle vs = SystemInformation.VirtualScreen;
            rect.Intersect(vs);
            if (rect.Width < 8 || rect.Height < 8)
                throw new DeepDiveException("capture rectangle is outside the virtual screen", "bad_args");
            return rect;
        }

        private static Dictionary<string, object> Foreground()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                StringBuilder sb = new StringBuilder(512);
                GetWindowText(h, sb, sb.Capacity);
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                string proc = "";
                try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                return D("title", sb.ToString(), "process", proc, "pid", (int)pid);
            }
            catch { return D("title", "", "process", "", "pid", 0); }
        }

        private static Dictionary<string, object> Look(Dictionary<string, object> a)
        {
            Stopwatch sw = Stopwatch.StartNew();
            Rectangle rect = CaptureRect(a);
            int maxWidth = Clamp(GetInt(a, "max_width", 1280), 64, 4096);
            int quality = Clamp(GetInt(a, "quality", 80), 30, 95);
            bool skip = GetBool(a, "skip_if_unchanged", false);

            double scale = rect.Width > maxWidth ? (double)rect.Width / maxWidth : 1.0;
            int iw = Math.Max(1, (int)Math.Round(rect.Width / scale));
            int ih = Math.Max(1, (int)Math.Round(rect.Height / scale));

            using (Bitmap img = CaptureScaled(rect, iw, ih))
            {
                    byte[] impression = Impression(img);
                    bool unchanged = IsUnchanged(impression);
                    _lastImpression = impression;
                    bool skipped = skip && unchanged;
                    // Skipping means skipping the JPEG encode too — that is the whole
                    // point of skip_if_unchanged (it costs ~90% of a look).
                    byte[] jpeg = skipped ? new byte[0] : EncodeJpeg(img, quality);
                    int seq = ++_lookSeq;
                    POINT p;
                    GetCursorPos(out p);
                    double pxPerImageX = (double)rect.Width / iw;
                    double pxPerImageY = (double)rect.Height / ih;
                    return D(
                        "look", seq,
                        "changed", !unchanged,
                        "skipped", skipped,
                        "image", D(
                            "w", iw, "h", ih, "bytes", jpeg.Length,
                            "jpeg", skipped ? "" : Convert.ToBase64String(jpeg)),
                        "screen", D("x", rect.X, "y", rect.Y, "w", rect.Width, "h", rect.Height),
                        "scale", Math.Round(pxPerImageX, 6),
                        "cursor", D(
                            "x", p.X, "y", p.Y,
                            "ix", Math.Round((p.X - rect.X) / pxPerImageX, 2),
                            "iy", Math.Round((p.Y - rect.Y) / pxPerImageY, 2)),
                        "foreground", Foreground(),
                        "armed", IsArmed(),
                        "ms", Math.Round(sw.Elapsed.TotalMilliseconds, 2));
            }
        }

        private static Bitmap Sample(Rectangle rect, int width)
        {
            int h = Math.Max(1, (int)Math.Round(width * (double)rect.Height / rect.Width));
            return CaptureScaled(rect, width, h);
        }

        private static double DiffPercent(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            int changed = 0;
            int px = Math.Max(1, n / 3);
            for (int i = 0; i + 2 < n; i += 3)
            {
                int d = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
                if (d > 36) changed++;
            }
            return 100.0 * changed / px;
        }

        private static Dictionary<string, object> Wait(Dictionary<string, object> a)
        {
            int timeout = Clamp(GetInt(a, "timeout_ms", 8000), 20, 120000);
            int interval = Clamp(GetInt(a, "interval_ms", 120), 20, 2000);
            double minPct = GetDouble(a, "min_changed_percent", 0.4);
            Rectangle rect = CaptureRect(a);
            Stopwatch sw = Stopwatch.StartNew();
            double last = 0;
            using (Bitmap first = Sample(rect, 96))
            {
                byte[] baseline = RawBytes(first);
                while (sw.ElapsedMilliseconds < timeout)
                {
                    // Sleep only until the deadline, and never pay for a capture that
                    // would land past it: waited_ms should track timeout_ms closely.
                    long remain = timeout - sw.ElapsedMilliseconds;
                    Thread.Sleep((int)Math.Max(1, Math.Min(interval, remain)));
                    if (sw.ElapsedMilliseconds >= timeout) break;
                    using (Bitmap cur = Sample(rect, 96))
                    {
                        last = DiffPercent(baseline, RawBytes(cur));
                        if (last >= minPct)
                        {
                            return D("changed", true,
                                "waited_ms", (long)sw.ElapsedMilliseconds,
                                "diff_percent", Math.Round(last, 3));
                        }
                    }
                }
            }
            return D("changed", false,
                "waited_ms", (long)sw.ElapsedMilliseconds,
                "diff_percent", Math.Round(last, 3));
        }

        // ---- input ---------------------------------------------------------
        private static void SendMouse(uint flags, uint data)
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
                throw new DeepDiveException("SendInput failed (Win32 " + Marshal.GetLastWin32Error() + ")", "sendinput_failed");
        }

        private static void ButtonFlags(string button, out uint down, out uint up)
        {
            switch ((button ?? "left").ToLowerInvariant())
            {
                case "right": down = MOUSEEVENTF_RIGHTDOWN; up = MOUSEEVENTF_RIGHTUP; break;
                case "middle": down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; break;
                default: down = MOUSEEVENTF_LEFTDOWN; up = MOUSEEVENTF_LEFTUP; break;
            }
        }

        private static void MoveTo(int x, int y)
        {
            if (!SetCursorPos(x, y))
                throw new DeepDiveException("SetCursorPos failed (Win32 " + Marshal.GetLastWin32Error() + ")", "input_failed");
        }

        private static void Click(int x, int y, string button, int count)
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

        private static void Drag(POINT from, POINT to, int durationMs, string button)
        {
            uint down, up;
            ButtonFlags(button, out down, out up);
            MoveTo(from.X, from.Y);
            Thread.Sleep(30);
            SendMouse(down, 0);
            Thread.Sleep(30);
            int steps = Math.Max(2, durationMs / 16);
            for (int i = 1; i <= steps; i++)
            {
                int x = from.X + (int)Math.Round((to.X - from.X) * (double)i / steps);
                int y = from.Y + (int)Math.Round((to.Y - from.Y) * (double)i / steps);
                SetCursorPos(x, y);
                Thread.Sleep(Math.Max(1, durationMs / steps));
            }
            Thread.Sleep(30);
            SendMouse(up, 0);
        }

        private static void Scroll(int dx, int dy)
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
                throw new DeepDiveException("SendInput sent " + sent + "/" + batch.Count +
                    " events (Win32 " + Marshal.GetLastWin32Error() + ")", "sendinput_failed");
        }

        private static void TypeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            List<INPUT> batch = new List<INPUT>();
            foreach (char ch in text)
            {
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

        private static ushort Vk(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.Length == 0) throw new DeepDiveException("empty key name", "bad_args");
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
                case "minus": case "-": return 0xBD;
                case "plus": case "=": return 0xBB;
                case "comma": case ",": return 0xBC;
                case "period": case ".": return 0xBE;
                case "slash": case "/": return 0xBF;
                case "semicolon": case ";": return 0xBA;
                case "quote": case "'": return 0xDE;
                case "backslash": case "\\": return 0xDC;
                case "bracketleft": case "[": return 0xDB;
                case "bracketright": case "]": return 0xDD;
                case "backtick": case "`": return 0xC0;
            }
            if (n.Length >= 2 && n[0] == 'f')
            {
                int fn;
                if (int.TryParse(n.Substring(1), out fn) && fn >= 1 && fn <= 12) return (ushort)(0x70 + fn - 1);
            }
            if (n.Length == 1)
            {
                char c = char.ToUpperInvariant(n[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (ushort)c;
            }
            throw new DeepDiveException("unknown key name: " + name, "bad_args");
        }

        private static void Chord(List<string> keys)
        {
            if (keys == null || keys.Count == 0)
                throw new DeepDiveException("key action needs a non-empty keys[]", "bad_args");
            if (keys.Count > 6)
                throw new DeepDiveException("at most 6 keys in a chord", "bad_args");
            List<ushort> vks = new List<ushort>();
            foreach (string k in keys) vks.Add(Vk(k));
            List<INPUT> down = new List<INPUT>();
            List<INPUT> up = new List<INPUT>();
            foreach (ushort vk in vks) AddKey(down, vk, false);
            for (int i = vks.Count - 1; i >= 0; i--) AddKey(up, vks[i], true);
            FlushInputs(down);
            Thread.Sleep(20);
            FlushInputs(up);
        }

        private static void DoAction(Dictionary<string, object> act, bool dry)
        {
            string type = GetString(act, "type", "").ToLowerInvariant();
            switch (type)
            {
                case "move":
                    {
                        int x = RequireInt(act, "x"), y = RequireInt(act, "y");
                        if (!dry) MoveTo(x, y);
                        break;
                    }
                case "click":
                    {
                        int x = RequireInt(act, "x"), y = RequireInt(act, "y");
                        string button = GetString(act, "button", "left");
                        int count = Clamp(GetInt(act, "count", 1), 1, 5);
                        if (!dry) Click(x, y, button, count);
                        break;
                    }
                case "drag":
                    {
                        POINT from = GetPoint(act, "from");
                        POINT to = GetPoint(act, "to");
                        int duration = Clamp(GetInt(act, "duration_ms", 300), 20, 5000);
                        string button = GetString(act, "button", "left");
                        if (!dry) Drag(from, to, duration, button);
                        break;
                    }
                case "scroll":
                    {
                        int dy = GetInt(act, "dy", 0), dx = GetInt(act, "dx", 0);
                        if (act.ContainsKey("x") && act.ContainsKey("y"))
                        {
                            if (!dry) MoveTo(RequireInt(act, "x"), RequireInt(act, "y"));
                        }
                        if (!dry) Scroll(dx, dy);
                        break;
                    }
                case "type":
                    {
                        string text = GetString(act, "text", "");
                        if (text.Length > 20000)
                            throw new DeepDiveException("text longer than 20000 chars", "bad_args");
                        if (!dry) TypeText(text);
                        break;
                    }
                case "key":
                    {
                        List<string> keys = GetStringList(act, "keys");
                        if (!dry) Chord(keys);
                        break;
                    }
                case "wait":
                    {
                        int ms = Clamp(GetInt(act, "ms", 100), 0, 15000);
                        if (!dry) Thread.Sleep(ms);
                        break;
                    }
                default:
                    throw new DeepDiveException("unknown action type: " + type, "bad_args");
            }
        }

        private static Dictionary<string, object> Act(Dictionary<string, object> a)
        {
            bool dry = GetBool(a, "dry_run", false);
            List<object> actions = GetList(a, "actions");
            if (actions == null || actions.Count == 0)
                throw new DeepDiveException("actions[] is required", "bad_args");
            if (actions.Count > 64)
                throw new DeepDiveException("too many actions in one call (max 64)", "bad_args");
            if (!dry && !IsArmed())
                throw new DeepDiveException(
                    "not armed: call deepdive_arm first (the user can always stop with " + HOTKEY_NAME + ")",
                    "not_armed");

            Stopwatch sw = Stopwatch.StartNew();
            List<object> errors = new List<object>();
            int performed = 0;
            for (int i = 0; i < actions.Count; i++)
            {
                // Re-check before every action: the user may hit the panic chord (or the
                // TTL may expire) while a long batch is already running.
                if (!dry && !IsArmed())
                {
                    errors.Add(i + ": disarmed mid-batch (" + HOTKEY_NAME + " or TTL)");
                    break;
                }
                Dictionary<string, object> act = actions[i] as Dictionary<string, object>;
                if (act == null) { errors.Add(i + ": not an object"); continue; }
                try
                {
                    DoAction(act, dry);
                    performed++;
                    if (!dry) TouchArm(); // a dry run is not a real action: it must not extend the TTL
                }
                catch (Exception ex)
                {
                    errors.Add(i + ": " + ex.Message);
                    if (!dry) break;
                }
            }
            POINT p;
            GetCursorPos(out p);
            return D(
                "performed", performed,
                "dry_run", dry,
                "errors", errors,
                "cursor", D("x", p.X, "y", p.Y),
                "armed", IsArmed(),
                "ms", Math.Round(sw.Elapsed.TotalMilliseconds, 2));
        }

        private static Dictionary<string, object> Arm(Dictionary<string, object> a)
        {
            bool on = GetBool(a, "armed", true);
            int ttl = Clamp(GetInt(a, "ttl_ms", 120000), 1000, 3600000);
            if (on)
            {
                _armed = true;
                _armTtlMs = ttl;
                _armUntilMs = Clock.ElapsedMilliseconds + ttl;
            }
            else
            {
                _armed = false;
            }
            return D("armed", _armed, "ttl_ms", ttl, "hotkey", HOTKEY_NAME,
                     "armed_ms_left", _armed ? (long)Math.Max(0, _armUntilMs - Clock.ElapsedMilliseconds) : 0L);
        }

        private static Dictionary<string, object> Hello()
        {
            List<object> screens = new List<object>();
            foreach (Screen s in Screen.AllScreens)
            {
                screens.Add(D("name", s.DeviceName,
                    "x", s.Bounds.X, "y", s.Bounds.Y,
                    "w", s.Bounds.Width, "h", s.Bounds.Height,
                    "primary", s.Primary));
            }
            POINT p;
            GetCursorPos(out p);
            Rectangle vs = SystemInformation.VirtualScreen;
            return D(
                "version", VERSION,
                "platform", "windows",
                "pid", Process.GetCurrentProcess().Id,
                "screens", screens,
                "virtual", D("x", vs.X, "y", vs.Y, "w", vs.Width, "h", vs.Height),
                "cursor", D("x", p.X, "y", p.Y),
                "foreground", Foreground(),
                "armed", IsArmed(),
                "arm_ttl_ms", (int)_armTtlMs,
                "hotkey", HOTKEY_NAME);
        }

        // ---- dispatch --------------------------------------------------------
        private static object Dispatch(string cmd, Dictionary<string, object> a)
        {
            switch (cmd)
            {
                case "hello": return Hello();
                case "look": return Look(a);
                case "act": return Act(a);
                case "wait": return Wait(a);
                case "arm": return Arm(a);
                case "disarm":
                    _armed = false;
                    return D("armed", false);
                case "ping":
                    return D("pong", true, "armed", IsArmed(), "uptime_ms", Clock.ElapsedMilliseconds);
                case "quit":
                    return D("bye", true);
                default:
                    throw new DeepDiveException("unknown command: " + cmd, "bad_command");
            }
        }

        public static int Main(string[] args)
        {
            // Per-monitor-v2 awareness keeps every screen coordinate in physical pixels.
            // The call throws on Windows older than 10 1703 and returns false when the
            // process is already aware, so fall back to system-DPI awareness in both cases.
            bool dpiAware = false;
            try { dpiAware = SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch { dpiAware = false; }
            if (!dpiAware) { try { SetProcessDPIAware(); } catch { } }

            UTF8Encoding utf8 = new UTF8Encoding(false);
            try { Console.InputEncoding = utf8; Console.OutputEncoding = utf8; } catch { }

            Thread panic = new Thread(PanicLoop);
            panic.IsBackground = true;
            panic.Start();

            while (true)
            {
                string line;
                try { line = Console.In.ReadLine(); }
                catch { line = null; }
                if (line == null) break;
                line = line.Trim();
                if (line.Length == 0) continue;

                int id = 0;
                string cmd = "";
                Dictionary<string, object> a = new Dictionary<string, object>();
                Dictionary<string, object> error = null;
                object result = null;
                try
                {
                    Dictionary<string, object> req =
                        Json.Deserialize<Dictionary<string, object>>(line);
                    if (req == null) throw new DeepDiveException("request must be an object", "bad_json");
                    object idObj;
                    if (req.TryGetValue("id", out idObj)) id = ToInt(idObj, 0);
                    object cmdObj;
                    if (req.TryGetValue("cmd", out cmdObj)) cmd = Convert.ToString(cmdObj);
                    object argsObj;
                    if (req.TryGetValue("args", out argsObj))
                    {
                        Dictionary<string, object> dd = argsObj as Dictionary<string, object>;
                        if (dd != null) a = dd;
                    }
                    result = Dispatch(cmd, a);
                }
                catch (DeepDiveException ex) { error = Err(ex.Message, ex.Kind); }
                catch (Exception ex) { error = Err(ex.GetType().Name + ": " + ex.Message, "error"); }

                Dictionary<string, object> resp = D("id", id, "ok", error == null);
                if (error == null) resp["result"] = result; else resp["error"] = error;
                WriteLine(Json.Serialize(resp));
                if (cmd == "quit") break;
            }
            return 0;
        }
    }
}
