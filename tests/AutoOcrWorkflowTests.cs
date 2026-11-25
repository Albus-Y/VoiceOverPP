using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using ContinuousReader;

internal static class AutoOcrWorkflowTests {
    static int checks;
    static void Check(bool condition,string message) {checks++; if(!condition) throw new Exception(message);}
    static bool Until(Func<bool> ready) {for(int i=0;i<500;i++) {if(ready()) return true;Thread.Sleep(10);}return false;}
    static int Main() {
        try { SlowInference(); SlowStableScreen(); LateDelivery(); Failure(); Console.WriteLine("自动 OCR 工作流通过："+checks+" 项断言。");return 0;}
        catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
    static void SlowInference() {
        int calls=0,deliveries=0,opened=0,closed=0,overlap=0,maximum=0,owner=0,disposedThread=0;
        Bitmap first=null;
        using(var entered=new ManualResetEvent(false)) using(var release=new ManualResetEvent(false)) {
            var flow=new AutoOcrWorkflow(delegate(Bitmap image,CancellationToken token) {
                int count=Interlocked.Increment(ref overlap);maximum=Math.Max(maximum,count);
                int number=Interlocked.Increment(ref calls);
                if(number==1) {first=image;entered.Set();release.WaitOne();token.ThrowIfCancellationRequested();}
                Interlocked.Decrement(ref overlap); return "稳定字幕";
            },delegate(Action action) {action();},delegate {Interlocked.Increment(ref deliveries);},delegate {throw new Exception("unexpected failure");},delegate {},20);
            try {
                flow.Start(delegate {Interlocked.Increment(ref opened);owner=Thread.CurrentThread.ManagedThreadId;
                    return new AutoCaptureSource(delegate {return new Bitmap(10,10);},delegate {disposedThread=Thread.CurrentThread.ManagedThreadId;Interlocked.Increment(ref closed);});});
                Check(entered.WaitOne(3000),"首次推理进入");
                Thread.Sleep(150);Check(calls==1,"推理慢于周期时不重入或取消");
                release.Set();Check(Until(delegate {return deliveries>=3;}),"完成后继续观察");
                Check(opened==1 && maximum==1,"截图会话复用且推理串行");
                flow.Stop();Check(Until(delegate {return closed==1;}),"停止释放截图会话");
                Check(owner==disposedThread,"捕获在创建线程释放");
                bool released=false;try {int ignored=first.Width;}catch(ArgumentException) {released=true;}
                Check(released,"已识别图像释放");
                int stopped=deliveries;Thread.Sleep(80);Check(deliveries==stopped,"停止后不重新识别");
            } finally {release.Set();flow.Dispose();}
        }
    }
    static void SlowStableScreen() {
        int calls=0,frames=0; string delivered=null;
        using(var done=new ManualResetEvent(false))
        using(var flow=new AutoOcrWorkflow(delegate {
            int n=Interlocked.Increment(ref calls);
            Thread.Sleep(3100);return n==1?"过期":"当前字幕";
        },delegate(Action action) {action();},delegate(int ticket,string value,long time) {
            delivered=value; done.Set();
        },delegate {},delegate {},20)) {
            flow.Start(delegate {return new AutoCaptureSource(delegate {
                var image=new Bitmap(8,8);
                if(Interlocked.Increment(ref frames)>1) image.SetPixel(0,0,Color.Red);
                return image;
            },null);});
            Check(done.WaitOne(10000) && delivered=="当前字幕" && calls==2,"慢帧丢弃已经换屏的旧结果，超过三秒的稳定画面仍可交付");
            flow.Stop();
        }
    }
    static void LateDelivery() {
        var queued=new List<Action>();object gate=new object();int delivered=0,captured=0;
        using(var flow=new AutoOcrWorkflow(delegate {return "旧字幕";},delegate(Action action) {lock(gate) queued.Add(action);},
            delegate {delivered++;},delegate {throw new Exception("unexpected");},delegate {},20)) {
            Func<AutoCaptureSource> source=delegate {return new AutoCaptureSource(delegate {Interlocked.Increment(ref captured);return new Bitmap(8,8);},delegate {});};
            int old=flow.Start(source);
            Check(Until(delegate {lock(gate) return queued.Count>0;}),"旧结果排入UI队列");
            flow.Stop();Check(!flow.IsCurrent(old),"暂停使旧代号失效");
            Action[] actions;lock(gate) {actions=queued.ToArray();queued.Clear();}
            foreach(Action action in actions) action();Check(delivered==0,"暂停丢弃已排队的迟到结果");
            int fresh=flow.Start(source);Check(fresh!=old,"恢复使用新代号");
            Check(Until(delegate {lock(gate) return queued.Count>0;}),"恢复重新截图");
            lock(gate) {actions=queued.ToArray();queued.Clear();}
            foreach(Action action in actions) action();Check(delivered>0,"新结果可投递");
            flow.Stop();Check(captured>=2,"恢复获取新画面");
        }
        int closed=0;
        using(var entered=new ManualResetEvent(false)) using(var release=new ManualResetEvent(false)) using(var posted=new ManualResetEvent(false)) {
            Action queuedLate=null;
            using(var flow=new AutoOcrWorkflow(delegate(Bitmap image,CancellationToken token) {entered.Set();release.WaitOne();return "不配合取消的引擎";},
                delegate(Action action) {queuedLate=action;posted.Set();},delegate {delivered++;},delegate {},delegate {},20)) {
                flow.Start(delegate {return new AutoCaptureSource(delegate {return new Bitmap(8,8);},delegate {Interlocked.Increment(ref closed);});});
                Check(entered.WaitOne(3000),"不配合取消的推理开始");flow.Stop();release.Set();
                Check(Until(delegate {return closed==1;}),"迟到推理仍释放资源");
                Check(!posted.WaitOne(100) && queuedLate==null,"迟到结果不能重新入队");
            }
        }
    }
    static void Failure() {
        int calls=0,errors=0,closed=0;
        using(var flow=new AutoOcrWorkflow(delegate {Interlocked.Increment(ref calls);throw new InvalidOperationException("模拟故障");},
            delegate(Action action) {action();},delegate {throw new Exception("unexpected");},delegate {Interlocked.Increment(ref errors);},delegate {},20)) {
            flow.Start(delegate {return new AutoCaptureSource(delegate {return new Bitmap(8,8);},delegate {Interlocked.Increment(ref closed);});});
            Check(Until(delegate {return errors==1 && closed==1;}),"错误只投递一次并释放资源");
            Thread.Sleep(100);Check(calls==1,"错误后停止自动重试，避免弹窗循环");
        }
    }
}
