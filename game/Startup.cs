using System;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Windows.Forms;
[assembly: AssemblyTitle("DeepDive")]
[assembly: AssemblyProduct("DeepDive")]
[assembly: AssemblyVersion("0.8.0.0")]
namespace DeepDive.Play
{
    internal static class Startup
    {
        const string Id=@"Local\DeepDive-08";
        static EventWaitHandle bar, game;
        [STAThread] static int Main(string[] args)
        {
            bool launchGame=Array.IndexOf(args,"--game")>=0 ||
                (args.Length==0 && Path.GetFileNameWithoutExtension(Application.ExecutablePath).Equals("DeepDive.Game",StringComparison.OrdinalIgnoreCase));
            if(args.Length==0)args=new string[]{launchGame?"--game":"--overlay"};
            // Single-instance routing only applies to the interactive entry points.
            if(args.Length!=1 || (args[0]!="--game" && args[0]!="--overlay"))return Program.Main(args);
            bool created;
            using(var signalBar=new EventWaitHandle(false,EventResetMode.AutoReset,Id+"-bar"))
            using(var signalGame=new EventWaitHandle(false,EventResetMode.AutoReset,Id+"-game"))
            using(var instance=new Mutex(true,Id+"-main",out created)){
                if(!created){(launchGame?signalGame:signalBar).Set();return 0;}
                bar=signalBar;game=signalGame;
                return Program.Main(args);
            }
        }
        internal static void Bind(OverlayForm host)
        {
            if(bar==null)return;
            var timer=new System.Windows.Forms.Timer{Interval=170};
            timer.Tick+=delegate{
                if(bar.WaitOne(0))host.ShowBar();
                if(game.WaitOne(0))host.OpenGame();
            };
            host.FormClosed+=delegate{timer.Dispose();};
            timer.Start();
        }
    }
}
