using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace ContinuousReader {
// WGC reads the compositor's monitor surface before full-screen Magnifier.
// GDI/BitBlt and Desktop Duplication instead include its display transform.
internal static class DesktopCapture {
    internal const long MaximumPixels=40000000;
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int driverType,IntPtr software,uint flags,IntPtr levels,uint count,uint sdk,out IntPtr device,out uint level,out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device,[MarshalAs(UnmanagedType.IInspectable)] out object result);
    [DllImport("combase.dll")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text,int length,out IntPtr value);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr value,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out ItemInterop factory);
    [DllImport("user32",SetLastError=true)] static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,MonitorCallback callback,IntPtr data);
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    delegate bool MonitorCallback(IntPtr monitor,IntPtr dc,IntPtr rectangle,IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo {
        internal int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom;
        internal uint Flags;
    }
    internal sealed class Monitor {
        internal IntPtr Handle;
        internal Rectangle Bounds;
    }
    internal interface IRegionSession : IDisposable {
        Bitmap Capture(CancellationToken token);
        string Backend {get;}
    }
    [ComImport,Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ItemInterop {
        void CreateForWindow(IntPtr window,ref Guid iid,[MarshalAs(UnmanagedType.IInspectable)] out object result);
        void CreateForMonitor(IntPtr monitor,ref Guid iid,[MarshalAs(UnmanagedType.IInspectable)] out object result);
    }
    [ComImport,Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface SurfaceAccess {
        void GetInterface(ref Guid iid,out IntPtr result);
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void TextureDescription(IntPtr self,out TextureDesc desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTexture(IntPtr self,ref TextureDesc desc,IntPtr initialData,out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyResource(IntPtr self,IntPtr destination,IntPtr source);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapResource(IntPtr self,IntPtr resource,uint subresource,uint mapType,uint flags,out Mapped mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapResource(IntPtr self,IntPtr resource,uint subresource);
    [StructLayout(LayoutKind.Sequential)] struct TextureDesc {
        internal uint Width,Height,MipLevels,ArraySize,Format,SampleCount,SampleQuality,Usage,BindFlags,CpuAccess,MiscFlags;
    }
    [StructLayout(LayoutKind.Sequential)] struct Mapped { internal IntPtr Data; internal uint RowPitch,DepthPitch; }
    static T Method<T>(IntPtr instance,int index) where T:class {
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),index*IntPtr.Size),typeof(T)) as T;
    }
    static void Check(int result) { if(result<0) Marshal.ThrowExceptionForHR(result); }
    static void Release(ref IntPtr value) { if(value!=IntPtr.Zero) { Marshal.Release(value); value=IntPtr.Zero; } }
    internal static void Validate(Rectangle desktop) {
        if(desktop.Width<=0 || desktop.Height<=0 || (long)desktop.Width*desktop.Height>MaximumPixels)
            throw new InvalidOperationException("屏幕尺寸过大，暂时无法框选识字。请减少显示器或降低分辨率后重试。");
    }
    internal static List<Monitor> Monitors(Rectangle desktop) {
        Validate(desktop);
        var monitors=new List<Monitor>();
        bool invalid=false;
        MonitorCallback callback=delegate(IntPtr handle,IntPtr dc,IntPtr rectangle,IntPtr data) {
            var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
            if(!GetMonitorInfo(handle,ref info)) {invalid=true;return false;}
            Rectangle bounds=Rectangle.FromLTRB(info.Left,info.Top,info.Right,info.Bottom);
            if(!bounds.IsEmpty && bounds.IntersectsWith(desktop)) monitors.Add(new Monitor {Handle=handle,Bounds=bounds});
            return true;
        };
        if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,callback,IntPtr.Zero) || invalid || monitors.Count==0)
            throw new InvalidOperationException("无法获取显示器信息，请确认桌面已解锁后重试。");
        return monitors;
    }
    internal static Bitmap Capture(Rectangle desktop,out string backend) {
        Validate(desktop);
        try { Bitmap result=CaptureWindowsGraphics(desktop);backend="windows-graphics-capture";return result; }
        catch(Exception error) {
            if(!(error is TypeLoadException || error is EntryPointNotFoundException || error is DllNotFoundException || error is NotSupportedException || error is COMException)) throw;
            // Older Windows may lack WGC. Never silently return a zoomed viewport
            // when the system Magnifier is active; it loses text outside that view.
            Process[] magnifiers=Process.GetProcessesByName("Magnify");
            bool magnifierActive=magnifiers.Length!=0;
            foreach(Process process in magnifiers)process.Dispose();
            if(magnifierActive) throw new InvalidOperationException("系统无法取得放大前的完整桌面。请暂时关闭放大镜后重试，或使用 Windows 10 1903 及以上版本。",error);
            var image=new Bitmap(desktop.Width,desktop.Height,PixelFormat.Format32bppRgb);
            try {
                using(Graphics graphics=Graphics.FromImage(image))graphics.CopyFromScreen(desktop.Location,Point.Empty,desktop.Size,CopyPixelOperation.SourceCopy);
                backend="gdi-compatibility";return image;
            } catch {image.Dispose();throw;}
        }
    }
    internal static IRegionSession OpenRegion(Rectangle area) {
        Validate(area);
        try {return OpenWindowsRegion(area);}
        catch(Exception error) {
            if(!(error is TypeLoadException || error is EntryPointNotFoundException || error is DllNotFoundException || error is NotSupportedException || error is COMException)) throw;
            // The compatibility backend is chosen once, not retried on every OCR tick.
            EnsureUnmagnifiedCompatibility(error);
            return new GdiRegionSession(area);
        }
    }
    static void EnsureUnmagnifiedCompatibility(Exception error) {
        Process[] magnifiers=Process.GetProcessesByName("Magnify");bool active=magnifiers.Length!=0;
        foreach(Process process in magnifiers)process.Dispose();
        if(active)throw new InvalidOperationException("系统无法取得放大前的桌面。请关闭放大镜后重试，或使用支持 Windows Graphics Capture 的系统。",error);
    }
    sealed class GdiRegionSession : IRegionSession {
        readonly Rectangle area;bool disposed;
        internal GdiRegionSession(Rectangle area) {this.area=area;}
        public string Backend {get {return "gdi-compatibility";}}
        public Bitmap Capture(CancellationToken token) {
            if(disposed)throw new ObjectDisposedException("GdiRegionSession");
            token.ThrowIfCancellationRequested();EnsureUnmagnifiedCompatibility(null);
            var image=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
            try {
                using(Graphics graphics=Graphics.FromImage(image))graphics.CopyFromScreen(area.Location,Point.Empty,area.Size,CopyPixelOperation.SourceCopy);
                token.ThrowIfCancellationRequested();return image;
            } catch {image.Dispose();throw;}
        }
        public void Dispose() {disposed=true;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static IRegionSession OpenWindowsRegion(Rectangle area) {return new WindowsRegionSession(area);}
    // One graphics device and one persistent frame pool per intersecting monitor.
    // A frame callback only swaps the latest frame; all GPU copies stay on the OCR worker.
    sealed class WindowsRegionSession : IRegionSession {
        readonly Rectangle area;
        readonly List<MonitorStream> streams=new List<MonitorStream>();
        IntPtr device,context,dxgi,name;ItemInterop factory;IDirect3DDevice winDevice;
        bool disposed;
        internal WindowsRegionSession(Rectangle area) {
            this.area=area;
            try {
                if(!GraphicsCaptureSession.IsSupported())throw new NotSupportedException("系统不支持 Windows Graphics Capture。");
                uint level;int status=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context);
                if(status<0) {
                    Release(ref context);Release(ref device);
                    Check(D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context));
                }
                Guid iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");Check(Marshal.QueryInterface(device,ref iid,out dxgi));
                object projected;Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out projected));winDevice=(IDirect3DDevice)projected;
                const string className="Windows.Graphics.Capture.GraphicsCaptureItem";
                Check(WindowsCreateString(className,className.Length,out name));iid=typeof(ItemInterop).GUID;
                Check(RoGetActivationFactory(name,ref iid,out factory));
                foreach(Monitor monitor in Monitors(area))streams.Add(new MonitorStream(factory,winDevice,monitor,area));
            } catch {Dispose();throw;}
        }
        public string Backend {get {return "windows-graphics-capture-continuous";}}
        public Bitmap Capture(CancellationToken token) {
            if(disposed)throw new ObjectDisposedException("WindowsRegionSession");
            token.ThrowIfCancellationRequested();
            var image=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
            try {
                using(Graphics graphics=Graphics.FromImage(image)) {
                    graphics.Clear(Color.Black);
                    foreach(MonitorStream stream in streams) {
                        token.ThrowIfCancellationRequested();
                        using(Bitmap part=stream.Capture(device,context,token))
                            graphics.DrawImageUnscaled(part,stream.Intersection.Left-area.Left,stream.Intersection.Top-area.Top);
                    }
                }
                token.ThrowIfCancellationRequested();return image;
            } catch {image.Dispose();throw;}
        }
        public void Dispose() {
            if(disposed)return;disposed=true;
            foreach(MonitorStream stream in streams)stream.Dispose();streams.Clear();
            if(winDevice!=null) {winDevice.Dispose();winDevice=null;}
            if(factory!=null) {Marshal.ReleaseComObject(factory);factory=null;}
            if(name!=IntPtr.Zero) {WindowsDeleteString(name);name=IntPtr.Zero;}
            Release(ref dxgi);Release(ref context);Release(ref device);
        }
    }
    sealed class MonitorStream : IDisposable {
        readonly object gate=new object();
        readonly Monitor monitor;
        internal readonly Rectangle Intersection;
        GraphicsCaptureItem item;Direct3D11CaptureFramePool pool;GraphicsCaptureSession session;
        Direct3D11CaptureFrame latest;Bitmap previous;Exception failure;IntPtr staging;
        bool disposed,arrivedSubscribed,closedSubscribed;
        internal MonitorStream(ItemInterop factory,IDirect3DDevice device,Monitor monitor,Rectangle area) {
            this.monitor=monitor;Intersection=Rectangle.Intersect(monitor.Bounds,area);
            try {
                Guid iid=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");object value;
                factory.CreateForMonitor(monitor.Handle,ref iid,out value);item=(GraphicsCaptureItem)value;
                if(item.Size.Width!=monitor.Bounds.Width || item.Size.Height!=monitor.Bounds.Height)
                    throw new InvalidOperationException("显示器尺寸已改变，请重新框选。");
                pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,3,item.Size);
                session=pool.CreateCaptureSession(item);
                if(Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession","IsCursorCaptureEnabled"))DisableCursorCapture(session);
                pool.FrameArrived+=OnFrameArrived;arrivedSubscribed=true;
                item.Closed+=OnClosed;closedSubscribed=true;
                session.StartCapture();
            } catch {Dispose();throw;}
        }
        void OnClosed(GraphicsCaptureItem sender,object args) {
            lock(gate)if(!disposed)failure=new InvalidOperationException("捕获的显示器已关闭，请重新框选。");
        }
        void OnFrameArrived(Direct3D11CaptureFramePool sender,object args) {
            lock(gate) {
                if(disposed)return;
                Direct3D11CaptureFrame frame=null;
                try {
                    frame=sender.TryGetNextFrame();
                    if(frame==null)return;
                    Direct3D11CaptureFrame old=latest;latest=frame;frame=null;
                    if(old!=null)old.Dispose();
                } catch(Exception error) {failure=error;}
                finally {if(frame!=null)frame.Dispose();}
            }
        }
        internal Bitmap Capture(IntPtr device,IntPtr context,CancellationToken token) {
            Stopwatch wait=Stopwatch.StartNew();Direct3D11CaptureFrame frame=null;
            while(frame==null) {
                token.ThrowIfCancellationRequested();
                lock(gate) {
                    if(disposed)throw new ObjectDisposedException("MonitorStream");
                    if(failure!=null)throw new InvalidOperationException("持续截图失败，请重新框选。",failure);
                    frame=latest;latest=null;
                }
                // WGC need not emit another frame while the screen is unchanged.
                // Only reuse our last region pixels when there is no newer frame.
                if(frame==null && previous!=null)return previous.Clone(new Rectangle(Point.Empty,previous.Size),PixelFormat.Format32bppRgb);
                if(frame==null) {
                    if(wait.ElapsedMilliseconds>=4000)throw new TimeoutException("获取屏幕图像超时，请确认桌面已解锁后重试。");
                    if(token.WaitHandle.WaitOne(10))token.ThrowIfCancellationRequested();
                }
            }
            using(frame) {
                if(frame.ContentSize.Width!=monitor.Bounds.Width || frame.ContentSize.Height!=monitor.Bounds.Height)
                    throw new InvalidOperationException("显示器尺寸已改变，请重新框选。");
                var local=new Rectangle(Intersection.Left-monitor.Bounds.Left,Intersection.Top-monitor.Bounds.Top,Intersection.Width,Intersection.Height);
                Bitmap image;
                using(var surface=frame.Surface)image=CopySurfaceRegion(surface,device,context,monitor.Bounds.Size,local,ref staging);
                if(previous!=null)previous.Dispose();previous=image;
            }
            token.ThrowIfCancellationRequested();
            return previous.Clone(new Rectangle(Point.Empty,previous.Size),PixelFormat.Format32bppRgb);
        }
        public void Dispose() {
            lock(gate) {if(disposed)return;disposed=true;}
            if(arrivedSubscribed) {pool.FrameArrived-=OnFrameArrived;arrivedSubscribed=false;}
            if(closedSubscribed) {item.Closed-=OnClosed;closedSubscribed=false;}
            if(session!=null) {session.Dispose();session=null;}
            lock(gate) {if(latest!=null) {latest.Dispose();latest=null;}}
            if(pool!=null) {pool.Dispose();pool=null;}
            item=null;
            if(previous!=null) {previous.Dispose();previous=null;}
            Release(ref staging);
        }
    }
    static Bitmap CopySurfaceRegion(IDirect3DSurface surface,IntPtr device,IntPtr context,Size size,Rectangle area,ref IntPtr staging) {
        IntPtr texture=IntPtr.Zero;bool mapped=false;
        try {
            Guid iid=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");((SurfaceAccess)surface).GetInterface(ref iid,out texture);
            TextureDesc desc;Method<TextureDescription>(texture,10)(texture,out desc);
            if(desc.Width!=(uint)size.Width || desc.Height!=(uint)size.Height || (long)desc.Width*desc.Height>MaximumPixels || desc.Format!=87)
                throw new InvalidOperationException("当前屏幕图像格式或尺寸已改变，请重新框选。");
            if(staging==IntPtr.Zero) {
                desc.MipLevels=1;desc.ArraySize=1;desc.Usage=3;desc.BindFlags=0;desc.CpuAccess=0x20000;desc.MiscFlags=0;
                Check(Method<CreateTexture>(device,5)(device,ref desc,IntPtr.Zero,out staging));
            }
            Method<CopyResource>(context,47)(context,staging,texture);
            Mapped pixels;Check(Method<MapResource>(context,14)(context,staging,0,1,0,out pixels));mapped=true;
            if(pixels.Data==IntPtr.Zero || pixels.RowPitch<(uint)size.Width*4 || pixels.RowPitch>int.MaxValue)
                throw new InvalidOperationException("当前屏幕图像数据无效，请重新框选。");
            using(var view=new Bitmap(size.Width,size.Height,(int)pixels.RowPitch,PixelFormat.Format32bppRgb,pixels.Data))return view.Clone(area,PixelFormat.Format32bppRgb);
        } finally {
            if(mapped)Method<UnmapResource>(context,15)(context,staging,0);
            Release(ref texture);
        }
    }
    // Keep WinRT resolution here so older Windows can use the compatibility path.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Bitmap CaptureWindowsGraphics(Rectangle desktop) {
        if(!GraphicsCaptureSession.IsSupported())throw new NotSupportedException("系统不支持 Windows Graphics Capture。");
        List<Monitor> monitors=Monitors(desktop);
        IntPtr device=IntPtr.Zero,context=IntPtr.Zero,dxgi=IntPtr.Zero,name=IntPtr.Zero;
        ItemInterop factory=null;IDirect3DDevice winDevice=null;
        Bitmap result=null;
        try {
            uint level;
            int status=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context);
            if(status<0) {
                Release(ref context);Release(ref device);
                Check(D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context));
            }
            Guid iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");Check(Marshal.QueryInterface(device,ref iid,out dxgi));
            object projected;Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out projected));winDevice=(IDirect3DDevice)projected;
            string className="Windows.Graphics.Capture.GraphicsCaptureItem";Check(WindowsCreateString(className,className.Length,out name));
            iid=typeof(ItemInterop).GUID;Check(RoGetActivationFactory(name,ref iid,out factory));
            result=new Bitmap(desktop.Width,desktop.Height,PixelFormat.Format32bppRgb);
            Stopwatch deadline=Stopwatch.StartNew();
            using(Graphics graphics=Graphics.FromImage(result)) {
                graphics.Clear(Color.Black);
                foreach(Monitor monitor in monitors) {
                    using(Bitmap image=CaptureMonitor(factory,winDevice,device,context,monitor,deadline))
                        graphics.DrawImageUnscaled(image,monitor.Bounds.Left-desktop.Left,monitor.Bounds.Top-desktop.Top);
                }
            }
            Bitmap completed=result;result=null;return completed;
        } finally {
            if(result!=null)result.Dispose();
            if(winDevice!=null)winDevice.Dispose();
            if(factory!=null)Marshal.ReleaseComObject(factory);
            if(name!=IntPtr.Zero)WindowsDeleteString(name);
            Release(ref dxgi);Release(ref context);Release(ref device);
        }
    }
    static Bitmap CaptureMonitor(ItemInterop factory,IDirect3DDevice winDevice,IntPtr device,IntPtr context,Monitor monitor,Stopwatch deadline) {
        Guid iid=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");object value;
        factory.CreateForMonitor(monitor.Handle,ref iid,out value);
        var item=(GraphicsCaptureItem)value;
        if(item.Size.Width!=monitor.Bounds.Width || item.Size.Height!=monitor.Bounds.Height)
            throw new InvalidOperationException("显示器尺寸已改变，请重新框选。");
        using(var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(winDevice,DirectXPixelFormat.B8G8R8A8UIntNormalized,1,item.Size))
        using(var session=pool.CreateCaptureSession(item)) {
            // WGC includes the pointer by default. A frozen pointer would remain
            // under the selection crosshair and could also obscure OCR text.
            if(Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession","IsCursorCaptureEnabled"))
                DisableCursorCapture(session);
            session.StartCapture();
            Direct3D11CaptureFrame frame=null;
            while(frame==null) {
                if(deadline.ElapsedMilliseconds>=4000)throw new TimeoutException("获取屏幕图像超时，请确认桌面已解锁后重试。");
                frame=pool.TryGetNextFrame();if(frame==null)Thread.Sleep(10);
            }
            using(frame) {
                if(frame.ContentSize.Width!=monitor.Bounds.Width || frame.ContentSize.Height!=monitor.Bounds.Height)
                    throw new InvalidOperationException("显示器尺寸已改变，请重新框选。");
                using(var surface=frame.Surface)return CopySurface(surface,device,context,monitor.Bounds.Size);
            }
        }
    }
    // The cursor option was introduced in Windows 10 2004. Keep the setter out
    // of the caller's JIT path so the existing Windows 10 1903 capture still works.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void DisableCursorCapture(GraphicsCaptureSession session) {session.IsCursorCaptureEnabled=false;}
    static Bitmap CopySurface(IDirect3DSurface surface,IntPtr device,IntPtr context,Size size) {
        IntPtr texture=IntPtr.Zero,staging=IntPtr.Zero;bool mapped=false;
        try {
            Guid iid=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");((SurfaceAccess)surface).GetInterface(ref iid,out texture);
            // Native COM slots: Texture2D.GetDesc=10; Device.CreateTexture2D=5;
            // DeviceContext.CopyResource=47, Map=14, Unmap=15 (identical on x86/x64).
            TextureDesc desc;Method<TextureDescription>(texture,10)(texture,out desc);
            if(desc.Width<(uint)size.Width || desc.Height<(uint)size.Height || (long)desc.Width*desc.Height>MaximumPixels || desc.Format!=87)
                throw new InvalidOperationException("当前屏幕图像格式不受支持，请重新框选。");
            desc.MipLevels=1;desc.ArraySize=1;desc.Usage=3;desc.BindFlags=0;desc.CpuAccess=0x20000;desc.MiscFlags=0;
            Check(Method<CreateTexture>(device,5)(device,ref desc,IntPtr.Zero,out staging));Method<CopyResource>(context,47)(context,staging,texture);
            Mapped pixels;Check(Method<MapResource>(context,14)(context,staging,0,1,0,out pixels));mapped=true;
            if(pixels.Data==IntPtr.Zero || pixels.RowPitch<(uint)size.Width*4 || pixels.RowPitch>int.MaxValue)
                throw new InvalidOperationException("屏幕图像数据无效，请重新框选。");
            using(var view=new Bitmap((int)desc.Width,(int)desc.Height,(int)pixels.RowPitch,PixelFormat.Format32bppRgb,pixels.Data))
                return view.Clone(new Rectangle(Point.Empty,size),PixelFormat.Format32bppRgb);
        } finally {
            if(mapped)Method<UnmapResource>(context,15)(context,staging,0);
            Release(ref staging);Release(ref texture);
        }
    }
}
}
