using System;
using System.Net;
using System.Windows.Forms;
using System.Threading;
using System.Reflection;
[assembly: AssemblyTitle("DeepDive · 游戏搭档")]
[assembly: AssemblyProduct("DeepDive")]
[assembly: AssemblyVersion("1.0.0.0")]
namespace DeepDive.Play
{
    internal static class Startup
    {
        [STAThread] static void Main()
        {
            bool first;
            using(var gate=new Mutex(true,@"Local\DeepDive_Pukey_Player_1",out first))
            {
                if(!first){MessageBox.Show("DeepDive 已在运行，请在任务栏选择「DeepDive · 游戏搭档」。","DeepDive");return;}
                GameWindow.SetProcessDpiAwarenessContext(new IntPtr(-4));
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                Application.Run(new Companion());
            }
        }
    }
}
