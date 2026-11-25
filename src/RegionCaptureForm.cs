using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ContinuousReader {
internal static class ScreenCoordinates {
    internal static Rectangle Selection(Point start,Point end,Size bounds) {
        int x1=Math.Max(0,Math.Min(bounds.Width,start.X)),x2=Math.Max(0,Math.Min(bounds.Width,end.X));
        int y1=Math.Max(0,Math.Min(bounds.Height,start.Y)),y2=Math.Max(0,Math.Min(bounds.Height,end.Y));
        return Rectangle.FromLTRB(Math.Min(x1,x2),Math.Min(y1,y2),Math.Max(x1,x2),Math.Max(y1,y2));
    }
    internal static bool Usable(Rectangle area) { return area.Width>=8 && area.Height>=8; }

    internal static void DragDamage(Point anchor,Point previous,Point next,Action<Rectangle> invalidate) {
        // Move the horizontal coordinate first, then the vertical one. This also covers
        // a reversal across the anchor without repainting the unchanged selection interior.
        if(previous.X!=next.X)
            invalidate(BorderStrip(previous.X,anchor.Y,next.X,previous.Y));
        if(previous.Y!=next.Y)
            invalidate(BorderStrip(anchor.X,previous.Y,next.X,next.Y));
    }
    static Rectangle BorderStrip(int x1,int y1,int x2,int y2) {
        return Rectangle.FromLTRB(Math.Min(x1,x2)-2,Math.Min(y1,y2)-2,Math.Max(x1,x2)+3,Math.Max(y1,y2)+3);
    }
}

internal sealed class ScreenDpi : IDisposable {
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    readonly IntPtr previous;
    ScreenDpi(IntPtr previous) { this.previous=previous; }
    internal static ScreenDpi Enter() {
        // Only the capture window uses physical pixels; preserve the established main UI scale.
        IntPtr previous;
        try { previous=SetThreadDpiAwarenessContext(new IntPtr(-4)); }
        catch(EntryPointNotFoundException) { throw new InvalidOperationException("框选识字需要 Windows 10 或 Windows 11。"); }
        if(previous==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),"无法初始化屏幕坐标。");
        return new ScreenDpi(previous);
    }
    public void Dispose() { SetThreadDpiAwarenessContext(previous); }
}

internal static class CaptureHint {
    internal const int SlideMilliseconds=270;

    internal static int SlideY(int from,int to,double progress) {
        double t=Math.Max(0,Math.Min(1,progress));
        double eased=t*t*(3-2*t);
        return from+(int)Math.Round((to-from)*eased);
    }

    internal static Rectangle Place(Rectangle work,Size card,Point pointer,Rectangle previous,int inset) {
        int x=work.Left+Math.Min(inset,Math.Max(0,(work.Width-card.Width)/2));
        int marginY=Math.Min(inset,Math.Max(0,(work.Height-card.Height)/2));
        var top=new Rectangle(x,work.Top+marginY,card.Width,card.Height);
        var bottom=new Rectangle(x,work.Bottom-marginY-card.Height,card.Width,card.Height);
        bool nearTop=Rectangle.Inflate(top,inset,inset).Contains(pointer);
        bool nearBottom=Rectangle.Inflate(bottom,inset,inset).Contains(pointer);
        // Retain the current corner until the pointer approaches it.
        if(nearTop!=nearBottom) return nearTop?bottom:top;
        return previous==bottom?bottom:top;
    }

