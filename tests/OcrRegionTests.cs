using System;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;
namespace ContinuousReader {
internal static class OcrRegionTests {
    static int checks;
    static void Check(bool value,string message) {checks++; if(!value) throw new Exception(message); Console.WriteLine("PASS "+message);}
    static bool Rejected(OcrRegionSettings saved,CaptureLayout layout) {try {OcrRegion.Resolve(saved,layout);return false;} catch(InvalidOperationException) {return true;}}
    static void Geometry() {
        var layout=new CaptureLayout {Desktop=new Rectangle(-1920,-200,3840,1280),Signature="two-monitors"};
        Check(OcrRegion.Resolve(null,layout)==new Rectangle(0,0,3840,1280),"没有预设区域时识别整个虚拟桌面，包括负坐标副屏");
        Rectangle local=new Rectangle(30,40,500,300);
        var saved=OcrRegion.FromSelection(local,layout);
        Check(saved.X==-1890 && saved.Y==-160 && saved.Width==500 && saved.Height==300,"选区存储为放大前桌面的物理坐标");
        Check(OcrRegion.Resolve(saved,layout)==local,"读取时按相同桌面原点转换回截图坐标");
        Check(OcrRegion.Resolve(saved,new CaptureLayout {Desktop=layout.Desktop,Signature=layout.Signature})==local,"放大倍率与视口位置不参与区域坐标和布局签名");
        Check(Rejected(saved,new CaptureLayout {Desktop=layout.Desktop,Signature="monitors-rearranged"}),"显示器重排时拒绝读错区域，即使虚拟桌面大小相同");
        Check(Rejected(saved,new CaptureLayout {Desktop=new Rectangle(0,0,1920,1080),Signature="new-resolution"}),"分辨率或显示器变化后要求重设，不自动读全屏");
        foreach(var invalid in new[]{
            new OcrRegionSettings {X=int.MaxValue,Y=0,Width=int.MaxValue,Height=20,Layout=layout.Signature},
            new OcrRegionSettings {X=-2000,Y=0,Width=500,Height=20,Layout=layout.Signature},
            new OcrRegionSettings {X=0,Y=0,Width=0,Height=20,Layout=layout.Signature},
            new OcrRegionSettings {X=0,Y=0,Width=20,Height=-5,Layout=layout.Signature},
            new OcrRegionSettings {X=0,Y=0,Width=20,Height=20,Layout=null}})
            Check(Rejected(invalid,layout),"损坏、越界或溢出的设置不能变成意外截图");
        bool small=false;try {OcrRegion.FromSelection(new Rectangle(0,0,7,20),layout);} catch(ArgumentException) {small=true;}
        Check(small,"过小的框选不能覆盖已设区域");
        var settings=new Settings {OcrRegion=saved};
        Settings copy=settings.Copy();copy.OcrRegion.X=100;
        Check(settings.OcrRegion.X==-1890,"语音设置快照深复制识别区域");
        using(var stream=new MemoryStream()) {
            new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream,settings);stream.Position=0;
            var loaded=(Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
            Check(OcrRegion.Resolve(loaded.OcrRegion,layout)==local,"保存设置后重启可恢复同一物理选区与布局签名");
        }
    }
    static bool Disposed(Bitmap image) {try {image.GetPixel(0,0);return false;} catch(ArgumentException) {return true;} catch(ObjectDisposedException) {return true;}}
    sealed class Scope : IDisposable {public void Dispose() {}}
    sealed class FakeSession : DesktopCapture.IRegionSession {
        internal int Calls,Disposals;internal Func<Bitmap> Next;
        public string Backend {get {return "fake";}}
        public Bitmap Capture(CancellationToken token) {Calls++;return Next==null?new Bitmap(100,50):Next();}
        public void Dispose() {Disposals++;}
    }
    static void ContinuousCaptures() {
        var layout=new CaptureLayout {Desktop=new Rectangle(-1920,0,3840,1080),Signature="fixed"};
        Func<OcrRegionSettings> selection=delegate {return new OcrRegionSettings {X=-300,Y=200,Width=100,Height=50,Layout="fixed"};};
        bool rejected=false;try {new ContinuousRegionCapture(null);}catch(ArgumentNullException) {rejected=true;}
        Check(rejected,"自动识别必须有显式选区，不意外退回全屏");
        var source=new FakeSession();int opened=0;Rectangle openedArea=Rectangle.Empty;var saved=selection();
        var capture=new ContinuousRegionCapture(saved,delegate {return layout;},delegate(Rectangle area) {opened++;openedArea=area;return source;},delegate {return new Scope();});
        saved.X=700;
        using(var image=capture.Capture(CancellationToken.None))Check(image.Size==new Size(100,50),"连续截图只返回选区尺寸");
        using(var image=capture.Capture(CancellationToken.None)) {}
        Check(opened==1 && source.Calls==2 && openedArea==new Rectangle(-300,200,100,50),"连续帧复用同一会话，保存负坐标的独立选区快照");
        Exception wrongThread=null;var thread=new Thread(delegate() {try {capture.Capture(CancellationToken.None);}catch(Exception error) {wrongThread=error;}});
        thread.Start();thread.Join();Check(wrongThread is InvalidOperationException,"拒绝从另一线程使用原生截图会话");
        capture.Dispose();capture.Dispose();Check(source.Disposals==1,"停止时只释放一次截图会话");
        rejected=false;try {capture.Capture(CancellationToken.None);}catch(ObjectDisposedException) {rejected=true;}
        Check(rejected,"释放后不再捕获");
        using(var cancel=new CancellationTokenSource()) {
            opened=0;cancel.Cancel();
            using(var stopped=new ContinuousRegionCapture(selection(),delegate {return layout;},delegate {opened++;return new FakeSession();},delegate {return new Scope();})) {
                rejected=false;try {stopped.Capture(cancel.Token);}catch(OperationCanceledException) {rejected=true;}
                Check(rejected && opened==0,"取消后的首次采样不创建捕获资源");
            }
        }
        using(var cancel=new CancellationTokenSource()) {
            Bitmap late=new Bitmap(100,50);source=new FakeSession {Next=delegate {cancel.Cancel();return late;}};
            using(var stopped=new ContinuousRegionCapture(selection(),delegate {return layout;},delegate {return source;},delegate {return new Scope();})) {
                rejected=false;try {stopped.Capture(cancel.Token);}catch(OperationCanceledException) {rejected=true;}
                Check(rejected && Disposed(late),"取消期间返回的迟到帧立即释放，不传给 OCR");
            }
        }
        int layoutReads=0;Bitmap changed=new Bitmap(100,50);source=new FakeSession {Next=delegate {return changed;}};
        using(var moved=new ContinuousRegionCapture(selection(),delegate {return ++layoutReads==1?layout:new CaptureLayout {Desktop=layout.Desktop,Signature="changed"};},delegate {return source;},delegate {return new Scope();})) {
            rejected=false;try {moved.Capture(CancellationToken.None);}catch(InvalidOperationException error) {rejected=error.Message.Contains("CapsLock+Shift+Q");}
            Check(rejected && Disposed(changed),"采样中布局变化则释放图像并提示用 CapsLock+Shift+Q 重设");
        }
        opened=0;
        using(var invalid=new ContinuousRegionCapture(selection(),delegate {return new CaptureLayout {Desktop=layout.Desktop,Signature="changed"};},delegate {opened++;return new FakeSession();},delegate {return new Scope();})) {
            rejected=false;try {invalid.Capture(CancellationToken.None);}catch(InvalidOperationException) {rejected=true;}
            Check(rejected && opened==0,"布局签名不匹配时不启动捕获");
        }
        Bitmap badSize=new Bitmap(50,25);source=new FakeSession {Next=delegate {return badSize;}};
        using(var invalid=new ContinuousRegionCapture(selection(),delegate {return layout;},delegate {return source;},delegate {return new Scope();})) {
            rejected=false;try {invalid.Capture(CancellationToken.None);}catch(InvalidOperationException) {rejected=true;}
            Check(rejected && Disposed(badSize),"帧尺寸变化不能静默导致错位识别");
        }
    }
    static void DeferredCaptures() {
        using(var entered=new ManualResetEvent(false)) using(var release=new ManualResetEvent(false)) using(var posted=new AutoResetEvent(false)) {
            Bitmap late=new Bitmap(20,20);int recognized=0,delivered=0;Action callback=null;string result=null;
            using(var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {recognized++;return "本次"+image.GetPixel(0,0).R;},
                delegate(Action action) {callback=action;posted.Set();},delegate(string text) {delivered++;result=text;},delegate(string text) {throw new Exception(text);})) {
                workflow.SubmitCapture(workflow.Begin(),delegate {entered.Set();release.WaitOne();return late;});
                Check(entered.WaitOne(5000),"直接识别在后台捕获，不阻塞 UI");
                int stale=workflow.CancelPending(); workflow.Begin();int staleCalls=0;
                workflow.SubmitCapture(stale,delegate {staleCalls++;return new Bitmap(20,20);});
                Check(staleCalls==0,"失效请求不触发额外截屏");
                int latest=workflow.Begin();workflow.SubmitCapture(latest,delegate {var image=new Bitmap(20,20);image.SetPixel(0,0,Color.FromArgb(42,0,0));return image;});
                release.Set();Check(posted.WaitOne(5000),"取消捕获后下一次请求仍可完成");callback();
                Check(Disposed(late) && recognized==1 && delivered==1 && result=="本次42","取消后的迟到截图释放且不识别，只朗读最新画面");
                workflow.SubmitCapture(workflow.Begin(),delegate {var image=new Bitmap(20,20);image.SetPixel(0,0,Color.FromArgb(43,0,0));return image;});
                Check(posted.WaitOne(5000),"第二次快捷键重新捕获当前画面");callback();
                Check(result=="本次43" && delivered==2,"连续识别读取新画面，不重播第一次截图内容");
                int never=0;
                workflow.Dispose();workflow.SubmitCapture(latest,delegate {never++;return new Bitmap(20,20);});
                Check(never==0,"退出后不再捕获屏幕");
            }
        }
        using(var posted=new AutoResetEvent(false)) {
            Action callback=null;int errors=0,results=0;
            using(var workflow=new OcrReadingWorkflow(delegate {return "不应调用";},delegate(Action action) {callback=action;posted.Set();},delegate {results++;},delegate {errors++;})) {
                workflow.SubmitCapture(workflow.Begin(),delegate {throw new InvalidOperationException("截屏失败");});
                Check(posted.WaitOne(5000),"捕获错误可传回 UI");callback();Check(errors==1 && results==0,"截屏失败只报告错误，不重读旧内容");
            }
        }
    }
    static int Main() {try {Geometry();DeferredCaptures();ContinuousCaptures();Console.WriteLine("固定区域测试通过："+checks+" 项。");return 0;} catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}}
}
}
