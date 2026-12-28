using System;
using System.Drawing;

namespace DeepDive.Play
{
    internal sealed class Fingerprint
    {
        const int GW = 90, GH = 50, N = GW * GH;
        byte[] _y = new byte[N];
        short[] _u = new short[N], _v = new short[N];
        int _w, _h;
        bool _blank;

        public static Fingerprint Read(Bitmap b)
        {
            if (b == null) throw new ArgumentNullException("b");
            Fingerprint f = new Fingerprint();
            f._w = b.Width;
            f._h = b.Height;
            int sum = 0, lit = 0, k = 0;
            for (int gy = 0; gy < GH; gy++)
            {
                int py = (int)((gy + 0.5) * b.Height / GH);
                if (py >= b.Height) py = b.Height - 1;
                for (int gx = 0; gx < GW; gx++)
                {
                    int px = (int)((gx + 0.5) * b.Width / GW);
                    if (px >= b.Width) px = b.Width - 1;
                    Color c = b.GetPixel(px, py);
                    int y = (77 * c.R + 150 * c.G + 29 * c.B) >> 8;
                    f._y[k] = (byte)y;
                    f._u[k] = (short)(c.B - y);
                    f._v[k] = (short)(c.R - y);
                    sum += y;
                    if (y > 24) lit++;
                    k++;
                }
            }
            f._blank = sum <= N * 8 && lit <= N / 100;
            return f;
        }

        public double Difference(Fingerprint other)
        {
            if (other == null) throw new ArgumentNullException("other");
            int s = LightShift(this, other), changed = 0;
            for (int i = 0; i < N; i++) if (Changed(i, other, s)) changed++;
            return changed / (double)N;
        }

        public double Near(Fingerprint other, int pixelX, int pixelY)
        {
            if (other == null) throw new ArgumentNullException("other");
            int s = LightShift(this, other);
            int gx0 = Math.Min(GW - 1, Math.Max(0, (int)((long)pixelX * GW / _w)));
            int gy0 = Math.Min(GH - 1, Math.Max(0, (int)((long)pixelY * GH / _h)));
            int hit = 0, total = 0;
            for (int gy = Math.Max(0, gy0 - 2); gy <= Math.Min(GH - 1, gy0 + 2); gy++)
                for (int gx = Math.Max(0, gx0 - 2); gx <= Math.Min(GW - 1, gx0 + 2); gx++)
                { total++; if (Changed(gy * GW + gx, other, s)) hit++; }
            return hit / (double)total;
        }

        public bool IsBlank { get { return _blank; } }

        private static int LightShift(Fingerprint a, Fingerprint b)
        {
            int[] d = new int[N];
            for (int i = 0; i < N; i++) d[i] = a._y[i] - b._y[i];
            Array.Sort(d);
            int s = d[N / 2];
            return s > 24 || s < -24 ? 0 : s;
        }

        private bool Changed(int i, Fingerprint o, int s)
        {
            int dy = Math.Abs(_y[i] - o._y[i] - s);
            int du = Math.Abs(_u[i] - o._u[i]), dv = Math.Abs(_v[i] - o._v[i]);
            return dy > 32 || du > 28 || dv > 28;
        }
    }
}
