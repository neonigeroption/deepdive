using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DeepDive.Play
{
    internal static class Look
    {
        public static Color BG=Color.FromArgb(18,21,29), Panel=Color.FromArgb(29,34,47),
            Text=Color.FromArgb(241,244,251), Muted=Color.FromArgb(163,176,201),
            Blue=Color.FromArgb(89,105,244), Mint=Color.FromArgb(76,219,175),
            User=Color.FromArgb(49,62,139), Stop=Color.FromArgb(158,62,80), Line=Color.FromArgb(48,57,77);
        public static GraphicsPath Box(RectangleF r,float radius)
        {
            var p=new GraphicsPath();float d=Math.Min(Math.Min(r.Width,r.Height),2*radius);
            p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
            p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();
            return p;
        }
        public static void Fill(Graphics g,Rectangle r,int radius,Color color)
        {
            using(var path=Box(r,radius))using(var b=new SolidBrush(color))g.FillPath(b,path);
        }
        public static void Arrow(Graphics g,Rectangle r)
        {
            float x=r.X,y=r.Y,w=r.Width/32f;
            var points=new PointF[]{new PointF(x+3*w,y+2*w),new PointF(x+29*w,y+13*w),new PointF(x+18*w,y+17*w),new PointF(x+13*w,y+29*w)};
            using(var b=new LinearGradientBrush(r,Color.FromArgb(87,208,255),Color.FromArgb(119,84,255),55f))
            using(var pen=new Pen(Color.FromArgb(245,247,255),Math.Max(1,1.35f*w))){pen.LineJoin=LineJoin.Round;g.FillPolygon(b,points);g.DrawPolygon(pen,points);}
        }
    }

    internal sealed class Pill : Button
    {
        public Color FillColor=Look.Panel;
        public int R=12;
        public bool Accent;
        public Pill()
        {
            FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
            ForeColor=Look.Text; Cursor=Cursors.Hand;UseVisualStyleBackColor=false;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Parent.BackColor);var r=new Rectangle(0,0,Width-1,Height-1);
            var c=Enabled?FillColor:Color.FromArgb(31,36,48);
            if(Enabled && ClientRectangle.Contains(PointToClient(MousePosition)))c=ControlPaint.Light(c,.13f);
            if(Enabled && Accent){
                using(var p=Look.Box(r,R))using(var b=new LinearGradientBrush(r,c,Color.FromArgb(111,87,232),18f))g.FillPath(b,p);
            }else Look.Fill(g,r,R,c);
            TextRenderer.DrawText(g,Text,Font,r,Enabled?ForeColor:Look.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(r,-6,-5),Look.Text,c);
        }
    }
    internal sealed class Dialogue : Control
    {
        readonly string words;
        readonly bool user, note;
        readonly int pad;
        readonly Font small;
        readonly string signature;
        public Dialogue(string msg, bool isUser, bool isNote, int width, Font font, Font caption, int padding)
        {
            words=msg;user=isUser;note=isNote;pad=padding;small=caption;
            signature=(user?"我":"DeepDive")+"    "+DateTime.Now.ToString("HH:mm");
            Font=font;BackColor=Look.BG;Width=width;Margin=Padding.Empty;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            var size=TextRenderer.MeasureText(words,note?small:Font,new Size(width-pad*3,0),Flags);
            Height=note?size.Height+pad:small.Height+size.Height+pad*3;
        }
        const TextFormatFlags Flags=TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.TextBoxControl;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.Clear(Look.BG);g.SmoothingMode=SmoothingMode.AntiAlias;
            if(note){TextRenderer.DrawText(g,words,small,new Rectangle(pad,pad/3,Width-pad*2,Height),Look.Muted,Flags|TextFormatFlags.HorizontalCenter);return;}
            int top=small.Height+pad/3;
            int w=Math.Min(Width-pad,TextRenderer.MeasureText(words,Font,new Size(Width-pad*3,0),Flags).Width+pad*2);
            w=Math.Max(pad*6,w);int x=user?Width-w:0;
            TextRenderer.DrawText(g,signature,small,new Rectangle(0,0,Width,small.Height+3),user?Look.Muted:Color.FromArgb(155,172,255),
                TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|(user?TextFormatFlags.Right:TextFormatFlags.Left));
            Look.Fill(g,new Rectangle(x,top,w,Height-top-pad/2),pad,user?Look.User:Look.Panel);
            TextRenderer.DrawText(g,words,Font,new Rectangle(x+pad,top+pad,Math.Max(1,w-2*pad),Height-top-pad),Look.Text,Flags);
        }
    }
}
