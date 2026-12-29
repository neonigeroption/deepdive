using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace DeepDive
{
    // A snapshot of who owns a particular top-level window. Never re-bind a
    // disappeared window by title, coordinates, or the next foreground handle.
    internal sealed class BoundWindow
    {
        public readonly IntPtr Handle;
        internal readonly uint Pid;
        readonly long started;
        internal readonly string Caption;
        internal readonly string App;
        static readonly int self=Process.GetCurrentProcess().Id;

        delegate bool Visitor(IntPtr hwnd,IntPtr data);
        [DllImport("user32")] static extern bool EnumWindows(Visitor cb,IntPtr ignored);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
        [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int len);
        [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder text,int len);
        [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h,uint which);
        [DllImport("user32")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32")] static extern IntPtr GetShellWindow();
        [DllImport("user32")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32")] static extern IntPtr ChildWindowFromPointEx(IntPtr h,Point p,uint flags);
        [DllImport("user32")] static extern bool ScreenToClient(IntPtr h,ref Point p);
        [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
        [DllImport("user32")] static extern uint MapVirtualKey(uint vk,uint kind);
        [DllImport("user32")] static extern short GetAsyncKeyState(int v);
        [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h,int what,out int value,int bytes);

        static bool Eligible(IntPtr h,out uint pid)
        {
            pid=0;int hidden;
            return h!=IntPtr.Zero && h!=GetDesktopWindow() && h!=GetShellWindow() && IsWindowVisible(h)
                && !IsIconic(h) && GetWindowThreadProcessId(h,out pid)!=0 && pid!=self && pid!=0
                && (DwmGetWindowAttribute(h,14,out hidden,4)!=0 || hidden==0);
        }
        static string ClassOf(IntPtr h){
            var b=new StringBuilder(180); GetClassName(h,b,b.Capacity);return b.ToString();
        }
        BoundWindow(IntPtr h,uint id,string title)
        {
            Handle=h;Pid=id;Caption=title;
            using(var p=Process.GetProcessById((int)Pid)){started=p.StartTime.ToUniversalTime().Ticks;App=p.ProcessName;}
        }
        internal static BoundWindow Inspect(IntPtr h)
        {
            try{
                uint pid;
                if(!Eligible(h,out pid))return null;
                var text=new StringBuilder(240);GetWindowText(h,text,text.Capacity);
                var label=text.ToString().Trim();
                if(label.Length==0 || ClassOf(h)=="Shell_TrayWnd")return null;
                var w=new BoundWindow(h,pid,label);
                if(w.App.Equals("LockApp",StringComparison.OrdinalIgnoreCase) ||
                   w.App.Equals("CredentialUIBroker",StringComparison.OrdinalIgnoreCase) ||
                   w.App.Equals("LogonUI",StringComparison.OrdinalIgnoreCase))return null;
                return w;
            }catch{return null;}
        }
        internal static BoundWindow At(Point point){return Inspect(GetAncestor(WindowFromPoint(point),2));}
        internal static List<BoundWindow> List()
        {
            var all=new List<BoundWindow>();
            EnumWindows(delegate(IntPtr h,IntPtr unused){var w=Inspect(h);if(w!=null)all.Add(w);return all.Count<80;},IntPtr.Zero);
            return all;
        }
        internal bool Same(BoundWindow other)
        {
            return other!=null && Handle==other.Handle && Pid==other.Pid && started==other.started;
        }
        internal Rectangle Verify()
        {
            uint now;
            if(!Eligible(Handle,out now)||now!=Pid)throw new InvalidOperationException("目标窗口已关闭或最小化。按 Ctrl+G 重新选择。");
            using(var p=Process.GetProcessById((int)Pid))
                if(p.StartTime.ToUniversalTime().Ticks!=started)throw new InvalidOperationException("窗口已经更换，请重新选择。");
            return WindowShot.Bounds(Handle);
        }
        internal void Verify(Rectangle expected)
        {
            if(Verify()!=expected)throw new InvalidOperationException("窗口位置或尺寸有变化，已取消旧动作。");
        }
        internal static Point Map(int x,int y,int iw,int ih,Rectangle rect)
        {
            if(x<0||y<0||iw<=0||ih<=0||x>=iw||y>=ih||rect.Width<1||rect.Height<1)
                throw new ArgumentOutOfRangeException("坐标超出画面。");
            return new Point(rect.X+(int)((x+.5)*rect.Width/iw),rect.Y+(int)((y+.5)*rect.Height/ih));
        }
        static IntPtr Pack(Point p){
            if(p.X<short.MinValue || p.Y<short.MinValue || p.X>short.MaxValue || p.Y>short.MaxValue)
                throw new InvalidOperationException("窗口坐标范围过大。");
            return new IntPtr((p.Y<<16)|(p.X&65535));
        }
        bool Owns(IntPtr h){
            uint pid;
            return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 && pid==Pid &&
                (h==Handle||GetAncestor(h,2)==Handle);
        }
        static Point InClient(IntPtr h,Point point)
        {
            if(!ScreenToClient(h,ref point))throw new InvalidOperationException("无法确定客户区。");
            return point;
        }
        IntPtr Child(Point point)
        {
            IntPtr h=Handle;
            for(int i=0;i<16;i++){
                var next=ChildWindowFromPointEx(h,InClient(h,point),7);
                if(next==IntPtr.Zero || next==h)break;
                if(!Owns(next))throw new InvalidOperationException("目标由另一个进程管理，已停止。");
                h=next;
            }
            return h;
        }
        void Post(IntPtr h,uint msg,int w,IntPtr l){
            if(!Owns(h)||!PostMessage(h,msg,new IntPtr(w),l))
                throw new InvalidOperationException("当前窗口不接受这类后台操作。");
        }
        internal bool VisibleAt(Point p){return Owns(WindowFromPoint(p));}
        void Guard(Rectangle box,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Verify(box);
            if(!IsWindowEnabled(Handle) || GetForegroundWindow()==Handle || (GetAsyncKeyState(1)&0x8000)!=0 || (GetAsyncKeyState(2)&0x8000)!=0)
                throw new InvalidOperationException("检测到你正在接手。回到 DeepDive 后可以继续。");
        }
        internal void Mouse(Point a,Point b,string kind,string button,int delta,Rectangle box,CancellationToken ct)
        {
            Guard(box,ct);
            if(!box.Contains(a)||!box.Contains(b))throw new InvalidOperationException("操作超出所选窗口。");
            var h=Child(a);var lp=Pack(InClient(h,a));
            Post(h,0x200,0,lp);
            if(kind=="move")return;
            if(kind=="scroll"){
                Post(h,0x20a,Math.Max(-5,Math.Min(5,delta))*120<<16,Pack(a));return;
            }
            if(kind!="click" && kind!="drag")throw new InvalidOperationException("不支持这个动作。");
            bool right=button=="right" && kind=="click";
            var last=lp;
            Guard(box,ct);
            Post(h,right?0x204u:0x201u,right?2:1,lp);
            try{
                if(kind=="drag"){
                    for(int i=1;i<=12;i++){
                        if(ct.WaitHandle.WaitOne(12))ct.ThrowIfCancellationRequested();
                        Guard(box,ct);
                        var p=new Point(a.X+(b.X-a.X)*i/12,a.Y+(b.Y-a.Y)*i/12);
                        last=Pack(InClient(h,p));Post(h,0x200,1,last);CursorCompanion.Point(p.X,p.Y);
                    }
                }else ct.WaitHandle.WaitOne(36);
            }finally{if(Owns(h))Post(h,right?0x205u:0x202u,0,last);}
        }
        internal static int KeyCode(string key)
        {
            switch((key??"").ToLowerInvariant()){
                case "enter":case "return":return 13;case "space":return 32;case "tab":return 9;
                case "left":return 37;case "right":return 39;case "up":return 38;case "down":return 40;
                case "escape":case "esc":return 27;case "home":return 36;case "end":return 35;
                case "pageup":return 33;case "pagedown":return 34;case "backspace":return 8;
                default:
                    if(!String.IsNullOrEmpty(key)&&key.Length==1){
                        int c=char.ToUpperInvariant(key[0]);
                        if((c>=65 && c<=90)||(c>=48&&c<=57))return c;
                    }
                    throw new InvalidOperationException("当前窗口只接收普通单键。");
            }
        }
        internal void Key(string key,int ms,Rectangle box,CancellationToken ct)
        {
            int vk=KeyCode(key);
            Guard(box,ct);
            int code=1|((int)MapVirtualKey((uint)vk,0)<<16);
            if(vk>=33&&vk<=40)code|=1<<24;
            Post(Handle,0x100,vk,new IntPtr(code));
            try{ct.WaitHandle.WaitOne(Math.Min(500,Math.Max(40,ms)));}
            finally{if(Owns(Handle))Post(Handle,0x101,vk,new IntPtr(code|unchecked((int)0xc0000000)));}
        }
        // Text can only go to a non-password edit at an explicit point in this
        // window's accessibility tree. Never paste into the foreground app.
        internal void Fill(Point p,string value,Rectangle box,CancellationToken ct)
        {
            Guard(box,ct);
            if(!box.Contains(p)||value==null||value.Length>4000)throw new InvalidOperationException("文字或输入位置不合适。");
            var root=AutomationElement.FromHandle(Handle);
            var edits=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
            AutomationElement chosen=null;object raw;
            foreach(AutomationElement e in edits){
                var c=e.Current;
                if(c.ProcessId!=Pid || c.IsOffscreen || c.IsPassword || !c.IsEnabled ||
                   !c.BoundingRectangle.Contains(p.X,p.Y))continue;
                if(chosen!=null)throw new InvalidOperationException("输入位置不唯一，请重新指明文本框。");
                chosen=e;
            }
            if(chosen==null || !chosen.TryGetCurrentPattern(ValuePattern.Pattern,out raw) || ((ValuePattern)raw).Current.IsReadOnly)
                throw new InvalidOperationException("没有找到支持后台填写的普通文本框。");
            Guard(box,ct);
            if(chosen.Current.IsPassword||!chosen.Current.BoundingRectangle.Contains(p.X,p.Y))throw new InvalidOperationException("目标已变化。");
            ((ValuePattern)raw).SetValue(value);
        }
    }
}
