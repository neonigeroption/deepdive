using System;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;

namespace DeepDive.Play
{
    internal sealed class GameWindow
    {
        public const string RootName = "PUKEY_GODDESS_SHOT_TRICK";
        public const string Shipping = RootName + "-Win64-Shipping";
        static readonly string ConfigPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeepDive","game-directory.txt");
        internal static string Installation {get;private set;}
        static GameWindow(){Installation=InstallationPath();}
        public readonly IntPtr Handle;
        public readonly int Id;
        public readonly long Birth;
        public readonly string FileName;

        static string InstallationPath()
        {
            var configured = Environment.GetEnvironmentVariable("DEEPDIVE_GAME_DIR");
            try{
                if(string.IsNullOrWhiteSpace(configured) && File.Exists(ConfigPath))configured=File.ReadAllText(ConfigPath);
                if(!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured.Trim()))return Path.GetFullPath(configured.Trim());
            }catch{}
            return "";
        }
        internal static void Configure(string launcher)
        {
            string root=Path.GetDirectoryName(Path.GetFullPath(launcher));
            if(!Path.GetFileName(launcher).Equals(RootName+".exe",StringComparison.OrdinalIgnoreCase) ||
               !File.Exists(Path.Combine(root,RootName,"Binaries","Win64",Shipping+".exe")))
                throw new InvalidOperationException("没找到匹配的游戏程序，请选择游戏根目录中的启动程序。");
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
            File.WriteAllText(ConfigPath,root);
            Installation=root;
        }
        static string GameBinary { get { return Path.Combine(Installation, RootName, "Binaries", "Win64", Shipping+".exe"); } }
        internal static string Launcher { get { return Path.Combine(Installation, RootName+".exe"); } }
        internal static bool Installed { get { return Installation.Length>0 && File.Exists(Launcher) && File.Exists(GameBinary); } }
        internal static string NavigationPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),RootName,@"Saved\Config\Windows\UINavSettings.ini"); } }
        internal const string NavigationConfig="[/Script/UINavigation.UINavSettings]\r\nMoveMouseToButtonPosition=None\r\n";
        internal static bool SeparatePointer {get {
            try {return File.Exists(NavigationPath) && File.ReadAllText(NavigationPath).Trim().Replace("\r","")==NavigationConfig.Trim().Replace("\r","");} catch {return false;}
        }}
        delegate bool EnumProc(IntPtr hwnd, IntPtr context);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name,int len);
        [DllImport("user32.dll", SetLastError=true)] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint key, uint kind);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int show);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
        public void Reveal()
        {
            if(!Alive())return;
            if(IsIconic(Handle))ShowWindowAsync(Handle,4);
            // Only on an explicit view/play request. Keep the keyboard in chat.
            const uint flags=0x0013;
            SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,flags);
            SetWindowPos(Handle,new IntPtr(-2),0,0,0,0,flags);
        }
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] internal static extern bool GetClipCursor(out RectangleSides rect);
        [StructLayout(LayoutKind.Sequential)]
        public struct RectangleSides { public int L,T,R,B; public override string ToString(){return L+","+T+".."+R+","+B;} }

        static string GetClass(IntPtr hwnd)
        {
            StringBuilder value=new StringBuilder(128);
            GetClassName(hwnd,value,value.Capacity);
            return value.ToString();
        }
        private GameWindow(Process p,IntPtr hwnd)
        {
            Handle=hwnd;
            Id=p.Id;
            Birth=p.StartTime.ToUniversalTime().Ticks;
            FileName=p.MainModule.FileName;
        }
        public static GameWindow Find()
        {
            var found=new List<GameWindow>();
            if(Installation.Length==0)return null;
            foreach (var p in Process.GetProcessesByName(Shipping))
            using (p)
            {
                try
                {
                    if (!String.Equals(p.MainModule.FileName,GameBinary,StringComparison.OrdinalIgnoreCase)) continue;
                    EnumWindows(delegate(IntPtr h, IntPtr dummy)
                    {
                        int pid;
                        GetWindowThreadProcessId(h,out pid);
                        if (p.Id==pid && IsWindowVisible(h) && GetClass(h)=="UnrealWindow") found.Add(new GameWindow(p,h));
                        return true;
                    },IntPtr.Zero);
                }
                catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {}
            }
            if (found.Count>1) throw new InvalidOperationException("找到了多个游戏窗口，请只保留一个。");
            return found.Count==1 ? found[0] : null;
        }
        public static void Launch(int width, int height, int left, int top)
        {
            if (!Installed) throw new FileNotFoundException("找不到这款游戏，请检查游戏文件夹。");
            if (Process.GetProcessesByName(Shipping).Length>0 || Process.GetProcessesByName(RootName).Length>0)
                throw new InvalidOperationException("游戏已经在运行或启动中，请稍后再连。");
            // UE can remove the per-user navigation file on a clean exit.
            // Recreate only a missing file and only before our own launch.
            if(!File.Exists(NavigationPath)){
                Directory.CreateDirectory(Path.GetDirectoryName(NavigationPath));
                using(var f=new FileStream(NavigationPath,FileMode.CreateNew,FileAccess.Write))
                using(var w=new StreamWriter(f))w.Write(NavigationConfig);
            }
            if(!SeparatePointer)throw new InvalidOperationException("已有其他导航配置，已保留原文件。");
            var psi = new ProcessStartInfo(Launcher);
            psi.WorkingDirectory=Installation;
            psi.UseShellExecute=false;
            psi.Arguments=String.Format("-windowed -ResX={0} -ResY={1} -WinX={2} -WinY={3} -NoSplash",width,height,left,top);
            using (var launched=Process.Start(psi)) {}
        }
        public bool Alive()
        {
            try
            {
                int pid;
                if (!IsWindow(Handle)||!IsWindowVisible(Handle)||GetWindowThreadProcessId(Handle,out pid)==0 ||
                    pid!=Id || GetClass(Handle)!="UnrealWindow") return false;
                using (var p=Process.GetProcessById(pid))
                    return Birth==p.StartTime.ToUniversalTime().Ticks && String.Equals(FileName,p.MainModule.FileName,StringComparison.OrdinalIgnoreCase);
            }
            catch {return false;}
        }
        public Rectangle Client()
        {
            if(!Alive()) throw new InvalidOperationException("原游戏窗口已关闭，本次操作已取消。");
            if(IsIconic(Handle)) throw new InvalidOperationException("游戏已最小化，请恢复游戏窗口。");
            return WindowShot.Bounds(Handle);
        }
        public void Match(Rectangle expected)
        {
            if(Client()!=expected) throw new InvalidOperationException("游戏窗口已移动或缩放，已放弃旧动作。");
        }
        static void Require(bool ok)
        {
            if(!ok) throw new InvalidOperationException("游戏没有接收窗口消息，已暂停。");
        }
        public static Point ToClient(int x, int y, int w, int h, Rectangle rect)
        {
            if (w<1 || h<1 || x<0 || y<0 || x>=w || y>=h || rect.Width<1 || rect.Height<1 || rect.Width>32767 || rect.Height>32767)
                throw new ArgumentOutOfRangeException("坐标不在画面内。");
            return new Point((int)((x+0.5)*rect.Width/w),(int)((y+0.5)*rect.Height/h));
        }
        public void EnsureBackground(Rectangle expected)
        {
            Match(expected);
            if(GetForegroundWindow()==Handle) throw new InvalidOperationException("你正在控制游戏。请回聊天框，再按继续。");
            if(!SeparatePointer || File.GetLastWriteTimeUtc(NavigationPath).Ticks>Birth)
                throw new InvalidOperationException("请先退出游戏，再用本面板的「打开游戏」启动，以加载独立指针配置。");
            RectangleSides clip;
            if(GetClipCursor(out clip) && clip.L>=expected.Left && clip.T>=expected.Top && clip.R<=expected.Right && clip.B<=expected.Bottom)
                throw new InvalidOperationException("游戏正在限制系统鼠标，已停止。");
        }
        public void SendKey(string key, Rectangle expected, CancellationToken ct)
        {
            int vk;
            switch(key)
            {
                case "enter": vk=13; break;
                case "walk": vk=87; break;
                case "interact": vk=69; break;
                case "space": vk=32; break;
                case "left": vk=65; break;
                case "up": vk=87; break;
                case "right": vk=68; break;
                case "down": vk=83; break;
                default: throw new ArgumentException("只支持游戏内方向和确认。");
            }
            EnsureBackground(expected);
            ct.ThrowIfCancellationRequested();
            int code=1 | ((int)MapVirtualKey((uint)vk,0)<<16);
            Require(PostMessage(Handle,0x100,new IntPtr(vk),new IntPtr(code)));
            try { ct.WaitHandle.WaitOne(key=="walk"?320:65); }
            finally {
                if(Alive()) Require(PostMessage(Handle,0x101,new IntPtr(vk),new IntPtr(code | unchecked((int)0xc0000000))));
            }
        }
        public void SendMouse(Point xy, Rectangle expected, bool click, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            EnsureBackground(expected);
            if(xy.X<0 || xy.Y<0 || xy.X>=expected.Width || xy.Y>=expected.Height || xy.X>32767 || xy.Y>32767)
                throw new ArgumentOutOfRangeException("目标超出游戏窗口。");
            IntPtr lp=new IntPtr((xy.Y<<16) | (xy.X&65535));
            Require(PostMessage(Handle,0x0200,IntPtr.Zero,lp));
            if(!click) return;
            ct.WaitHandle.WaitOne(110);
            ct.ThrowIfCancellationRequested();
            EnsureBackground(expected);
            if((GetAsyncKeyState(1)&0x8000)!=0 || (GetAsyncKeyState(2)&0x8000)!=0)
                throw new InvalidOperationException("你正在操作鼠标，这一步先停下。");
            ct.ThrowIfCancellationRequested();
            Require(PostMessage(Handle,0x0201,new IntPtr(1),lp));
            if (Alive()) Require(PostMessage(Handle,0x0202,IntPtr.Zero,lp));
        }
    }
}