    internal static Bitmap Render(string title,string detail,float scale,int maxWidth,string extra=null) {
        int padX=(int)Math.Ceiling(13*scale),padY=(int)Math.Ceiling(8*scale),gap=(int)Math.Ceiling(2*scale);
        using(var heading=new Font("Microsoft YaHei UI",16*scale,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var caption=new Font("Microsoft YaHei UI",13*scale,GraphicsUnit.Pixel))
        using(var format=new StringFormat(StringFormat.GenericTypographic))
        using(var measure=Graphics.FromHwnd(IntPtr.Zero)) {
            format.FormatFlags|=StringFormatFlags.NoWrap;
            format.Trimming=StringTrimming.EllipsisCharacter;
            measure.PageUnit=GraphicsUnit.Pixel;
            float textWidth=Math.Max(measure.MeasureString(title,heading,PointF.Empty,format).Width,
                measure.MeasureString(detail,caption,PointF.Empty,format).Width);
            if(extra!=null) textWidth=Math.Max(textWidth,measure.MeasureString(extra,caption,PointF.Empty,format).Width);
            int line1=(int)Math.Ceiling(heading.GetHeight(measure)),line2=(int)Math.Ceiling(caption.GetHeight(measure));
            int width=Math.Max(1,Math.Min(maxWidth,(int)Math.Ceiling(textWidth)+2*padX+2));
            int height=2*padY+line1+gap+line2+(extra==null?0:gap+line2);
            var image=new Bitmap(width,height,PixelFormat.Format32bppPArgb);
            try {
                using(var g=Graphics.FromImage(image))
                using(var outline=new GraphicsPath())
                using(var fill=new SolidBrush(Color.FromArgb(246,32,39,49)))
                using(var edge=new Pen(Color.FromArgb(160,103,118,134),Math.Max(1,scale)))
                using(var ink=new SolidBrush(Color.FromArgb(246,248,250)))
                using(var muted=new SolidBrush(Color.FromArgb(199,210,222))) {
                    g.PageUnit=GraphicsUnit.Pixel;
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    float inset=edge.Width/2+0.5f;
                    float right=width-inset,bottom=height-inset;
                    float diameter=Math.Min(15*scale,Math.Min(right-inset,bottom-inset));
                    if(diameter<=0) return image;
                    outline.AddArc(inset,inset,diameter,diameter,180,90);
                    outline.AddArc(right-diameter,inset,diameter,diameter,270,90);
                    outline.AddArc(right-diameter,bottom-diameter,diameter,diameter,0,90);
                    outline.AddArc(inset,bottom-diameter,diameter,diameter,90,90);
                    outline.CloseFigure();
                    g.FillPath(fill,outline);
                    g.DrawPath(edge,outline);
                    int contentWidth=Math.Max(1,width-2*padX);
                    g.DrawString(title,heading,ink,new Rectangle(padX,padY,contentWidth,line1),format);
                    g.DrawString(detail,caption,muted,new Rectangle(padX,padY+line1+gap,contentWidth,line2),format);
                    if(extra!=null) g.DrawString(extra,caption,muted,new Rectangle(padX,padY+line1+2*gap+line2,contentWidth,line2),format);
                }
                return image;
            } catch {image.Dispose();throw;}
        }
    }
}

internal sealed class RegionCaptureForm : Form {
    readonly Bitmap background;
    readonly Rectangle desktop;
    readonly IntPtr previousWindow;
    readonly Action<Bitmap> completed;
    readonly Action<OcrRegionSettings> regionCompleted;
    readonly Action selectFullScreen;
    readonly CaptureLayout captureLayout;
    readonly string hintTitle,hintDetail;
    readonly Timer focusCheck=new Timer {Interval=150};
    readonly Timer hintTimer=new Timer {Interval=15};
    readonly Stopwatch hintClock=new Stopwatch();
    readonly Region pendingPaint=new Region(Rectangle.Empty);
    BufferedGraphics frame;
    Rectangle hint,hintTarget,hintWork;
    Bitmap hintCard;
    IntPtr hintMonitor;
    int hintInset,hintStartY,hintDuration;
    Point start,current;
    bool dragging,finished;
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("shcore")] static extern int GetScaleFactorForMonitor(IntPtr monitor,out int scale);
    [DllImport("user32")] static extern IntPtr MonitorFromPoint(Point point,uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo {
        internal int Size;
        internal int Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom;
        internal uint Flags;
    }

    internal RegionCaptureForm(Action<Bitmap> completed):this(completed,null) {}
    internal RegionCaptureForm(Action<Bitmap> completed,Action<OcrRegionSettings> regionCompleted):this(completed,regionCompleted,false) {}
    internal RegionCaptureForm(Action<Bitmap> completed,Action<OcrRegionSettings> regionCompleted,bool automatic,Action selectFullScreen=null) {
        this.completed=completed;
        this.regionCompleted=regionCompleted;
        this.selectFullScreen=automatic?null:selectFullScreen;
        previousWindow=Native.GetForegroundWindow();
        captureLayout=CaptureLayout.Read(); desktop=captureLayout.Desktop;
        string backend;
        background=DesktopCapture.Capture(desktop,out backend);
        ReaderLog.Write("ocr-capture backend="+backend+" desktop="+desktop);
        Text=automatic?"自动朗读 · 松开鼠标设定字幕区域":regionCompleted==null?"框选识字 · 松开鼠标即朗读":"设定识别区域 · 松开鼠标即保存";
        FormBorderStyle=FormBorderStyle.None; AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.Manual; Bounds=desktop;
        ShowInTaskbar=false; TopMost=true; KeyPreview=true; Cursor=Cursors.Cross;
        // The retained frame supplies double buffering for the whole drag.
        SetStyle(ControlStyles.Opaque,true);
        hintTitle=automatic?"拖动设定字幕区域":regionCompleted==null?"拖动框选，松开朗读":"拖动设定识别区域";
        hintDetail=automatic?"CapsLock+Q 开始  ·  Esc 或右键取消":regionCompleted==null?"Esc 或右键取消":"CapsLock+A 朗读  ·  Esc 或右键取消";
        AccessibleName=regionCompleted==null?"框选识字：拖动鼠标选择文字区域，松开自动朗读；Esc 或右键取消。":"设定识别区域：松开只记住区域，不识别或朗读；Esc 或右键取消，保留原区域。";
        if(automatic) AccessibleName="自动朗读区域：松开鼠标设定区域，再按 CapsLock+Q 开始朗读；Esc 或右键取消，保留原状态。";
        if(this.selectFullScreen!=null) AccessibleName+=" Ctrl+A 选择全屏。";
        hintTimer.Tick+=AdvanceHint;
        focusCheck.Tick+=delegate {
            focusCheck.Stop();
            if(!finished && Native.GetForegroundWindow()!=Handle) Finish(null);
        };
    }
    protected override void OnShown(EventArgs e) {
        base.OnShown(e); Activate();
        ReaderLog.Write("ocr-overlay desktop="+desktop+" bounds="+Bounds+" client="+ClientSize+" dpi="+GetDpiForWindow(Handle));
    }
    protected override void OnPaint(PaintEventArgs e) {
        Rectangle area=dragging?ScreenCoordinates.Selection(start,current,ClientSize):Rectangle.Empty;
        if(frame==null) {
            hint=hintTarget=HintBounds(Cursor.Position);
            frame=BufferedGraphicsManager.Current.Allocate(e.Graphics,new Rectangle(Point.Empty,background.Size));
            PaintPart(area,new Rectangle(Point.Empty,background.Size));
        } else {
            using(var identity=new Matrix()) {
                foreach(RectangleF part in pendingPaint.GetRegionScans(identity))
                    PaintPart(area,Rectangle.Round(part));
            }
        }
        pendingPaint.MakeEmpty();
        // BitBlt to the paint DC respects the window's update region, including exposures.
        frame.Render(e.Graphics);
    }
    void PaintPart(Rectangle area,Rectangle clip) {
        Graphics graphics=frame.Graphics;
        PaintSelection(graphics,background,area,clip);
        if(clip.IntersectsWith(hint)) graphics.DrawImageUnscaled(hintCard,hint.Location);
    }
    internal static void PaintSelection(Graphics graphics,Bitmap image,Rectangle area,Rectangle clip) {
        graphics.SetClip(clip);
        graphics.DrawImage(image,clip,clip,GraphicsUnit.Pixel);
        using(var shade=new SolidBrush(Color.FromArgb(145,0,0,0))) {
            if(area.IsEmpty) { graphics.FillRectangle(shade,clip); return; }
            graphics.FillRectangle(shade,0,0,image.Width,area.Top);
            graphics.FillRectangle(shade,0,area.Bottom,image.Width,image.Height-area.Bottom);
            graphics.FillRectangle(shade,0,area.Top,area.Left,area.Height);
            graphics.FillRectangle(shade,area.Right,area.Top,image.Width-area.Right,area.Height);
        }
        using(var pen=new Pen(Color.FromArgb(80,190,255),2))
            graphics.DrawRectangle(pen,area.X,area.Y,Math.Max(0,area.Width-1),Math.Max(0,area.Height-1));
    }
    Rectangle HintBounds(Point screenPoint) {
        IntPtr monitor=MonitorFromPoint(screenPoint,2);
        if(hintCard==null || hintMonitor!=monitor) {
            var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
            Rectangle work=desktop;
            if(GetMonitorInfo(monitor,ref info)) work=Rectangle.FromLTRB(info.WorkLeft,info.WorkTop,info.WorkRight,info.WorkBottom);
            work.Offset(-desktop.Left,-desktop.Top);
            int percent;
            float scale=GetScaleFactorForMonitor(monitor,out percent)==0 && percent>0?percent/100f:Math.Max(1,GetDpiForWindow(Handle)/96f);
            int inset=(int)Math.Ceiling(16*scale);
            Bitmap card=CaptureHint.Render(hintTitle,hintDetail,scale,Math.Max(1,work.Width-2*inset),selectFullScreen==null?null:"Ctrl+A 选择全屏");
            if(hintCard!=null) hintCard.Dispose();
            hintMonitor=monitor; hintCard=card; hintWork=work; hintInset=inset;
        }
        Point local=new Point(screenPoint.X-desktop.Left,screenPoint.Y-desktop.Top);
        return CaptureHint.Place(hintWork,hintCard.Size,local,hintTarget,hintInset);
    }
    void UpdateHint(Point screenPoint) {
        IntPtr previousMonitor=hintMonitor;
        Rectangle target=HintBounds(screenPoint);
        if(target==hintTarget && previousMonitor==hintMonitor) return;
        hintTarget=target;
        if(frame==null || previousMonitor!=hintMonitor || hint==target) {
            hintTimer.Stop();
            MoveHint(target);
            return;
        }
        // A reversal starts at the last displayed position and takes only the remaining distance.
        hintStartY=hint.Y;
        int travel=Math.Max(1,hintWork.Height-2*hintInset-target.Height);
        double fraction=Math.Min(1,Math.Abs(target.Y-hintStartY)/(double)travel);
        hintDuration=Math.Max(90,(int)Math.Round(CaptureHint.SlideMilliseconds*fraction));
        hintClock.Restart();
        hintTimer.Start();
    }
    void AdvanceHint(object sender,EventArgs e) {
        double progress=hintClock.Elapsed.TotalMilliseconds/hintDuration;
        Rectangle next=hintTarget;
        next.Y=CaptureHint.SlideY(hintStartY,hintTarget.Y,progress);
        MoveHint(next);
        if(progress>=1) hintTimer.Stop();
    }
    void MoveHint(Rectangle next) {
        if(hint==next) return;
        QueuePaint(hint); QueuePaint(next); hint=next;
    }
    void QueuePaint(Rectangle part) {
        part.Intersect(ClientRectangle);
        if(part.Width<=0 || part.Height<=0) return;
        pendingPaint.Union(part);
        Invalidate(part);
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if(e.Button==MouseButtons.Right) { Capture=true; return; }
        if(e.Button!=MouseButtons.Left || finished) return;
        start=current=e.Location; dragging=true; Capture=true;
        QueuePaint(Rectangle.Inflate(new Rectangle(start,Size.Empty),2,2));
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        UpdateHint(PointToScreen(e.Location));
        if(dragging) {
            ScreenCoordinates.DragDamage(start,current,e.Location,QueuePaint);
            current=e.Location;
        }
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if(e.Button==MouseButtons.Right) { Finish(null); return; }
        if(e.Button!=MouseButtons.Left || !dragging || finished) return;
        current=e.Location;
        Rectangle area=ScreenCoordinates.Selection(start,current,background.Size);
        ReaderLog.Write("ocr-drag start="+start+" end="+current+" area="+area);
        if(regionCompleted!=null) {
            Finish(null,ScreenCoordinates.Usable(area)?OcrRegion.FromSelection(area,captureLayout):null); return;
        }
        Bitmap selected=null;
        try { if(ScreenCoordinates.Usable(area)) selected=background.Clone(area,PixelFormat.Format32bppRgb); }
        catch(Exception ex) { ReaderLog.Write("ocr-crop-error "+ex.GetType().Name); }
        Finish(selected);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        if(e.KeyData==(Keys.Control|Keys.A) && selectFullScreen!=null) {
            e.Handled=true; e.SuppressKeyPress=true; Finish(null,null,true); return;
        }
        if(e.KeyCode==Keys.Escape) { e.Handled=true; e.SuppressKeyPress=true; Finish(null); return; }
        base.OnKeyDown(e);
    }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if(!finished) focusCheck.Start(); }
    protected override void OnMouseCaptureChanged(EventArgs e) {
        base.OnMouseCaptureChanged(e);
        if(dragging && !Capture && !finished) Finish(null);
    }
    void Finish(Bitmap selected) {Finish(selected,null);}
    void Finish(Bitmap selected,OcrRegionSettings selectedRegion,bool fullScreen=false) {
        if(finished) { if(selected!=null) selected.Dispose(); return; }
        finished=true; dragging=false; Capture=false;
        bool restore=Native.GetForegroundWindow()==Handle;
        Hide(); Close();
        if(restore && previousWindow!=IntPtr.Zero) SetForegroundWindow(previousWindow);
        if(fullScreen) selectFullScreen();
        else if(regionCompleted!=null) regionCompleted(selectedRegion); else completed(selected);
    }
    internal void Cancel() { Finish(null); }
    protected override void OnFormClosing(FormClosingEventArgs e) {
        base.OnFormClosing(e);
        if(!finished) { finished=true; if(regionCompleted!=null) regionCompleted(null); else completed(null); }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            if(frame!=null) frame.Dispose();
            if(hintCard!=null) hintCard.Dispose();
            pendingPaint.Dispose(); hintTimer.Dispose(); focusCheck.Dispose(); background.Dispose();
        }
        base.Dispose(disposing);
    }
}
}
