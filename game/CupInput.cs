using System;
using System.Drawing;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace DeepDive.Play
{
    // Keep the viewer still while the background client compensates for
    // this game's fixed keyboard-navigation cursor positions. Never send
    // global input or adjust the user's pointer.
    internal sealed class Still : Form
    {
        public Still(Bitmap b, Rectangle r)
        {
            AutoScaleMode=AutoScaleMode.None; FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;ShowInTaskbar=false;Opacity=0.996;
            Bounds=r;BackgroundImage=b;BackgroundImageLayout=ImageLayout.Stretch;
        }
        protected override bool ShowWithoutActivation{get{return true;}}
        protected override CreateParams CreateParams{get{
            var c=base.CreateParams;c.ExStyle|=0x08000000|0x80|0x20|0x80000;return c;
        }}
    }
    internal static class CupInput
    {
        [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int he,uint flags);
        [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out GameWindow.RectangleSides r);
        [DllImport("user32.dll")]static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr h,uint cmd);
        internal static readonly int[] Px={578,821,1065};
        public static bool Perform(Observation o,Bitmap image,CancellationToken token)
        {
            GameWindow game=o.Game; Rectangle client=o.Rect;
            game.EnsureBackground(client);
            if(IsZoomed(game.Handle)||client.Width!=1600||client.Height!=900 || o.Next<0||o.Next>2)
                throw new InvalidOperationException("选杯需要 1600 × 900 的窗口模式。请通过本程序启动游戏。");
            int x=Px[o.Next],y=466;
            if((GameWindow.GetAsyncKeyState(1)&0x8000)!=0 || (GameWindow.GetAsyncKeyState(2)&0x8000)!=0)return false;
            Point a,b; GameWindow.RectangleSides old;
            if(!GameWindow.GetCursorPos(out a)||!GetWindowRect(game.Handle,out old))return false;
            var front=GameWindow.GetForegroundWindow();
            if(front==IntPtr.Zero || front==game.Handle)return false;
            IntPtr previous=GetWindow(game.Handle,3);
            using(var still=new Still(image,client))
            {
                still.Show();still.Update();
                try
                {
                    token.ThrowIfCancellationRequested();
                    if(!SetWindowPos(game.Handle,new IntPtr(1),old.L+a.X-client.Left-x,old.T+a.Y-client.Top-y,0,0,0x11))return false;
                    token.WaitHandle.WaitOne(95);
                    token.ThrowIfCancellationRequested();
                    var now=game.Client();
                    if(now.Size!=client.Size || !GameWindow.GetCursorPos(out b) || b!=a ||
                       now.X+x!=b.X || now.Y+y!=b.Y || GameWindow.GetForegroundWindow()!=front ||
                       (GameWindow.GetAsyncKeyState(1)&0x8000)!=0 || (GameWindow.GetAsyncKeyState(2)&0x8000)!=0)return false;
                    game.SendKey(o.Pick.Act,now,token);
                    Thread.Sleep(125);
                    if(!GameWindow.GetCursorPos(out b)||b!=a)
                        throw new InvalidOperationException("检测到系统鼠标在动，已停止后续操作。");
                    return true;
                }
                finally
                {
                    if(game.Alive()){
                        if(previous==IntPtr.Zero || !SetWindowPos(game.Handle,previous,old.L,old.T,0,0,0x11))
                            SetWindowPos(game.Handle,IntPtr.Zero,old.L,old.T,0,0,0x15);
                        game.Match(client);
                    }
                    still.Close();
                }
            }
        }
    }
}
