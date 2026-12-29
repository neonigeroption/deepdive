using System;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Windows.Forms;
[assembly: AssemblyTitle("DeepDive")]
[assembly: AssemblyProduct("DeepDive")]
[assembly: AssemblyVersion("0.9.0.0")]
namespace DeepDive
{
    internal static class Startup
    {
        const string Id=@"Local\DeepDive-09";
        static EventWaitHandle bar, picker;
        [STAThread] static int Main(string[] args)
        {
            if(args.Length==0)args=new string[]{"--overlay"};
            bool openPicker=args[0]=="--game" || args[0]=="--window";
            if(args.Length!=1 || (!openPicker && args[0]!="--overlay"))return Program.Main(args);
            bool created;
            using(var signalBar=new EventWaitHandle(false,EventResetMode.AutoReset,Id+"-bar"))
            using(var signalPicker=new EventWaitHandle(false,EventResetMode.AutoReset,Id+"-choose"))
            using(var instance=new Mutex(true,Id+"-main",out created)){
                if(!created){(openPicker?signalPicker:signalBar).Set();return 0;}
                bar=signalBar;picker=signalPicker;
                return Program.Main(args);
            }
        }
        internal static void Bind(OverlayForm host)
        {
            if(bar==null)return;
            var timer=new System.Windows.Forms.Timer{Interval=170};
            timer.Tick+=delegate{
                if(bar.WaitOne(0))host.ShowBar();
                if(picker.WaitOne(0)){ host.ShowBar();host.SelectScope(); }
            };
            host.FormClosed+=delegate{timer.Dispose();};
            timer.Start();
        }
    }
}
