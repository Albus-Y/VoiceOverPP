using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace ContinuousReader {
// Exercises only in-memory images and queued callbacks; no desktop or clipboard access.
internal static class OcrWorkflowTests {
    static void Check(bool value,string name) {
        if(!value) throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
    static void Wait(WaitHandle signal,string name) {
        if(!signal.WaitOne(5000)) throw new Exception("等待超时："+name);
    }
    static void Until(Func<bool> condition,string name) {
        if(!SpinWait.SpinUntil(condition,5000)) throw new Exception("等待超时："+name);
    }
    static Bitmap Image(int number) {
        var image=new Bitmap(12,12);
        image.SetPixel(0,0,Color.FromArgb(number,0,0));
        return image;
    }
    static bool Disposed(Bitmap image) {
        try { image.GetPixel(0,0); return false; }
        catch(ArgumentException) {return true;}
        catch(ObjectDisposedException) {return true;}
    }
    sealed class DispatchQueue : IDisposable {
        readonly object gate=new object();
        readonly Queue<Action> callbacks=new Queue<Action>();
        readonly AutoResetEvent changed=new AutoResetEvent(false);
        internal int Count {get {lock(gate) return callbacks.Count;}}
        internal void Post(Action action) {lock(gate) callbacks.Enqueue(action); changed.Set();}
        internal void AwaitCount(int count) {
            var deadline=DateTime.UtcNow.AddSeconds(5);
            while(Count<count) {
                if(DateTime.UtcNow>=deadline) throw new Exception("等待 UI 回调超时");
                changed.WaitOne(100);
            }
        }
        internal void Drain() {
            while(true) {
                Action callback;
                lock(gate) {if(callbacks.Count==0) return; callback=callbacks.Dequeue();}
                callback();
            }
        }
        public void Dispose() {changed.Dispose();}
    }
    static void QueuedResultCancellation() {
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0;
            using(var workflow=new OcrReadingWorkflow(delegate {return "已经识别完成";},dispatch.Post,delegate {success++;},delegate {errors++;})) {
                Bitmap image=Image(1); workflow.Submit(workflow.Begin(),image);
                dispatch.AwaitCount(1);
                Check(Disposed(image),"识别结束后先释放图片，UI 回调不再持有截图");
                workflow.Cancel(); dispatch.Drain();
                Check(success==0 && errors==0,"停止发生在 OCR 完成与 UI 处理之间时丢弃成功结果");
            }
        }
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0;
            using(var workflow=new OcrReadingWorkflow(delegate {throw new InvalidOperationException("旧识别错误");},dispatch.Post,delegate {success++;},delegate {errors++;})) {
                workflow.Submit(workflow.Begin(),Image(1)); dispatch.AwaitCount(1);
                workflow.Cancel(); dispatch.Drain();
                Check(success==0 && errors==0,"停止发生在异常排队后时同样丢弃旧错误");
            }
        }
    }
    static void LatestQueuedResultOnly() {
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0; string result=null;
            using(var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {return "正文"+image.GetPixel(0,0).R;},dispatch.Post,delegate(string text) {success++; result=text;},delegate {errors++;})) {
                int old=workflow.Begin(); workflow.Submit(old,Image(1)); dispatch.AwaitCount(1);
                int latest=workflow.Begin(); workflow.Submit(latest,Image(2)); dispatch.AwaitCount(2);
                Check(!workflow.IsCurrent(old) && workflow.IsCurrent(latest),"新框选立即使先前请求代号失效");
                dispatch.Drain(); dispatch.Drain();
                Check(success==1 && result=="正文2" && errors==0,"多个已排队识别结果只交付最新正文一次");
            }
        }
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0; string result=null;
            using(var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {
                if(image.GetPixel(0,0).R==1) throw new InvalidOperationException("旧故障");
                return "新正文";
            },dispatch.Post,delegate(string text) {success++; result=text;},delegate {errors++;})) {
                workflow.Submit(workflow.Begin(),Image(1)); dispatch.AwaitCount(1);
                workflow.Submit(workflow.Begin(),Image(2)); dispatch.AwaitCount(2); dispatch.Drain();
                Check(success==1 && result=="新正文" && errors==0,"旧错误不能取消或覆盖新框选的成功结果");
            }
        }
    }
    static void BoundedPendingAndOwnership() {
        using(var dispatch=new DispatchQueue())
        using(var started=new ManualResetEvent(false))
        using(var release=new ManualResetEvent(false)) {
            var called=new List<int>();
            int success=0,errors=0; string result=null; bool firstCanceled=false;
            var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {
                int number=image.GetPixel(0,0).R;
                lock(called) called.Add(number);
                if(number==1) {started.Set(); release.WaitOne(); firstCanceled=token.IsCancellationRequested;}
                return "正文"+number;
            },dispatch.Post,delegate(string text) {success++; result=text;},delegate {errors++;});
            Bitmap first=Image(1),last=null;
            try {
                workflow.Submit(workflow.Begin(),first); Wait(started,"第一个识别进入阻塞");
                for(int number=2;number<=12;number++) {
                    Bitmap previous=last; last=Image(number);
                    workflow.Submit(workflow.Begin(),last);
                    if(previous!=null) Check(Disposed(previous),"替换待处理截图 "+(number-1)+" 时立即释放它");
                }
                Check(!Disposed(first),"取消活动识别时不提前释放后台正在使用的图片");
                release.Set(); dispatch.AwaitCount(1); dispatch.Drain();
                lock(called) Check(called.Count==2 && called[0]==1 && called[1]==12,"繁忙时只保留一个待处理截图，不累积 OCR 工作");
                Check(firstCanceled && success==1 && errors==0 && result=="正文12","旧工作取消后仅最新请求成功交付");
                Check(Disposed(first) && Disposed(last),"活动与最新截图均由识别线程最终释放");
            } finally {release.Set(); workflow.Dispose(); Until(delegate {return Disposed(first);},"后台活动截图释放");}
        }
    }
    static void PendingCancellation() {
        using(var dispatch=new DispatchQueue())
        using(var started=new ManualResetEvent(false))
        using(var release=new ManualResetEvent(false)) {
            int called=0,success=0,errors=0;
            var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {Interlocked.Increment(ref called); started.Set(); release.WaitOne(); return "旧正文";},dispatch.Post,delegate {success++;},delegate {errors++;});
            Bitmap first=Image(1),pending=Image(2);
            try {
                workflow.Submit(workflow.Begin(),first); Wait(started,"活动识别开始");
                workflow.Submit(workflow.Begin(),pending); workflow.Cancel();
                Check(Disposed(pending),"停止立即释放尚未开始识别的待处理截图");
                release.Set(); Until(delegate {return Disposed(first);},"被取消的活动识别结束"); dispatch.Drain();
                Check(called==1 && success==0 && errors==0,"停止同时取消活动和待处理请求，不会自动重新朗读");
                Bitmap expired=Image(3); int ticket=workflow.Begin(); workflow.Cancel(); workflow.Submit(ticket,expired);
                Check(Disposed(expired),"已失效选区回调提交图片时立即释放，不再排队");
            } finally {release.Set(); workflow.Dispose(); Until(delegate {return Disposed(first);},"停止测试后台退出");}
        }
    }
    static void DisposalRaces() {
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0;
            var workflow=new OcrReadingWorkflow(delegate {return "退出前识别完毕";},dispatch.Post,delegate {success++;},delegate {errors++;});
            workflow.Submit(workflow.Begin(),Image(1)); dispatch.AwaitCount(1);
            workflow.Dispose(); workflow.Dispose(); dispatch.Drain();
            Check(success==0 && errors==0,"退出后已排队的 OCR 结果不再访问 UI，重复释放也安全");
            Bitmap late=Image(2); workflow.Submit(1,late);
            Check(Disposed(late),"退出后的迟到图片提交被释放");
            bool threw=false; try {workflow.Begin();} catch(ObjectDisposedException) {threw=true;}
            Check(threw,"已退出的识别工作流不会重新启动");
        }
        using(var dispatch=new DispatchQueue())
        using(var started=new ManualResetEvent(false))
        using(var release=new ManualResetEvent(false)) {
            int success=0,errors=0; bool canceled=false;
            var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {
                started.Set(); release.WaitOne(); canceled=token.IsCancellationRequested;
                image.GetPixel(0,0); throw new InvalidOperationException("退出后迟到的故障");
            },dispatch.Post,delegate {success++;},delegate {errors++;});
            Bitmap active=Image(1);
            try {
                workflow.Submit(workflow.Begin(),active); Wait(started,"退出时的活动识别开始");
                workflow.Dispose();
                Check(!Disposed(active),"退出等待到期时仍保留活动 OCR 使用的图片");
                release.Set(); Until(delegate {return Disposed(active);},"退出后的 OCR 清理"); dispatch.Drain();
                Check(canceled && success==0 && errors==0,"退出使活动 OCR 取消，迟到异常不再提示");
            } finally {release.Set(); workflow.Dispose(); Until(delegate {return Disposed(active);},"退出测试后台结束");}
        }
    }
    static void EmptyAndErrorResults() {
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0; string result="尚未返回";
            using(var workflow=new OcrReadingWorkflow(delegate {return null;},dispatch.Post,delegate(string text) {success++; result=text;},delegate {errors++;})) {
                workflow.Submit(workflow.Begin(),Image(1)); dispatch.AwaitCount(1); dispatch.Drain();
                Check(success==1 && result=="" && errors==0,"空识别结果只交付空字符串，是否朗读由 MainForm 决定");
            }
        }
        using(var dispatch=new DispatchQueue()) {
            int success=0,errors=0; string notice=null;
            using(var workflow=new OcrReadingWorkflow(delegate {throw new InvalidOperationException("有效的识别故障");},dispatch.Post,delegate {success++;},delegate(string text) {errors++; notice=text;})) {
                workflow.Submit(workflow.Begin(),Image(1)); dispatch.AwaitCount(1); dispatch.Drain(); dispatch.Drain();
                Check(success==0 && errors==1 && notice=="有效的识别故障","当前有效请求的真实错误只报告一次");
            }
        }
    }
    static void CoordinateTests() {
        Size bounds=new Size(1920,1080);
        Rectangle expected=new Rectangle(20,30,600,400);
        Check(ScreenCoordinates.Selection(new Point(20,30),new Point(620,430),bounds)==expected,"正向拖拽保持选区位置和尺寸");
        Check(ScreenCoordinates.Selection(new Point(620,430),new Point(20,30),bounds)==expected,"反向拖拽与正向选区一致");
        Check(ScreenCoordinates.Selection(new Point(-100,-50),new Point(5000,2000),bounds)==new Rectangle(Point.Empty,bounds),"超出截图边缘的拖拽裁剪到有效边界");
        Check(ScreenCoordinates.Selection(new Point(-30,-20),new Point(-1,-1),bounds)==Rectangle.Empty,"完全位于左上边界外的选区为空");
        Rectangle desktop=new Rectangle(-1920,-200,3840,1280);
        Point screenStart=new Point(-1890,-160),screenEnd=new Point(-1600,0);
        Point localStart=new Point(screenStart.X-desktop.Left,screenStart.Y-desktop.Top);
        Point localEnd=new Point(screenEnd.X-desktop.Left,screenEnd.Y-desktop.Top);
        Check(ScreenCoordinates.Selection(localStart,localEnd,desktop.Size)==new Rectangle(30,40,290,160),"副屏负屏幕坐标转换为截图局部坐标后不发生偏移");
        Check(!ScreenCoordinates.Usable(new Rectangle(0,0,7,100)) && !ScreenCoordinates.Usable(new Rectangle(0,0,100,7)) && ScreenCoordinates.Usable(new Rectangle(0,0,8,8)),"过小选区无效，最小八像素边界可用");
    }
    static void DragPaintTests() {
        // In local coordinates the seam between the two mock displays is x=80.
        var bounds=new Rectangle(0,0,160,80);
        var anchor=new Point(70,40);
        Point[][] moves={
            new[]{new Point(75,42),new Point(110,60)}, new[]{new Point(111,60)},
            new[]{new Point(90,70),new Point(38,10)}, new[]{new Point(70,10)},
            new[]{new Point(69,39)}, new[]{anchor}, new[]{new Point(104,40)},
            new[]{new Point(200,-20)}, new[]{new Point(-20,100)}, new[]{new Point(35,57)}
        };
        using(var image=new Bitmap(bounds.Width,bounds.Height))
        using(var incremental=new Bitmap(bounds.Width,bounds.Height))
        using(var full=new Bitmap(bounds.Width,bounds.Height))
        using(var actual=Graphics.FromImage(incremental))
        using(var reference=Graphics.FromImage(full)) {
            for(int y=0;y<image.Height;y++) for(int x=0;x<image.Width;x++)
                image.SetPixel(x,y,Color.FromArgb(x,y,(x+y)%256));
            Point previous=anchor;
            RegionCaptureForm.PaintSelection(actual,image,Rectangle.Empty,bounds);
            foreach(Point[] batch in moves) {
                var dirty=new List<Rectangle>();
                foreach(Point next in batch) {
                    ScreenCoordinates.DragDamage(anchor,previous,next,dirty.Add);
                    previous=next;
                }
                Rectangle selection=ScreenCoordinates.Selection(anchor,previous,bounds.Size);
                foreach(Rectangle part in dirty) {
                    Rectangle clip=Rectangle.Intersect(part,bounds);
                    if(clip.Width>0 && clip.Height>0) RegionCaptureForm.PaintSelection(actual,image,selection,clip);
                }
                RegionCaptureForm.PaintSelection(reference,image,selection,bounds);
                for(int y=0;y<bounds.Height;y++) for(int x=0;x<bounds.Width;x++)
                    if(incremental.GetPixel(x,y)!=full.GetPixel(x,y))
                        throw new Exception("局部重绘与整帧不一致：终点 "+previous+"，像素 "+new Point(x,y));
            }
        }
        Check(true,"跨屏、折返、越界和合并鼠标移动后，蓝框与遮罩逐像素匹配整帧");
        int pixels=0;
        ScreenCoordinates.DragDamage(new Point(200,200),new Point(7000,1800),new Point(7001,1801),
            delegate(Rectangle part) {pixels+=part.Width*part.Height;});
        Check(pixels>0 && pixels<60000,"跨双屏的大选区微移时只更新窄条");
    }
    static void HintPlacementTests() {
        var work=new Rectangle(-1920,40,1920,1000);
        var size=new Size(200,64);
        var top=new Rectangle(-1904,56,200,64);
        var bottom=new Rectangle(-1904,960,200,64);
        var away=new Point(-800,300);
        var approach=new Point(top.Right+8,top.Bottom);
        Check(CaptureHint.Place(work,size,away,Rectangle.Empty,16)==top,"提示卡默认位于当前屏幕工作区左上角");
        Check(CaptureHint.Place(work,size,approach,Rectangle.Empty,16)==bottom,"鼠标进入框选时已靠近顶部提示也会让位");
        Check(CaptureHint.Place(work,size,approach,top,16)==bottom &&
            CaptureHint.Place(work,size,approach,bottom,16)==bottom &&
            CaptureHint.Place(work,size,away,bottom,16)==bottom,"指针从边缘接近就让位，留在原地或移开时不反复跳动");
        Check(CaptureHint.Place(work,size,new Point(bottom.Right+8,bottom.Top-4),bottom,16)==top,"指针靠近左下角后提示移回顶部");
        int quarter=CaptureHint.SlideY(top.Y,bottom.Y,0.25);
        int halfway=CaptureHint.SlideY(top.Y,bottom.Y,0.5);
        int late=CaptureHint.SlideY(top.Y,bottom.Y,0.75);
        Check(CaptureHint.SlideY(top.Y,bottom.Y,0)==top.Y && CaptureHint.SlideY(top.Y,bottom.Y,1.2)==bottom.Y &&
            quarter>top.Y && halfway-quarter>quarter-top.Y && bottom.Y-late<late-halfway,
            "提示卡从起点平滑加速、减速停靠，延迟帧准确落在终点");
        Check(CaptureHint.SlideY(quarter,top.Y,0)==quarter && CaptureHint.SlideY(quarter,top.Y,0.5)<quarter &&
            CaptureHint.SlideY(quarter,top.Y,1)==top.Y,"滑动中反向时从当前位置连续返回");
        var other=new Rectangle(0,0,2560,1400);
        Check(CaptureHint.Place(other,size,new Point(1600,400),bottom,16)==new Rectangle(16,16,200,64),"跨屏后使用新屏幕的左上角");
        using(var fixedHint=CaptureHint.Render("设定识别区域","CapsLock+A 朗读",2,1600))
        using(var fullHint=CaptureHint.Render("设定识别区域","CapsLock+A 朗读",2,1600,"Ctrl+A 选择全屏")) {
            Check(fullHint.Height>fixedHint.Height+20 && fullHint.Width>=fixedHint.Width,"全屏快捷键独占新增一行，提示卡自动增高");
        }
        using(var normal=CaptureHint.Render("拖动框选，松开朗读","Esc 或右键取消",1,800))
        using(var large=CaptureHint.Render("拖动框选，松开朗读","Esc 或右键取消",2,1600))
        using(var narrow=CaptureHint.Render("拖动设定字幕区域","CapsLock+Q 开始  ·  Esc 或右键取消",1,140)) {
            Check(normal.Width<250 && large.Width>normal.Width*1.8 && large.Height>normal.Height*1.8 &&
                narrow.Width==140 && normal.GetPixel(0,0).A==0,"卡片按文字测宽、随 DPI 放大并保留透明圆角");
        }
    }
    static void OcrHotkeyTests() {
        long now=1000;
        var keys=new HotkeyState(delegate {return now;});
        Check(keys.Process(0x14,true,false).Swallow,"OCR 前缀 CapsLock 被接管");
        KeyDecision first=keys.Process(0x53,true,false);
        Check(first.Command==6 && first.Swallow,"CapsLock+S 触发框选识字命令");
        KeyDecision repeated=keys.Process(0x53,true,false);
        Check(repeated.Command==0 && repeated.Swallow,"长按 S 不重复打开框选");
        Check(keys.Process(0x14,false,true).Swallow && keys.ChordHeld,"先松 CapsLock 时等待 S 松开，不提前结束组合键");
        Check(keys.Process(0x53,false,true).Swallow && !keys.ChordHeld,"S 的释放也被吞掉，组合键完整结束");
        now+=50;
        Check(keys.Process(0x14,true,false).Swallow,"OCR 快捷键后立即按 CapsLock 不误判为双击");
        keys.Process(0x14,false,true);
        keys=new HotkeyState(delegate {return now;}); keys.Process(0xA2,true,false); keys.Process(0x14,true,false);
        Check(keys.Process(0x53,true,false).Command==0,"额外按住 Ctrl 时不触发框选识字");
        keys.Process(0x53,false,true); keys.Process(0xA2,false,true);
        Check(keys.Process(0x53,true,false).Command==6,"额外修饰键松开后 OCR 快捷键恢复");
        keys=new HotkeyState(delegate {return now;}); keys.Process(0x14,true,false); keys.Process(0x14,false,true); now+=100;
        Check(!keys.Process(0x14,true,false).Swallow,"双击 CapsLock 第二次仍正常透传");
        KeyDecision bypass=keys.Process(0x53,true,false);
        Check(!bypass.Swallow && bypass.Command==0,"双击 CapsLock 旁路期间 S 保持正常输入");
        keys=new HotkeyState(delegate {return now;}); keys.Process(0x14,true,false);
        KeyDecision oldDown=keys.Process(0x4F,true,false);
        Check(!oldDown.Swallow && oldDown.Command==0,"CapsLock+O 不再绑定 OCR，按下保持透传");
        Check(!keys.Process(0x4F,false,true).Swallow,"旧快捷键 O 的释放也保持透传");
        Check(keys.Process(0x53,true,false).Command==6,"先使用旧组合键后仍可按 S 开始框选");
    }
    static int Main() {
        try {
            CoordinateTests(); DragPaintTests(); HintPlacementTests(); OcrHotkeyTests(); QueuedResultCancellation(); LatestQueuedResultOnly();
            BoundedPendingAndOwnership(); PendingCancellation(); DisposalRaces(); EmptyAndErrorResults();
            Console.WriteLine("屏幕框选 OCR 工作流测试全部通过。"); return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
}
}
