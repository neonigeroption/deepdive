using System;
using System.IO;
using System.Net;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace DeepDive.Play
{
    internal sealed class Companion:Form
    {
        const int Hot=7701;
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr w,int id,uint mods,uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr w,int id);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr w,int m,IntPtr x,string s);
        [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern IntPtr Send(IntPtr w,int m,IntPtr x,IntPtr y);
        readonly Brain brain=new Brain();
        readonly AimMarker arrow=new AimMarker();
        readonly FlowLayoutPanel transcript=new FlowLayoutPanel();
        readonly TextBox box=new TextBox();
        readonly System.Windows.Forms.Timer watch=new System.Windows.Forms.Timer();
        readonly Font heading,body,small,em;
        readonly float scale;
        readonly int width,height;
        readonly Pill play,step,aim,send,cups;
        readonly Label status,detail,tip,model;
        CancellationTokenSource current;
        bool running,busy,registered,starting,shutting,pointing,autoCups=true,aligning;
        int epoch,steps;
        bool resumeAfterChat;
        GameWindow target;
        Point clientAim;
        Size sizeAtAim;
        DateTime aimUntil;
        string recent="";
        int countSame;
        Fingerprint last;

        int S(double v){return (int)Math.Round(v*scale);}
        Rectangle R(double x,double y,double w,double h){return new Rectangle(S(x),S(y),S(w),S(h));}
        Font Make(float n,FontStyle f){return new Font("Microsoft YaHei UI",n*scale,f,GraphicsUnit.Pixel);}
        Label Caption(string s,int x,int y,int w,int h,Font font,Color c){
            var label=new Label{Bounds=R(x,y,w,h),Text=s,AutoSize=false,AutoEllipsis=true,Font=font,ForeColor=c,BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
            Controls.Add(label);label.MouseDown+=Drag;return label;
        }
        Pill ButtonAt(string text,int x,int y,int w,int h,EventHandler click)
        {
            var p=new Pill{Bounds=R(x,y,w,h),Text=text,Font=em,R=S(11),AccessibleName=text};
            p.Click+=click;Controls.Add(p);return p;
        }
        void Drag(object sender,MouseEventArgs e)
        {
            if(e.Button==MouseButtons.Left){ReleaseCapture(); Send(Handle,0xA1,new IntPtr(2),IntPtr.Zero);}
        }
        public Companion(Action openBar=null)
        {
            AutoScaleMode=AutoScaleMode.None;
            var area=Screen.PrimaryScreen.WorkingArea;
            using(var g=Graphics.FromHwnd(IntPtr.Zero))scale=Math.Max(.85f,Math.Min(g.DpiX/96f,Math.Min(area.Height/635f,area.Width/430f)));
            width=402;height=Math.Min(682,(int)(area.Height/scale)-24);
            body=Make(14,FontStyle.Regular);small=Make(12,FontStyle.Regular);em=Make(14,FontStyle.Bold);heading=Make(19,FontStyle.Bold);
            Font=body;Text="DeepDive · 游戏搭档";BackColor=Look.BG;ForeColor=Look.Text;KeyPreview=true;
            DoubleBuffered=true;FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
            ClientSize=new Size(S(width),S(height)); Location=new Point(area.Right-Width-S(18),area.Top+(area.Height-Height)/2);
            using(var path=Look.Box(new RectangleF(0,0,Width,Height),S(18)))Region=new Region(path);
            MouseDown+=Drag;
            Caption("DeepDive",60,10,160,30,heading,Look.Text);
            model=Caption("DeepSeek V4.1 Flash   /   Go",60,37,226,20,small,Look.Muted);
            var mini=ButtonAt("−",310,15,32,32,delegate{WindowState=FormWindowState.Minimized;});
            var close=ButtonAt("×",350,15,32,32,delegate{Close();});
            if(openBar!=null) {
                var toBar=ButtonAt("悬浮条",242,16,65,31,delegate{openBar();});
                toBar.Font=small;
            }
            mini.Font=close.Font=heading;mini.FillColor=close.FillColor=Look.BG;
            mini.AccessibleName="最小化";close.AccessibleName="关闭";
            status=Caption("正在连接",34,72,205,24,em,Look.Mint);
            detail=Caption("酒鬼女神的酒诡",181,72,103,24,small,Look.Muted);detail.TextAlign=ContentAlignment.MiddleRight;
            cups=ButtonAt("自动选杯",293,71,91,27,delegate{
                if(busy)Stop("已暂停");
                if(!autoCups && MessageBox.Show(this,"选杯时会短暂对齐后台游戏窗口。请让鼠标暂时停稳。\n\n仅在本次运行允许游戏自动定位吗？","自动选杯",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                autoCups=!autoCups;cups.Text=autoCups?"自动选杯":"手动选杯";
                cups.ForeColor=autoCups?Color.FromArgb(255,192,91):Look.Mint;
                Notice(autoCups?"已允许后台自动对齐选杯。点「自动选杯」可关掉。":"到了选杯环节，我只指给你看。",false,true);
            }); cups.Font=small;cups.ForeColor=Look.Mint;
            transcript.BackColor=Look.BG;transcript.FlowDirection=FlowDirection.TopDown;transcript.WrapContents=false;
            transcript.AutoScroll=true;transcript.Bounds=R(18,110,369,height-300);transcript.TabStop=false;Controls.Add(transcript);
            tip=Caption("选中游戏，开始对话",21,height-181,365,24,small,Look.Muted);
            play=ButtonAt("让 AI 玩",18,height-148,161,42,Toggle);
            play.FillColor=Look.Blue;play.Accent=true;
            step=ButtonAt("走一步",188,height-148,93,42,delegate{Run(1,false);});
            aim=ButtonAt("指给我看",290,height-148,94,42,delegate{Run(1,true);});
            box.BorderStyle=BorderStyle.None;box.BackColor=Look.Panel;box.ForeColor=Look.Text;box.Font=body;box.MaxLength=800;
            box.Bounds=R(34,height-77,267,26);box.AccessibleName="和 DeepDive 聊天";box.TabIndex=0;box.ImeMode=ImeMode.On;Controls.Add(box);
            send=ButtonAt("发送",309,height-86,66,36,delegate{Submit();});send.FillColor=Look.User;
            box.KeyDown+=delegate(object s, KeyEventArgs e){if(e.KeyCode==Keys.Enter && !e.Alt){ e.SuppressKeyPress=true;Submit(); }};
            KeyDown+=delegate(object s,KeyEventArgs e){if(openBar!=null && e.Control && e.KeyCode==Keys.G){e.SuppressKeyPress=true;openBar();return;}if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;Stop("已暂停");}};
            FormClosing+=delegate{shutting=true;watch.Stop();Cancel();brain.Release();arrow.Dismiss();if(registered)UnregisterHotKey(Handle,Hot);};
            FormClosed+=delegate{arrow.Dispose();watch.Dispose();};
            Shown+=delegate{
                registered=RegisterHotKey(Handle,Hot,0x4003,0x78);
                SendMessage(box.Handle,0x1501,new IntPtr(1),"问问我，或告诉我下一步怎么玩");
                Notice("我可以帮你玩，也能只看画面聊两句。蓝色箭头是我的，你可以继续用自己的鼠标。",false,false);
                Notice("我会自己移动、选杯和确认。选杯时窗口会短暂对齐，想自己选可以点右上角。",false,false);
                Notice("仅在发问或代玩时，将游戏窗口和近期对话发给 DeepSeek。",false,true);
                RefreshGame();box.Focus();watch.Start();
            };
            watch.Interval=95;int tick=0;
            watch.Tick+=delegate{
                if(shutting || !Visible)return;
                if((++tick)%15==0 && !busy && !starting)RefreshGame();
                Track();
                if(busy && running && target!=null && GameWindow.GetForegroundWindow()==target.Handle)Stop("你已接手，AI 暂停");
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            Look.Arrow(g,R(18,18,34,34));
            using(var l=new Pen(Look.Line)){g.DrawLine(l,S(18),S(64),S(384),S(64));g.DrawLine(l,S(18),S(height-186),S(384),S(height-186));}
            using(var b=new SolidBrush(status==null?Look.Muted:status.ForeColor))g.FillEllipse(b,R(20,81,7,7));
            Look.Fill(g,R(18,height-94,366,52),S(15),Look.Panel);
            TextRenderer.DrawText(g,registered?"Ctrl + Alt + F9  全局暂停     ·     Enter 发送":"Esc 暂停     ·     Enter 发送",small,R(10,height-37,382,30),Look.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x0312 && m.WParam.ToInt32()==Hot){Stop("已全局暂停");return;}
            base.WndProc(ref m);
        }
        void Notice(string text,bool user=false,bool note=false)
        {
            if(shutting || String.IsNullOrWhiteSpace(text))return;
            var row=new Dialogue(text,user,note,transcript.Width-SystemInformation.VerticalScrollBarWidth-S(3),body,small,S(11));
            transcript.SuspendLayout();
            if(transcript.Controls.Count>=55){var old=transcript.Controls[0];transcript.Controls.Remove(old);old.Dispose();}
            transcript.Controls.Add(row);transcript.ResumeLayout(true);transcript.ScrollControlIntoView(row);
        }
        void State(string s, string line)
        {
            status.Text=s;status.ForeColor=busy?Color.FromArgb(150,173,255):(target==null?Look.Muted:Look.Mint);
            tip.Text=line;play.Text=busy?"暂停":(target==null?"打开游戏":steps==0?"让 AI 玩":"继续玩");
            play.Accent=!busy;play.FillColor=busy?Look.Stop:Look.Blue;play.Invalidate();
            aim.Enabled=step.Enabled=!busy && target!=null && !starting;play.Enabled=!starting;
            Invalidate();
        }
        void RefreshGame()
        {
            try{
                var g=GameWindow.Find();
                if(g!=null && target!=null && target.Id==g.Id && target.Handle==g.Handle && target.Birth==g.Birth)return;
                if(g==null && target==null && status.Text=="等待游戏")return;
                target=g; HideMarker();
                State(g==null?"等待游戏":"已连接 · 待命",g==null?"先聊两句，或选择游戏启动程序。":"你打字时，AI 只会操作后台的游戏窗口。");
            }catch(Exception x){target=null;State("连接暂停",x.Message);}
        }
        void HideMarker(){pointing=false;arrow.Dismiss();}
        void Track()
        {
            if(!pointing || aligning)return;
            if(DateTime.UtcNow>aimUntil || target==null){HideMarker();return;}
            try{
                Rectangle game=target.Client();
                if(game.Size!=sizeAtAim){HideMarker();return;}
                Point a=new Point(game.Left+clientAim.X,game.Top+clientAim.Y);
                var owner=GameWindow.GetAncestor(GameWindow.WindowFromPoint(a),2);
                if(owner!=target.Handle){arrow.Dismiss();return;}
                if(!arrow.Visible || arrow.X!=a.X || arrow.Y!=a.Y)
                    arrow.PointAt(a.X,a.Y,false);
            }catch{HideMarker();}
        }
        DateTime lastAim;
        void Mark(Observation o,bool confirm)
        {
            clientAim=o.ClientPoint;sizeAtAim=o.Rect.Size;lastAim=DateTime.UtcNow;pointing=true;
            aimUntil=lastAim.AddSeconds(running?45:15);
            var a=new Point(o.Rect.Left+clientAim.X,o.Rect.Top+clientAim.Y);
            arrow.PointAt(a.X,a.Y,confirm);
        }
        void Cancel()
        {
            ++epoch;var c=current;current=null;
            if(c!=null)c.Cancel();
            busy=running=aligning=false;
        }
        internal void ReturnToBar(){Stop("已切换至悬浮条");Hide();}
        void Stop(string reason)
        {
            Cancel();resumeAfterChat=false;brain.Release();HideMarker();State(reason,"可以继续聊天，或点「继续玩」接着来。");
        }
        async void Toggle(object sender,EventArgs e)
        {
            if(busy){Stop("已暂停");return;}
            if(starting)return;
            RefreshGame();
            if(target!=null){Run(24,false);return;}
            if(starting)return;
            starting=true;State("正在启动","等待酒馆窗口就绪…");
            try{
                if(!GameWindow.Installed){
                    using(var pick=new OpenFileDialog()){
                        pick.Title="选择游戏启动程序";pick.Filter=GameWindow.RootName+"|"+GameWindow.RootName+".exe";
                        if(pick.ShowDialog(this)!=DialogResult.OK)return;
                        GameWindow.Configure(pick.FileName);
                    }
                }
                if(!File.Exists(GameWindow.NavigationPath)){
                    Directory.CreateDirectory(Path.GetDirectoryName(GameWindow.NavigationPath));
                    using(var f=new FileStream(GameWindow.NavigationPath,FileMode.CreateNew,FileAccess.Write))
                    using(var w=new StreamWriter(f))w.Write(GameWindow.NavigationConfig);
                }
                if(!GameWindow.SeparatePointer)throw new InvalidOperationException("已有其他导航配置，已保留原文件。");
                var area=Screen.FromControl(this).WorkingArea;
                int w0=1600;
                int h0=w0*9/16;
                GameWindow.Launch(w0,h0,area.Left+S(18),area.Top+Math.Max(S(50),(area.Height-h0)/2));
                for(int i=0;i<65 && !shutting;i++){
                    await Task.Delay(280);if(shutting)return;var g=GameWindow.Find();if(g==null)continue;
                    await Task.Delay(1000);
                    if(!shutting) await Task.Run(delegate{g.YieldAfterLaunch();});
                    break;
                }
            }catch(Exception x){Notice(x.Message);}
            finally{if(!shutting){starting=false;State("正在连接","等待窗口…");RefreshGame();}}
        }
        async void Submit()
        {
            string s=box.Text.Trim();if(s.Length==0 || shutting || starting)return;
            box.Clear();box.Focus();Notice(s,true);
            if(s=="暂停" || s=="停" || s=="停止" || s=="停下" || s=="/stop"){Stop("已暂停");return;}
            if(s=="继续" || s=="开始玩" || s=="继续玩" || s=="你来玩" || s=="开始代玩"){Run(24,false);return;}
            bool resume=running || resumeAfterChat; resumeAfterChat=resume; brain.ClearIntent();
            Cancel();var c=new CancellationTokenSource();current=c;int id=epoch;busy=true;
            State("正在回复","先听你说，再决定下一步。");
            try{
                var game=target;
                var started=Stopwatch.StartNew();
                var ct=c.Token;
                IProgress<string> partial=new Progress<string>(delegate(string words){
                    if(id!=epoch || shutting || !busy)return;
                    string text=words.Replace("\n"," ").Replace("\r","");
                    tip.Text=text.Length>24?"…"+text.Substring(text.Length-24):text;
                });
                var msg=await Task.Run(delegate{return brain.Talk(game,s,ct,partial.Report);});
                if(id!=epoch || shutting)return;
                brain.Add("玩家："+s);brain.Add("我回复："+msg);Notice(msg);
                busy=false;current=null;
                resumeAfterChat=false;
                if(resume)Run(24,false,false);else{brain.Release();State("已回复","用时 "+(started.Elapsed.TotalSeconds).ToString("0.0")+" 秒    ·    未操作游戏");}
            }catch(Exception x){if(id==epoch && !shutting){Stop("回复暂停");Notice(x.Message);}}
            finally{c.Dispose();}
        }
        async void Run(int limit,bool pointOnly,bool reveal=true)
        {
            if(shutting||starting)return;
            Cancel();resumeAfterChat=false;RefreshGame();if(target==null){brain.Release();Notice("先打开游戏，等画面出现后再试。");return;}
            var c=new CancellationTokenSource();current=c;var t=c.Token;var game=target;int id=epoch;
            running=!pointOnly;busy=true;last=null;recent="";countSame=0;
            string end="这段已结束";string line="可以询问理由、给建议或继续玩。";
            try{
                if(reveal){
                    bool visible=false;
                    try{var r=game.Client();visible=GameWindow.GetAncestor(GameWindow.WindowFromPoint(new Point(r.Left+r.Width/2,r.Top+r.Height/2)),2)==game.Handle;}catch{}
                    if(!visible){game.Reveal();await Task.Delay(90,t);}
                }
                var board=game.Client();
                if(!pointing){
                    clientAim=new Point(board.Width/2,board.Height/2);sizeAtAim=board.Size;
                    lastAim=DateTime.UtcNow;aimUntil=lastAim.AddSeconds(40);pointing=true;Track();
                }
                int skips=0;
                for(int i=0;i<limit;i++){
                    State(pointOnly?"正在找位置":"正在看游戏","只看游戏窗口    ·    "+(i+1)+" / "+limit+"    ·    可随时打字");
                    var o=await Task.Run(delegate{return brain.Think(game,t,pointOnly);});
                    if(id!=epoch || shutting)return;
                    var d=o.Pick;
                    if(o.Input || (pointOnly && d.X>0 && d.Y>0))Mark(o,false);
                    if(pointOnly){if(!o.Input && (d.X<=0 || d.Y<=0))HideMarker();Notice(d.Say);end=pointing?"已标出建议":"等你决定";line=pointing?"独立指针显示 15 秒，没有执行这一步。":"暂时没有合适的目标，没有出手。";break;}
                    if(o.Cups && !autoCups){
                        Notice(d.Say);
                        Notice("现在请你选杯。选好后点继续玩，或切换右上角的选杯方式。",false,true);
                        end="等你选杯";line="已保护系统鼠标，AI 没有移动或点击它。";break;
                    }
                    if(d.Act=="ask"){Notice(d.Say);end="等你决定";break;}
                    if(!o.Input){
                        if(++skips>=3 || limit==1){Notice(d.Say);end="等画面稳定";break;}
                        await Task.Delay(380,t);continue;
                    }
                    if(recent==d.Act && last!=null && o.Print.Difference(last)<.06)countSame++;else countSame=0;
                    if(countSame>=2){Notice("已经试了两次，画面没有明显变化。先停在这里。");end="等你接手";break;}
                    recent=d.Act;last=o.Print;
                    State("准备"+o.Caption,"目标 "+d.X+" , "+d.Y+"    ·    "+o.Width+" × "+o.Height);
                    await Task.Delay(AimMarker.TravelMs,t);
                    bool allowCup=autoCups;
                    aligning=o.Cups; bool emitted;
                    try{emitted=await Task.Run(delegate{return brain.Execute(o,t,allowCup);});}
                    finally{if(id==epoch)aligning=false;}
                    if(id!=epoch || shutting)return;
                    if(!emitted){
                        if(++skips>=3 || limit==1){Notice("游戏画面变了，这一步已取消。");end="画面已变化";break;}
                        await Task.Delay(145,t);continue;
                    }
                    skips=0;steps++;Mark(o,true);Notice(d.Say);
                    State("已发出"+o.Caption,"第 "+steps+" 步    ·    "+o.Caption+"    ·    等待游戏响应");
                    if(i+1<limit)await Task.Run(delegate{brain.Settle(o,t);});
                    if(limit>1 && i==limit-1){end="本段已暂停";line="这一段已到上限，点击继续玩可再来一段。";}
                }
            }
            catch(OperationCanceledException){return;}
            catch(Exception x){if(id==epoch && !shutting){Notice(x.Message);end="已暂停";line="这一轮不会自动重试。";}}
            finally{
                if(id==epoch && !shutting){busy=running=aligning=false;current=null;brain.Release();aimUntil=DateTime.UtcNow.AddSeconds(15);State(end,line);}
                c.Dispose();
            }
        }
    }
}

