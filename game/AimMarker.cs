using System;

namespace DeepDive.Play
{
    // Both surfaces use the same per-pixel layered window and the same STA timer.
    internal sealed class AimMarker : IDisposable
    {
        internal static int TravelMs
        {
            get {
                string speed=ConfigResolver.ReadSetting(ConfigResolver.SpeedFile());
                if(speed=="deliberate")return 235;
                if(speed=="balanced")return 160;
                return 115;
            }
        }
        internal bool Visible {get{lock(CursorCompanion.Sync)return CursorCompanion.Wanted;}}
        internal int X {get{lock(CursorCompanion.Sync)return (int)Math.Round(CursorCompanion.ToX);}}
        internal int Y {get{lock(CursorCompanion.Sync)return (int)Math.Round(CursorCompanion.ToY);}}
        internal void PointAt(int x,int y,bool confirmed)
        {
            if(!Visible){CursorCompanion.BeginRun(x,y);return;}
            if(X==x && Y==y)return;
            CursorCompanion.SlideMs=TravelMs;
            CursorCompanion.Point(x,y);
        }
        internal void Dismiss(){CursorCompanion.HideNow();}
        public void Dispose(){Dismiss();}
    }
}
