using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DeepDive
{
    // Standalone checks; no model account, API request or personal window required.
    internal static class Checks
    {
        [DllImport("user32")]static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32")]static extern bool GetCursorPos(out Point p);
        [DllImport("user32")]static extern IntPtr GetForegroundWindow();
        [DllImport("user32")]static extern bool ShowWindowAsync(IntPtr window,int how);
        static int passed;
        static void Assert(bool ok,string note){if(!ok)throw new Exception("Failed: "+note);passed++;}
        static void Throws<T>(Action code,string note) where T:Exception
        {
            try{code();}catch(T){passed++;return;}
            throw new Exception("Expected "+typeof(T).Name+": "+note);
        }
        static void Logic()
        {
            var region=new Rectangle(-1060,100,1000,500);
            Assert(BoundWindow.Map(0,0,500,250,region)==new Point(-1059,101),"left on secondary monitor");
            Assert(BoundWindow.Map(499,249,500,250,region)==new Point(-61,599),"last pixel");
            Throws<ArgumentOutOfRangeException>(()=>BoundWindow.Map(500,2,500,250,region),"right edge");
            Throws<ArgumentOutOfRangeException>(()=>BoundWindow.Map(0,-1,500,250,region),"negative");
            Throws<ArgumentOutOfRangeException>(()=>BoundWindow.Map(0,0,0,0,region),"empty");
            Assert(BoundWindow.KeyCode("enter")==13,"Enter");
            Assert(BoundWindow.KeyCode("Left")==37,"Left");
            Assert(BoundWindow.KeyCode("w")==87,"W");
            Throws<InvalidOperationException>(()=>BoundWindow.KeyCode("Win+R"),"no chords");
            Throws<InvalidOperationException>(()=>BoundWindow.KeyCode("launch"),"unknown key");
            Assert(BoundWindow.Inspect(IntPtr.Zero)==null,"no window");
            using(var image=new Bitmap(960,540))
            using(var g=Graphics.FromImage(image)){
                var black=Fingerprint.Read(image);
                Assert(black.IsBlank,"black");
                g.Clear(Color.FromArgb(21,31,68));
                var stable=Fingerprint.Read(image);
                Assert(!stable.IsBlank,"normal");
                Assert(stable.Difference(Fingerprint.Read(image))==0,"no difference");
                g.FillRectangle(Brushes.Red,200,120,290,98);
                var changed=Fingerprint.Read(image);
                Assert(stable.Difference(changed)>.02,"changed");
                Assert(stable.Near(changed,220,150)>.55,"local area");
                Assert(stable.Near(changed,680,400)==0,"other area");
            }
            Assert(ConfigResolver.MaskKey("sampleApiKeyNeverDisplay").IndexOf("sample",StringComparison.Ordinal)<0,"secret omitted");
            Point tip;
            using(var icon=CursorWindow.NativeArrow(out tip)){
                Assert(tip==Cursors.Arrow.HotSpot,"native pointer hotspot");
                Assert(icon.Size==Cursors.Arrow.Size,"native pointer size");
                int pixels=0;for(int y=0;y<icon.Height;y++)for(int x=0;x<icon.Width;x++)
                    if(icon.GetPixel(x,y).A!=0)pixels++;
                Assert(pixels>10 && pixels<icon.Width*icon.Height,"pointer is visible and transparent");
            }
            Console.WriteLine("Passed {0} logic checks.",passed);
        }

        // The live test sends window messages to a separate fixture process. The
        // picker is not used: only a child HWND with the expected PID is accepted.
        internal sealed class Fixture:Form
        {
            internal Fixture()
            {
                Text="DeepDive · Test fixture";TopMost=true;
                FormBorderStyle=FormBorderStyle.FixedSingle;StartPosition=FormStartPosition.Manual;
                Bounds=new Rectangle(35,120,690,485); BackColor=Color.FromArgb(26,32,48);
                var button=new Button {Text="Off",BackColor=Color.RoyalBlue,ForeColor=Color.White,FlatStyle=FlatStyle.Flat,
                    Bounds=new Rectangle(45,45,240,102)};
                var edit=new TextBox {Text="",Bounds=new Rectangle(46,196,300,44)};
                var password=new TextBox {Text="",UseSystemPasswordChar=true,Bounds=new Rectangle(46,250,300,44)};
                button.Click+=delegate{button.Text="On";button.BackColor=Color.ForestGreen;Text="Fixture: clicked";};
                edit.TextChanged+=delegate{Text="Fixture: "+edit.Text;};
                Controls.AddRange(new Control[]{button,edit,password});
                var timer=new System.Windows.Forms.Timer{Interval=45000};timer.Tick+=delegate{Close();};timer.Start();
            }
            protected override bool ShowWithoutActivation{get{return true;}}
        }
        static int Live()
        {
            var start=new ProcessStartInfo(Application.ExecutablePath,"--fixture"){UseShellExecute=false,CreateNoWindow=true};
            using(var child=Process.Start(start)){
                try{
                    BoundWindow w=null;
                    for(int i=0;i<50 && w==null;i++){Thread.Sleep(100);w=BoundWindow.List().Find(x=>x.Pid==child.Id);}
                    Assert(w!=null,"fixture found");
                    var box=w.Verify();Point before,after;
                    GetCursorPos(out before);IntPtr fg=GetForegroundWindow();
                    if(fg==w.Handle){
                        ShowWindowAsync(w.Handle,6);Thread.Sleep(300);
                        ShowWindowAsync(w.Handle,4);Thread.Sleep(320);box=w.Verify();
                        fg=GetForegroundWindow();GetCursorPos(out before);
                    }
                    Assert(fg!=w.Handle,"fixture must be in the background");
                    var p=new Point(box.X+135,box.Y+82);var token=CancellationToken.None;
                    CursorCompanion.BeginRun(p.X-32,p.Y+40);CursorCompanion.Point(p.X,p.Y);
                    Thread.Sleep(300);
                    Assert(w.VisibleAt(p),"independent pointer passes through");
                    Assert((int)CursorCompanion.CurX==p.X && (int)CursorCompanion.CurY==p.Y,"pointer reached target");
                    CursorCompanion.HideNow();
                    using(var capture=new WindowShot.Session(w.Handle)){
                        using(var b=capture.Read(token,960))Assert(b.GetPixel(80,70).B>120,"blue button");
                        Thread.Sleep(290);
                        using(var b=capture.Read(token,960))Assert(b.GetPixel(80,70).B>120,"static re-read");
                        Console.WriteLine("before click fg stable={0}",fg==GetForegroundWindow());w.Mouse(p,p,"click","left",0,box,token);
                        Thread.Sleep(320);child.Refresh();
                        Console.WriteLine("Child PID {0}, hwnd {1}, cover {2}, title {3}",child.Id,child.MainWindowHandle,w.VisibleAt(p),BoundWindow.Inspect(w.Handle).Caption);Assert(BoundWindow.Inspect(w.Handle).Caption=="Fixture: clicked","click accepted");
                        using(var b=capture.Read(token,960))Assert(b.GetPixel(80,70).G>b.GetPixel(80,70).B,"reaction observed");
                        Console.WriteLine("after click fg stable={0}, fixture active={1}",fg==GetForegroundWindow(),w.Handle==GetForegroundWindow());w.Fill(new Point(box.X+94,box.Y+205),"ok",box,token);
                        Thread.Sleep(130);child.Refresh();Console.WriteLine("after edit fg stable={0}, fixture active={1}",fg==GetForegroundWindow(),w.Handle==GetForegroundWindow());
                        Assert(BoundWindow.Inspect(w.Handle).Caption=="Fixture: ok","edit changed");
                        Throws<InvalidOperationException>(()=>w.Fill(new Point(box.X+95,box.Y+258),"blocked",box,token),"password");
                        var outside=new Point(box.Left-22,box.Top-24);
                        Throws<InvalidOperationException>(()=>w.Mouse(outside,outside,"click","left",0,box,token),"outside");
                        var stale=box;stale.X+=15;
                        Throws<InvalidOperationException>(()=>w.Key("a",80,stale,token),"stale rectangle");
                        var cancelled=new CancellationToken(true);
                        Throws<OperationCanceledException>(()=>w.Key("w",50,box,cancelled),"cancelled key");
                        Throws<OperationCanceledException>(()=>capture.Read(cancelled,960),"cancelled read");
                        Assert(WindowShot.Created==1,"single capture session");
                    }
                    GetCursorPos(out after);
                    Console.WriteLine("Pointer unchanged: {0}. Foreground unchanged: {1}.",before==after,fg==GetForegroundWindow());
                    child.CloseMainWindow();child.WaitForExit(1500);
                    Throws<InvalidOperationException>(()=>w.Verify(),"closed window");
                    Console.WriteLine("Passed {0} checks including the live fixture.",passed);
                    return 0;
                } finally {if(!child.HasExited)child.CloseMainWindow();}
            }
        }
        [STAThread]public static int Main(string[] args)
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            try{
                if(args.Length==1 && args[0]=="--fixture"){Application.EnableVisualStyles();Application.Run(new Fixture());return 0;}
                Logic();
                if(args.Length==1 && args[0]=="--bench")return CaptureBench.Measure();
                if(args.Length==1 && args[0]=="--live")return Live();
                return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name+": "+ex.Message);return 1;}
        }
    }
}

