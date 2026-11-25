using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace ContinuousReader {
internal sealed class CaptureLayout {
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    internal Rectangle Desktop;
    internal string Signature;
    internal static CaptureLayout Read() {
        var desktop=new Rectangle(GetSystemMetrics(76),GetSystemMetrics(77),GetSystemMetrics(78),GetSystemMetrics(79));
        var monitors=DesktopCapture.Monitors(desktop);
        var bounds=new System.Collections.Generic.List<string>();
        foreach(var monitor in monitors) bounds.Add(Describe(monitor.Bounds));
        bounds.Sort(StringComparer.Ordinal);
        return new CaptureLayout {Desktop=desktop,Signature=string.Join(";",bounds)};
    }
    static string Describe(Rectangle area) {
        return string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3}",area.X,area.Y,area.Width,area.Height);
    }
}
internal static class OcrRegion {
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    internal static OcrRegionSettings FromSelection(Rectangle local,CaptureLayout layout) {
        if(!ScreenCoordinates.Usable(local) || !new Rectangle(Point.Empty,layout.Desktop.Size).Contains(local))
            throw new ArgumentException("识别区域无效，请重新框选。");
        return new OcrRegionSettings {X=local.X+layout.Desktop.X,Y=local.Y+layout.Desktop.Y,Width=local.Width,Height=local.Height,Layout=layout.Signature};
    }
    internal static Rectangle Resolve(OcrRegionSettings saved,CaptureLayout layout) {
        if(saved==null) return new Rectangle(Point.Empty,layout.Desktop.Size);
        if(!string.Equals(saved.Layout,layout.Signature,StringComparison.Ordinal) || saved.Width<8 || saved.Height<8 ||
            (long)saved.X<layout.Desktop.Left || (long)saved.Y<layout.Desktop.Top ||
            (long)saved.X+saved.Width>layout.Desktop.Right || (long)saved.Y+saved.Height>layout.Desktop.Bottom)
            throw new InvalidOperationException("已设区域不适用于当前显示器。请按 CapsLock+Shift+A 重新设定，也可在框选时按 Ctrl+A 选择全屏。");
        return new Rectangle(saved.X-layout.Desktop.X,saved.Y-layout.Desktop.Y,saved.Width,saved.Height);
    }
    internal static Bitmap Capture(OcrRegionSettings saved,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using(ScreenDpi.Enter()) {
            CaptureLayout layout=CaptureLayout.Read();
            Rectangle area=Resolve(saved,layout);
            // Commit a just-hidden selection overlay before acquiring a new frame.
            DwmFlush(); token.ThrowIfCancellationRequested();
            string backend;
            using(Bitmap desktop=DesktopCapture.Capture(layout.Desktop,out backend)) {
                token.ThrowIfCancellationRequested();
                CaptureLayout after=CaptureLayout.Read();
                if(after.Signature!=layout.Signature) throw new InvalidOperationException("显示器设置已改变，请重新识别。");
                ReaderLog.Write("ocr-direct backend="+backend+" mode="+(saved==null?"desktop":"fixed")+" area="+area+" desktop="+layout.Desktop);
                return desktop.Clone(area,PixelFormat.Format32bppRgb);
            }
        }
    }
}
// Owned by one MTA observation worker. Manual OCR keeps using OcrRegion.Capture.
internal sealed class ContinuousRegionCapture : IDisposable {
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    readonly OcrRegionSettings saved;
    readonly Func<CaptureLayout> readLayout;
    readonly Func<Rectangle,DesktopCapture.IRegionSession> open;
    readonly Func<IDisposable> enterDpi;
    readonly int ownerThread;
    DesktopCapture.IRegionSession session;
    bool disposed;
    internal ContinuousRegionCapture(OcrRegionSettings saved)
        :this(saved,CaptureLayout.Read,OpenCommittedRegion,delegate {return ScreenDpi.Enter();}) {}
    static DesktopCapture.IRegionSession OpenCommittedRegion(Rectangle area) {
        // The Q selection overlay has just hidden; its frame must not become the first subtitle.
        DwmFlush();return DesktopCapture.OpenRegion(area);
    }
    internal ContinuousRegionCapture(OcrRegionSettings saved,Func<CaptureLayout> readLayout,
        Func<Rectangle,DesktopCapture.IRegionSession> open,Func<IDisposable> enterDpi) {
        if(saved==null)throw new ArgumentNullException("saved","请先用 CapsLock+Shift+Q 框选自动识别区域。");
        this.saved=saved.Copy();this.readLayout=readLayout;this.open=open;this.enterDpi=enterDpi;
        ownerThread=Thread.CurrentThread.ManagedThreadId;
    }
    void CheckOwner() {
        if(Thread.CurrentThread.ManagedThreadId!=ownerThread)throw new InvalidOperationException("持续截图必须由同一个识别线程使用和释放。");
    }
    void ValidateLayout(CaptureLayout layout) {
        try {OcrRegion.Resolve(saved,layout);}
        catch(InvalidOperationException error) {throw new InvalidOperationException("自动识别区域不适用于当前显示器，请按 CapsLock+Shift+Q 重新框选。",error);}
    }
    internal Bitmap Capture(CancellationToken token) {
        CheckOwner();
        if(disposed)throw new ObjectDisposedException("ContinuousRegionCapture");
        token.ThrowIfCancellationRequested();
        using(enterDpi()) {
            CaptureLayout layout=readLayout();ValidateLayout(layout);
            if(session==null) {
                session=open(new Rectangle(saved.X,saved.Y,saved.Width,saved.Height));
                ReaderLog.Write("ocr-auto-capture-open backend="+session.Backend+" width="+saved.Width+" height="+saved.Height);
            }
            Bitmap image=session.Capture(token);
            try {
                token.ThrowIfCancellationRequested();ValidateLayout(readLayout());
                if(image.Width!=saved.Width || image.Height!=saved.Height)throw new InvalidOperationException("自动识别截图尺寸不符，请重新框选。");
                return image;
            } catch {image.Dispose();throw;}
        }
    }
    public void Dispose() {
        CheckOwner();if(disposed)return;disposed=true;
        if(session!=null) {session.Dispose();session=null;}
    }
}
}
