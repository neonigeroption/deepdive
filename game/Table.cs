using System;
using System.Drawing;
namespace DeepDive.Play
{
    internal static class Table
    {
        // In the cup view the three glass bottoms are around 70% of the
        // viewport height. At the card stage they are much higher.
        static int Bright(Bitmap b,double fx,double fy,double dx,double dy,bool red)
        {
            int n=0;
            for(int v=-8;v<=8;v++)for(int u=-6;u<=6;u++){
                var p=b.GetPixel((int)((fx+u*dx/6)*b.Width),(int)((fy+v*dy/8)*b.Height));
                if(red ? p.R>160 && p.G<67 && p.B<110 : p.R>210 && p.G>100 && p.B>139 && p.R>=p.G-10)n++;
            }
            return n;
        }
        internal static bool Cups(Bitmap b,out int hot)
        {
            hot=-1;int glasses=0;
            if(Math.Abs(b.Width/(double)b.Height-16.0/9)>.085)return false;
            for(int i=0;i<3;i++){
                double x=.5+.152*(i-1);
                if(Bright(b,x,.688,.028,.055,false)>80)glasses++;
                if(Bright(b,x,.475,.024,.066,true)>12)hot=i;
            }
            // Pink menu rows and bright intro frames used to pass a two-patch
            // brightness test. Require all glasses AND both dark gaps.
            if(glasses==3 && Bright(b,.425,.688,.026,.052,false)<20 &&
               Bright(b,.575,.688,.026,.052,false)<20)return true;
            hot=-1;
            return false;
        }
        internal static void Calibrate(Decision d, int width, int height,int selected)
        {
            int col=d.X<width*.424?0:d.X>width*.576?2:1;
            d.X=(int)(width*(.5+.152*(col-1))); d.Y=(int)(height*.67);
            d.Act=selected<0?(col==2?"right":"left") : col==selected?"enter":col<selected?"left":"right";
            d.Scene="table";
        }
    }
}
