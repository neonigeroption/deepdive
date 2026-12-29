using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DeepDive
{
    internal sealed partial class OverlayForm
    {
        internal enum Intent { Ask, Guide, Act }
        private Intent _intent;
        private BoundWindow _window;
        private Screen _monitor;
        private bool _chosen;
        private string _partial="";
        private RichTextBox _reader;
        private CancellationTokenSource _cancel;
        private readonly List<Dictionary<string,object>> _memory=new List<Dictionary<string,object>>();
        private static readonly string[] Modes={"问答","指引","操作"};
        private readonly string[] Tips={"问问 DeepDive…","想找什么？我来指给你看","告诉我你想完成什么…"};
        private const int ToolY=78;
        private RectangleF TargetRect(){return new RectangleF(S(20),S(ToolY),S(272),S(38));}
        private RectangleF ModeRect(){return new RectangleF(S(299),S(ToolY),S(281),S(38));}
        private string TargetTitle {
            get{
                if(_window!=null)return _window.Caption;
                if(_monitor!=null)return "整个显示器  ·  "+_monitor.Bounds.Width+" × "+_monitor.Bounds.Height;
                return "仅文字  ·  不看屏幕";
            }
        }
        private void DrawToolbar(Graphics g)
        {
            RectangleF a=TargetRect(),b=ModeRect();
            foreach(var box in new RectangleF[]{a,b}){
                using(var shape=Gfx.RoundRect(box,S(19)))
                using(var fill=new SolidBrush(ColBg))
                using(var edge=new Pen(Color.FromArgb(30,255,255,255))){
                    g.FillPath(fill,shape);g.DrawPath(edge,shape);
                }
            }
            using(var pen=new Pen(_monitor!=null?Color.FromArgb(255,194,108):Color.FromArgb(122,179,255),S(1.5f))){
                pen.LineJoin=LineJoin.Round;
                float x=a.X+S(16),y=a.Y+S(12);
                g.DrawRectangle(pen,x,y,S(16),S(11));
                g.DrawLine(pen,x+S(4),y+S(15),x+S(12),y+S(15));
                g.DrawLines(pen,new PointF[]{new PointF(a.Right-S(26),y+S(5)),new PointF(a.Right-S(21),y+S(10)),new PointF(a.Right-S(16),y+S(5))});
            }
            using(var fmt=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            using(var fg=new SolidBrush(ColText)){
                g.DrawString(TargetTitle,_fontPillSmall,fg,new RectangleF(a.X+S(42),a.Y,a.Width-S(78),a.Height),fmt);
                fmt.Alignment=StringAlignment.Center;
                for(int i=0;i<3;i++){
                    float width=(b.Width-S(8))/3;
                    var r=new RectangleF(b.X+S(4)+width*i,b.Y+S(4),width,b.Height-S(8));
                    if((int)_intent==i){
                        using(var p=Gfx.RoundRect(r,r.Height/2))
                        using(var f=new LinearGradientBrush(r,Color.FromArgb(51,110,253),Color.FromArgb(87,78,229),10f))g.FillPath(f,p);
                    }
                    fg.Color=(int)_intent==i?Color.White:Color.FromArgb(191,198,213);
                    g.DrawString(Modes[i],_fontPillSmall,fg,r,fmt);
                }
            }
        }
        private bool HitToolbar(Point p)
        {
            if(TargetRect().Contains(p)){SelectScope();return true;}
            var r=ModeRect();if(!r.Contains(p))return false;
            SwitchIntent((Intent)Math.Max(0,Math.Min(2,(int)((p.X-r.X)*3/r.Width))));return true;
        }
        private void SwitchIntent(Intent intent)
        {
            if(_busy||_listening){System.Media.SystemSounds.Beep.Play();return;}
            _intent=intent; _hint.Text=Tips[(int)intent];
            _input.Focus();Invalidate();
        }
        private void ClearDialogue()
        {
            if(_busy)return;
            _partial="";lock(_memory)_memory.Clear();
            DismissOutput();RefreshReader();CursorCompanion.HideNow();
        }
        private void SetScope(BoundWindow w,Screen display,bool chosen)
        {
            if(_busy||_listening)return;
            if(!(_window==null?w==null:_window.Same(w)) || _monitor!=display){
                ClearDialogue();
                if(!chosen)_intent=Intent.Ask;
            }
            _window=w;_monitor=display;_chosen=chosen;
            if(_window==null && _monitor==null)_intent=Intent.Ask;
            if(_hint!=null)_hint.Text=Tips[(int)_intent];
            Invalidate();
        }
        private void BindForeground()
        {
            if(_busy||_listening||_chosen||_showMode)return;
            var previous=GetForegroundWindow();
            if(previous==Handle)return;
            var w=BoundWindow.Inspect(previous);
            SetScope(w,null,false);
        }
        internal void SelectScope()
        {
            if(_busy || _listening)return;
            var menu=new ContextMenuStrip {ShowCheckMargin=true,ShowImageMargin=false,Font=_fontCardLine,BackColor=Color.FromArgb(34,37,46),ForeColor=Color.White};
            menu.Renderer=new MenuSkin();
            Action<string,bool,Action> add=delegate(string caption,bool check,Action action){
                var it=new ToolStripMenuItem(caption.Replace("&","&&")){Checked=check,Padding=new Padding(8,5,8,5)};
                it.Click+=delegate{action();_input.Focus();};menu.Items.Add(it);
            };
            add("仅文字 · 不附画面",_chosen&&_window==null&&_monitor==null,delegate{SetScope(null,null,true);});
            add("唤醒时跟随前台窗口",!_chosen,delegate{SetScope(_window,null,false);});
            menu.Items.Add(new ToolStripSeparator());
            var windows=BoundWindow.List();
            foreach(var w in windows){
                var target=w;
                add(Trunc(w.Caption,42),_chosen&&w.Same(_window),delegate{SetScope(target,null,true);});
            }
            menu.Items.Add(new ToolStripSeparator());
            int i=0;
            foreach(var mon in Screen.AllScreens){
                var d=mon;
                add("整个显示器 "+(++i)+"   "+d.Bounds.Width+" × "+d.Bounds.Height,d.Equals(_monitor),delegate{SetScope(null,d,true);});
            }
            menu.Closed+=delegate{if(!IsDisposed && IsHandleCreated)BeginInvoke((Action)delegate{menu.Dispose();});else menu.Dispose();};
            menu.Show(this,new Point(S(20),S(ToolY+40)));
        }
        sealed class MenuSkin:ToolStripProfessionalRenderer
        {
            public MenuSkin(){RoundedEdges=false;}
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(Color.FromArgb(34,37,46));}
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
                if(e.Item.Selected)using(var b=new SolidBrush(Color.FromArgb(56,85,180)))e.Graphics.FillRectangle(b,new Rectangle(Point.Empty,e.Item.Size));
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){e.TextColor=Color.White;base.OnRenderItemText(e);}
        }

        private void SetupReader()
        {
            _reader=new RichTextBox{BackColor=ColBg,ForeColor=ColText,BorderStyle=BorderStyle.None,ReadOnly=true,
                TabStop=false,Visible=false,WordWrap=true,DetectUrls=false,ScrollBars=RichTextBoxScrollBars.Vertical,AccessibleName="DeepDive 对话记录"};
            Controls.Add(_reader);
        }
        private void LayoutReader()
        {
            if(_reader==null)return;
            _reader.Font=_fontCardLine;
            _reader.SetBounds(S(40),S(TRANSCRIPT_CARD_Y_DIP+40),S(520),S(TRANSCRIPT_MAX_H_DIP-55));
            _reader.Visible=_expanded;
            if(_expanded)RefreshReader();
        }
        private void RefreshReader()
        {
            if(_reader==null || _reader.IsDisposed || !_expanded)return;
            string log;lock(_transcriptLock)log=string.Join("\n\n",_transcript.ToArray());
            if(_partial.Length!=0)log+="\n\nDeepDive   "+_partial;
            if(_reader.Text==log)return;
            _reader.Text=log;_reader.SelectionStart=_reader.TextLength;_reader.ScrollToCaret();
        }
        private void RevealAnswer(string text,bool final,int revision)
        {
            if(IsDisposed || Superseded(revision))return;
            if(InvokeRequired){
                try{BeginInvoke((Action)delegate{RevealAnswer(text,final,revision);});}catch{}
                return;
            }
            if(final){_partial="";AddTranscript("DeepDive   "+text);}
            else _partial=text;
            if(!_expanded)SetExpanded(true);
            RefreshReader();
        }
        private void Remember(string question,string answer)
        {
            lock(_memory){
                _memory.Add(TextMessage("user",Trunc(question,1500)));
                _memory.Add(TextMessage("assistant",Trunc(answer,1800)));
                if(_memory.Count>12)_memory.RemoveRange(0,2);
            }
        }
        private void PaintHistory(Graphics g)
        {
            var card=TranscriptCardRect();
            using(var p=Gfx.RoundRect(card,S(18)))
            using(var b=new SolidBrush(ColBg))g.FillPath(b,p);
            using(var b=new SolidBrush(Color.FromArgb(149,183,255)))
                g.DrawString("DeepDive    /    "+Modes[(int)_intent],_fontCardHead,b,card.X+S(18),card.Y+S(10));
        }
    }
}
