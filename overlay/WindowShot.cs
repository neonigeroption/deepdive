using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace DeepDive
{
    // A reusable HWND-scoped capture. No screen copy and no desktop fallback.
    internal static class WindowShot
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface CaptureFactory
        {
            [PreserveSig] int CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr item);
            [PreserveSig] int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr item);
        }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr module, uint flags,
            IntPtr levels, uint count, uint version, out IntPtr device, out int feature, out IntPtr context);
        [DllImport("d3d11.dll")]
        static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr graphicsDevice);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT bounds);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out RECT bounds);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        static IDirect3DDevice CreateDevice()
        {
            IntPtr dev=IntPtr.Zero, dc=IntPtr.Zero, dx=IntPtr.Zero, rt=IntPtr.Zero;
            int feature;
            try
            {
                int hr=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out feature,out dc);
                if(hr<0) Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out feature,out dc));
                Guid iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev, ref iid, out dx));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dx, out rt));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(rt);
            }
            finally
            {
                if (rt != IntPtr.Zero) Marshal.Release(rt);
                if (dx != IntPtr.Zero) Marshal.Release(dx);
                if (dc != IntPtr.Zero) Marshal.Release(dc);
                if (dev != IntPtr.Zero) Marshal.Release(dev);
            }
        }

        static GraphicsCaptureItem GetItem(IntPtr hwnd)
        {
            var factory = (CaptureFactory)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var id = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            IntPtr value;
            Marshal.ThrowExceptionForHR(factory.CreateForWindow(hwnd, ref id, out value));
            try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(value); }
            finally { Marshal.Release(value); }
        }

        public static Rectangle Bounds(IntPtr hwnd)
        {
            RECT client;
            Point origin = new Point(0,0);
            if (!GetClientRect(hwnd, out client) || !ClientToScreen(hwnd, ref origin) || IsIconic(hwnd)
                || client.Right < 60 || client.Bottom < 40)
                throw new InvalidOperationException("目标已收起或未就绪，请先恢复窗口。");
            return new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        }

        static Rectangle Crop(IntPtr hwnd, Rectangle client, int w, int h)
        {
            if (client.Width == w && client.Height == h) return new Rectangle(0,0,w,h);
            RECT frame;
            if (DwmGetWindowAttribute(hwnd, 9, out frame, Marshal.SizeOf(typeof(RECT))) != 0 ||
                Math.Abs(frame.Right-frame.Left-w)>2 || Math.Abs(frame.Bottom-frame.Top-h)>2)
            {
                if (!GetWindowRect(hwnd, out frame) || Math.Abs(frame.Right-frame.Left-w)>2 || Math.Abs(frame.Bottom-frame.Top-h)>2)
                    throw new InvalidOperationException("目标尺寸正在变化，已放弃这一步。");
            }
            var rectangle = new Rectangle(client.X-frame.Left, client.Y-frame.Top, client.Width, client.Height);
            if (!new Rectangle(0,0,w,h).Contains(rectangle)) throw new InvalidOperationException("目标区域有变化，请稍后再试。");
            return rectangle;
        }

