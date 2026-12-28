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

namespace DeepDive.Play
{
    // A one-shot, HWND-scoped capture. No screen copy and no desktop fallback.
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
                || client.Right < 320 || client.Bottom < 180)
                throw new InvalidOperationException("游戏已收起或未就绪，请先恢复窗口。");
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
                    throw new InvalidOperationException("游戏尺寸正在变化，已放弃这一步。");
            }
            var rectangle = new Rectangle(client.X-frame.Left, client.Y-frame.Top, client.Width, client.Height);
            if (!new Rectangle(0,0,w,h).Contains(rectangle)) throw new InvalidOperationException("游戏区域有变化，请稍后再试。");
            return rectangle;
        }

        public static Bitmap Take(IntPtr hwnd, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Rectangle initial = Bounds(hwnd);
            if (!GraphicsCaptureSession.IsSupported()) throw new InvalidOperationException("当前系统不支持独立窗口捕获。");
            GraphicsCaptureItem item=GetItem(hwnd);
            if (item.Size.Width<1 || item.Size.Height<1 || item.Size.Width>8192 || item.Size.Height>8192)
                throw new InvalidOperationException("游戏窗口尺寸不合适。");
            using (var device=CreateDevice())
            using (var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size))
            using (var session=pool.CreateCaptureSession(item))
            {
                session.IsCursorCaptureEnabled=false;
                session.StartCapture();
                Direct3D11CaptureFrame next=null;
                for (int i=0; i<150 && next==null; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    next=pool.TryGetNextFrame();
                    if (next==null) Thread.Sleep(14);
                }
                if (next==null) throw new InvalidOperationException("没有捕获到游戏画面，请将游戏恢复到窗口模式。");
                using (var frame=next)
                using (var image=SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(stop).GetAwaiter().GetResult())
                {
                    stop.ThrowIfCancellationRequested();
                    int w=image.PixelWidth, h=image.PixelHeight;
                    if (w!=frame.ContentSize.Width || h!=frame.ContentSize.Height || Bounds(hwnd)!=initial)
                        throw new InvalidOperationException("窗口刚刚移动或缩放，请重试。");
                    var crop = Crop(hwnd, initial, w, h);
                    byte[] data=new byte[checked(w*h*4)];
                    image.CopyToBuffer(data.AsBuffer());
                    using (var bitmap = new Bitmap(w,h,PixelFormat.Format32bppRgb))
                    {
                        BitmapData dst=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bitmap.PixelFormat);
                        try { Marshal.Copy(data,0,dst.Scan0,data.Length); }
                        finally { bitmap.UnlockBits(dst); }
                        return bitmap.Clone(crop,PixelFormat.Format24bppRgb);
                    }
                }
            }
        }
    }
}
