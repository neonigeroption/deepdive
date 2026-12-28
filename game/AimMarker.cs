using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DeepDive.Play
{
    internal sealed class AimMarker : System.Windows.Forms.Form
    {
        private const int DurationMs = 800;
        private Point _from,_to;
        private int _travel;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Font _font;
        private readonly StringFormat _format;
        private readonly SolidBrush _bubbleBrush;
        private readonly LinearGradientBrush _arrowBrush;
        private readonly Pen _outlinePen;
        private DateTime _startedUtc;
        private bool _clicked, _disposed;

        public AimMarker()
        {
            AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            ControlBox = false; MinimizeBox = false; MaximizeBox = false; TabStop = false;
            Text = "DeepDive Aim Marker"; TransparencyKey = Color.Black; BackColor = Color.Black;
            ClientSize = new Size(160, 80); DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point);
            _format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            _arrowBrush = new LinearGradientBrush(new PointF(10f, 10f), new PointF(46f, 55f), Color.FromArgb(255, 68, 170, 255), Color.FromArgb(255, 142, 72, 255));
            _bubbleBrush = new SolidBrush(Color.FromArgb(255, 67, 84, 232));
            _outlinePen = new Pen(Color.White, 2.6f) { LineJoin = LineJoin.Round };
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += OnTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000020 | 0x00000080 | 0x00080000; return cp; }
        }

        public void PointAt(int x, int y, bool click)
        {
            if (_disposed) return;
            _startedUtc = DateTime.UtcNow; _clicked = click;
            _to = new Point(x - 10,y - 10);
            _from = Visible ? Location : new Point(_to.X-32,_to.Y+22);
            _travel = _to==_from ? 0 : 245;
            Location=_from;
            if (!Visible) Show();
            _timer.Stop(); _timer.Start(); Invalidate();
        }

        public void Dismiss()
        {
            if (_disposed) return;
            _timer.Stop(); Hide();
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_disposed) return;
            double ms=(DateTime.UtcNow-_startedUtc).TotalMilliseconds;
            double s=_travel==0?1:Math.Min(1,ms/_travel);
            s=s*s*(3-2*s);
            Location=new Point(_from.X+(int)Math.Round((_to.X-_from.X)*s),_from.Y+(int)Math.Round((_to.Y-_from.Y)*s));
            if (ms>=DurationMs) _timer.Stop();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_disposed) return;
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = TextRenderingHint.AntiAlias;
            float t = (float)Math.Max(0.0, Math.Min(1.0, (DateTime.UtcNow - _startedUtc).TotalMilliseconds / DurationMs));
            int alpha = (int)(225f * (1f - t));
            if (alpha > 0)
            {
                float r = 2.5f + 6f * t;
                using (Pen ring = new Pen(_clicked ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 132, 178, 255), _clicked ? 2.6f : 1.8f))
                    g.DrawEllipse(ring, 10f - r, 10f - r, r * 2f, r * 2f);
            }
            RectangleF box = new RectangleF(48f, 22f, 104f, 32f);
            using (GraphicsPath b = Rounded(box, 18f)) g.FillPath(_bubbleBrush, b);
            PointF[] tail = { new PointF(50f, 33f), new PointF(35f, 38f), new PointF(50f, 43f) };
            using (GraphicsPath tp = new GraphicsPath()) { tp.AddPolygon(tail); g.FillPath(_bubbleBrush, tp); }
            g.DrawString("DeepDive", _font, Brushes.White, box, _format);
            PointF[] arrow = { new PointF(10f, 10f), new PointF(15f, 44f), new PointF(24f, 35f), new PointF(35f, 55f), new PointF(42f, 50f), new PointF(31f, 30f), new PointF(46f, 27f) };
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddPolygon(arrow);
                g.FillPath(_arrowBrush, path);
                g.DrawPath(_outlinePen, path);
            }
        }

        private static GraphicsPath Rounded(RectangleF r, float d)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180f, 90f); p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f); p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true; _timer.Stop(); _timer.Tick -= OnTick; _timer.Dispose();
                _font.Dispose(); _format.Dispose(); _bubbleBrush.Dispose(); _arrowBrush.Dispose(); _outlinePen.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
