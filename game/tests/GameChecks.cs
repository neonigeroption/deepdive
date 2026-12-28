using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DeepDive.Play
{
    internal static class GameChecks
    {
        static int checks;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);++checks;}
        static void Invalid(string json,bool chat)
        {
            try {Decision.Parse(json,960,540,chat);}
            catch(FormatException){++checks;return;}
            throw new Exception("unexpected action");
        }
        static void Logic()
        {
            const string json="{\"say\":\"ok\",\"scene\":\"table\",\"act\":\"right\",\"x\":521,\"y\":300,\"memo\":\"\"}";
            Check(Decision.Parse(json,960,540,false).Act=="right","normal direction");
            Invalid(json,true);Invalid(json.Replace("right","launch"),false);
            Invalid(json.Replace("521","960"),false);Invalid(json.Replace("521","1.3"),false);
            Invalid(json.Replace("table","unknown"),false);Invalid(json+json,false);
            Invalid(json.Replace("memo","shell"),false);
            Check(GameWindow.ToClient(959,539,960,540,new Rectangle(-700,300,1600,900))==new Point(1599,899),"negative monitor");
            var lines="data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"ignore\"}}]}\n"+
                "data: {\"choices\":[{\"delta\":{\"content\":\"先\"}}]}\n"+
                "data: {\"choices\":[{\"delta\":{\"content\":\"看牌\"}}]}\n"+
                "data: [DONE]\n";
            string first=null;
            Check(GoVision.ReadStream(new StringReader(lines),delegate(string text){if(first==null)first=text;},CancellationToken.None)=="先看牌" && first=="先","stream body only");
            using(var b=new Bitmap(960,540))
            using(var g=Graphics.FromImage(b))
            using(var pink=new SolidBrush(Color.FromArgb(244,10,72))){
                Check(Fingerprint.Read(b).IsBlank,"blank");
                g.Clear(Color.FromArgb(27,40,60));int hot;
                Check(!Table.Cups(b,out hot),"background");
                Check(Brain.VisualPlan(b,new Observation(),-1,-1)==null,"no false action");
                g.FillRectangle(pink,330,352,260,32);g.FillRectangle(pink,2,378,130,55);
                var pick=Brain.VisualPlan(b,new Observation(),-1,-1);
                Check(pick!=null && pick.Act=="right","move off reroll");
                g.FillRectangle(pink,835,380,120,50);
                Check(Brain.VisualPlan(b,new Observation(),-1,-1)==null,"ambiguous row");
                g.Clear(Color.Black);
                g.Clear(Color.White);
                Check(!Table.Cups(b,out hot),"no cups in bright splash");
                g.Clear(Color.Black);
                for(int n=0;n<2;n++)g.FillRectangle(Brushes.LightPink,312+n*146,338,46,55);
                Check(!Table.Cups(b,out hot),"no cups in dialog");
                g.FillRectangle(Brushes.LightPink,604,338,46,55);
                g.FillRectangle(pink,467,231,24,36);
                Check(Table.Cups(b,out hot) && hot==1,"selected center cup");
                for(int col=0;col<3;col++){
                    var d=Brain.VisualPlan(b,new Observation{Cups=true},hot,col);
                    Table.Calibrate(d,b.Width,b.Height,hot);
                    Check(d.Act==new[]{"left","enter","right"}[col],"navigate selected cup");
                }
            }
            using(var c=new CancellationTokenSource()){
                c.Cancel();
                try{new Brain().Execute(null,c.Token);throw new Exception("cancel ignored");}catch(OperationCanceledException){checks++;}
            }
            Check(!new Brain().Execute(new Observation{Cups=true,Pick=new Decision{Act="enter"}},CancellationToken.None,false),"manual cup veto");
            Console.WriteLine("Game checks passed: "+checks);
        }
        [STAThread] public static int Main(string[] args)
        {
            GameWindow.SetProcessDpiAwarenessContext(new IntPtr(-4));
            try{ Logic(); return args.Length==1 && args[0]=="--bench"?CaptureBench.Measure():0; }
            catch(Exception x){Console.Error.WriteLine(x.Message);return 1;}
        }
    }
}

// Opt-in. Only captures the synthetic window owned by this process.
namespace DeepDive.Play {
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
   GameWindow.SetProcessDpiAwarenessContext(new IntPtr(-4));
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