internal static int Created;
        // Sessions belong to a foreground user request, never to the lifetime of the app.
        // Keep only the newest GPU frame. No pixel readback while a model is responding.
        internal sealed class Session : IDisposable
        {
            readonly object frames=new object(), readers=new object();
            readonly IntPtr hwnd;
            IDirect3DDevice device;
            Direct3D11CaptureFramePool pool;
            GraphicsCaptureItem item;
            GraphicsCaptureSession session;
            Direct3D11CaptureFrame latest;
            byte[] bytes;
            Bitmap lastImage;
            Rectangle lastArea;
            int lastLimit;
            // WGC emits no frames while a static window is unchanged. A single
            // copy lives only in this session and is invalidated on any update.
            Bitmap Save(Bitmap b,Rectangle area,int limit){
                if(lastImage!=null)lastImage.Dispose();
                lastArea=area;lastLimit=limit;lastImage=b;
                return (Bitmap)b.Clone();
            }
            bool closed, failed;

            internal Session(IntPtr window)
            {
                hwnd=window;
                Bounds(hwnd);
                if(!GraphicsCaptureSession.IsSupported())
                    throw new InvalidOperationException("当前系统不支持独立窗口捕获。");
                try
                {
                    item=GetItem(hwnd);
                    var size=item.Size;
                    if(size.Width<1 || size.Height<1 || size.Width>8192 || size.Height>8192)
                        throw new InvalidOperationException("目标窗口尺寸不合适。");
                    device=CreateDevice();
                    pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,3,size);
                    session=pool.CreateCaptureSession(item);
                    session.IsCursorCaptureEnabled=false;
                    pool.FrameArrived+=Arrived;
                    item.Closed+=OnClosed;
                    session.StartCapture();
                    Interlocked.Increment(ref Created);
                }
                catch { Dispose(); throw; }
            }
            void OnClosed(GraphicsCaptureItem sender,object args)
            {
                lock(frames){ failed=true;Monitor.PulseAll(frames); }
            }
            void Arrived(Direct3D11CaptureFramePool sender,object args)
            {
                lock(frames)
                {
                    if(closed || failed)return;
                    try
                    {
                        var next=sender.TryGetNextFrame();
                        if(next==null)return;
                        var old=latest;
                        latest=next;

                        if(old!=null)old.Dispose();
                    }
                    catch { failed=true; }
                    Monitor.PulseAll(frames);
                }
            }
            Direct3D11CaptureFrame Fresh(CancellationToken token)
            {
                var wait=System.Diagnostics.Stopwatch.StartNew();
                lock(frames)
                {
                    while(true)
                    {
                        token.ThrowIfCancellationRequested();
                        if(closed || failed)throw new InvalidOperationException("目标窗口已关闭或捕获已中断。");
                        if(latest!=null)
                        {
                            var frame=latest;latest=null;
                            return frame;
                        }
                        if(lastImage!=null && wait.ElapsedMilliseconds>=48)return null;
                        if(wait.ElapsedMilliseconds>=1800)
                            throw new InvalidOperationException("目标没有可用的新画面，请恢复窗口后重试。");
                        Monitor.Wait(frames,24);
                    }
                }
            }
            internal Bitmap Read(CancellationToken token,int maxWidth=0)
            {
                lock(readers)
                {
                    var initial=Bounds(hwnd);
                    var received=Fresh(token);
                    if(received==null){
                        if(initial!=lastArea || lastLimit!=maxWidth)throw new InvalidOperationException("窗口刚刚变化，请重试。");
                        token.ThrowIfCancellationRequested();
                        return (Bitmap)lastImage.Clone();
                    }
                    using(var frame=received)
                    using(var image=SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token).GetAwaiter().GetResult())
                    {
                        token.ThrowIfCancellationRequested();
                        int w=image.PixelWidth,h=image.PixelHeight;
                        if(w!=frame.ContentSize.Width || h!=frame.ContentSize.Height || Bounds(hwnd)!=initial)
                            throw new InvalidOperationException("目标窗口刚刚移动或缩放，已暂停。");
                        var crop=Crop(hwnd,initial,w,h);
                        int length=checked(w*h*4);
                        if(bytes==null || bytes.Length!=length) bytes=new byte[length];
                        image.CopyToBuffer(bytes.AsBuffer());
                        var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
                        try
                        {
                            using(var surface=new Bitmap(w,h,w*4,PixelFormat.Format32bppRgb,pin.AddrOfPinnedObject()))
                            {
                                if(maxWidth<=0 || crop.Width<=maxWidth)return Save(surface.Clone(crop,PixelFormat.Format24bppRgb),initial,maxWidth);
                                int hh=(int)Math.Round((double)maxWidth*crop.Height/crop.Width);
                                var dst=new Bitmap(maxWidth,hh,PixelFormat.Format24bppRgb);
                                try
                                {
                                    using(var g=Graphics.FromImage(dst))
                                    {
                                        g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                                        g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                        g.DrawImage(surface,new Rectangle(0,0,maxWidth,hh),crop,GraphicsUnit.Pixel);
                                    }
                                    return Save(dst,initial,maxWidth);
                                }catch{dst.Dispose();throw;}
                            }
                        }
                        finally{pin.Free();}
                    }
                }
            }
            public void Dispose()
            {
                lock(frames)
                {
                    if(closed)return;
                    closed=true;Monitor.PulseAll(frames);
                }
                lock(readers)
                {
                    if(pool!=null)pool.FrameArrived-=Arrived;
                    if(item!=null)item.Closed-=OnClosed;
                    if(latest!=null){latest.Dispose();latest=null;}
                    if(session!=null)session.Dispose();
                    if(pool!=null)pool.Dispose();
                    if(device!=null)device.Dispose();
                    if(lastImage!=null){lastImage.Dispose();lastImage=null;}
                    bytes=null;item=null;
                }
            }
        }
        public static Bitmap Take(IntPtr hwnd,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            using(var s=new Session(hwnd))return s.Read(stop);
        }
    }
}