// Opt-in. Only captures the synthetic window owned by this process.
namespace DeepDive {
class CaptureBench:Form {
 int seq;
 protected override bool ShowWithoutActivation { get{return true;} }
 protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000080;return p;}}
 protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.Clear(Color.FromArgb(27,40,60));g.FillRectangle(Brushes.LimeGreen,130,110,220,130);
   g.FillEllipse(Brushes.Orange,530+seq%7,370,100,100);
   g.DrawString("DeepDive    local capture check",Font,Brushes.White,15,18);
 }
 static int result=1;
 internal static int Measure(){

   var f=new CaptureBench(); f.ShowInTaskbar=false;f.FormBorderStyle=FormBorderStyle.None;f.StartPosition=FormStartPosition.Manual;
   f.Bounds=new Rectangle(18,Math.Max(10,Screen.PrimaryScreen.Bounds.Bottom-910),1600,900);
   var timer=new System.Windows.Forms.Timer{Interval=55};
   timer.Tick+=delegate{f.seq++;f.Invalidate();};timer.Start();
   f.Shown+=async delegate{
     var hwnd=f.Handle; Console.WriteLine("screen "+Screen.PrimaryScreen.Bounds+" form "+f.Bounds);
     try{
       await Task.Delay(180);
       await Task.Run(delegate{
         var t=CancellationToken.None;
         var startup=Stopwatch.StartNew();using(var session=new WindowShot.Session(hwnd)){
         var times=new System.Collections.Generic.List<double>();int count=21;
         for(int i=0;i<count;i++){
           var s=Stopwatch.StartNew();
           using(var small=session.Read(t,960))
           {
             if(small.Width!=960 || small.Height!=540 || small.GetPixel(120,100).G<150)
               throw new Exception("unexpected content "+small.Size+" "+small.GetPixel(120,100));
             if(i==0)Console.WriteLine("First frame including device: {0} ms",startup.ElapsedMilliseconds);
             if(i!=0)times.Add(s.Elapsed.TotalMilliseconds);
           }
           Thread.Sleep(65);
         }
         times.Sort();
         if(WindowShot.Created!=1)throw new Exception("multiple capture sessions");
         Console.WriteLine("20 warm frames: p50={0:F1} ms p95={1:F1} ms, one capture session",(times[9]+times[10])/2,times[18]);
         using(var c=new CancellationTokenSource()){
           c.Cancel();
           try{session.Read(c.Token,960);throw new Exception("cancelled read succeeded");}catch(OperationCanceledException){}
         }
         }
       });
       result=0;
     }catch(Exception ex){Console.WriteLine(ex.GetType().Name+" "+ex.Message+" "+ex.StackTrace.Split('\n')[0]);}
     finally{timer.Stop();f.Close();}
   };
   Application.Run(f);return result;
 }
}



}
