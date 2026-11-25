using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace ContinuousReader {
// A source and its native capture session belong to the same MTA worker.
internal sealed class AutoCaptureSource : IDisposable {
    readonly Func<CancellationToken,Bitmap> capture;
    readonly Action close;
    internal AutoCaptureSource(Func<CancellationToken,Bitmap> capture,Action close) {this.capture=capture; this.close=close;}
    internal Bitmap Capture(CancellationToken token) {return capture(token);}
    public void Dispose() {if(close!=null) close();}
}

// Sampling never cancels a previous inference. No frame queue can build up:
// after each result, acquire the current image rather than a queued old image.
internal sealed class AutoOcrWorkflow : IDisposable {
    sealed class Job {
        internal int Ticket;
        internal Func<AutoCaptureSource> Open;
        internal bool Delivering;
        internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
    }
    readonly object gate=new object();
    readonly AutoResetEvent wake=new AutoResetEvent(false);
    readonly Thread worker;
    readonly Func<Bitmap,CancellationToken,string> recognize;
    readonly Action<Action> post;
    readonly Action<int,string,long> observed;
    readonly Action<int,string> error;
    readonly Action<string> log;
    readonly int interval;
    readonly Stopwatch clock=Stopwatch.StartNew();
    Job active,pending;
    int generation;
    bool disposed;
    internal AutoOcrWorkflow(Func<Bitmap,CancellationToken,string> recognize,Action<Action> post,
        Action<int,string,long> observed,Action<int,string> error,Action<string> log,int intervalMilliseconds)
    {
        this.recognize=recognize; this.post=post; this.observed=observed; this.error=error; this.log=log;
        interval=Math.Max(20,intervalMilliseconds);
        worker=new Thread(Run) {IsBackground=true,Name="区域自动识别"};
        worker.SetApartmentState(ApartmentState.MTA); worker.Start();
    }
    internal int Start(Func<AutoCaptureSource> open) {
        if(open==null) throw new ArgumentNullException("open");
        lock(gate) {
            if(disposed) throw new ObjectDisposedException("AutoOcrWorkflow");
            Invalidate(); pending=new Job {Ticket=generation,Open=open}; wake.Set(); return generation;
        }
    }
    void Invalidate() {
        generation++;
        if(active!=null) active.Cancel.Cancel();
        if(pending!=null) {pending.Cancel.Dispose(); pending=null;}
        Monitor.PulseAll(gate);
    }
    internal void Stop() {lock(gate) {if(!disposed) {Invalidate(); wake.Set();}}}
    internal bool IsCurrent(int ticket) {lock(gate) return !disposed && ticket==generation;}
    // A slow recognition is still current when the selected pixels have not changed.
    static bool SamePixels(Bitmap first,Bitmap current,CancellationToken token) {
        if(first.Size!=current.Size) return false;
        var area=new Rectangle(Point.Empty,first.Size);
        var left=first.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try {
            var right=current.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try {
                var a=new int[area.Width]; var b=new int[area.Width];
                for(int y=0;y<area.Height;y++) {
                    token.ThrowIfCancellationRequested();
                    Marshal.Copy(IntPtr.Add(left.Scan0,y*left.Stride),a,0,a.Length);
                    Marshal.Copy(IntPtr.Add(right.Scan0,y*right.Stride),b,0,b.Length);
                    for(int x=0;x<a.Length;x++) if(a[x]!=b[x]) return false;
                }
                return true;
            } finally {current.UnlockBits(right);}
        } finally {first.UnlockBits(left);}
    }
    void Run() {
        try {
            while(true) {
                wake.WaitOne();
                Job job;
                lock(gate) {if(disposed) return; job=pending; pending=null; active=job;}
                if(job==null) continue;
                try {
                    job.Cancel.Token.ThrowIfCancellationRequested();
                    using(AutoCaptureSource source=job.Open()) {
                        while(!job.Cancel.IsCancellationRequested) {
                            long started=clock.ElapsedMilliseconds;
                            string text; long sampled=started;
                            using(Bitmap image=source.Capture(job.Cancel.Token)) {
                                job.Cancel.Token.ThrowIfCancellationRequested();
                                text=recognize(image,job.Cancel.Token)??"";
                                job.Cancel.Token.ThrowIfCancellationRequested();
                                if(clock.ElapsedMilliseconds-started>3000) {
                                    using(Bitmap current=source.Capture(job.Cancel.Token)) {
                                        long checkedAt=clock.ElapsedMilliseconds;
                                        if(SamePixels(image,current,job.Cancel.Token)) sampled=checkedAt;
                                    }
                                }
                            }
                            job.Cancel.Token.ThrowIfCancellationRequested();
                            long elapsed=clock.ElapsedMilliseconds-started;
                            bool fresh=clock.ElapsedMilliseconds-sampled<=3000;
                            if(fresh) {
                                string result=text; int ticket=job.Ticket;
                                lock(gate) job.Delivering=true;
                                post(delegate {
                                    try {
                                        if(IsCurrent(ticket) && clock.ElapsedMilliseconds-sampled<=3000)
                                            observed(ticket,result,sampled);
                                    } finally {lock(gate) {job.Delivering=false; Monitor.PulseAll(gate);}}
                                });
                                // UI congestion must not accumulate closures containing text.
                                lock(gate) while(job.Delivering && !disposed && !job.Cancel.IsCancellationRequested)
                                    Monitor.Wait(gate,100);
                            }
                            log("auto-ocr-frame id="+job.Ticket+" ms="+elapsed+" chars="+text.Length+(fresh?"":" stale=1"));
                            int wait=(int)Math.Max(0,interval-elapsed);
                            if(wait>0 && job.Cancel.Token.WaitHandle.WaitOne(wait)) break;
                        }
                    }
                } catch(OperationCanceledException) { }
                catch(Exception ex) {
                    int ticket=job.Ticket;
                    string notice=ex.Message;
                    if(IsCurrent(ticket)) {
                        log("auto-ocr-error id="+ticket+" type="+ex.GetType().Name);
                        try {post(delegate {if(IsCurrent(ticket)) error(ticket,notice);});}
                        catch(InvalidOperationException) { }
                    }
                } finally {
                    lock(gate) {if(ReferenceEquals(active,job)) active=null; job.Cancel.Dispose();}
                }
            }
        } finally {wake.Dispose();}
    }
    public void Dispose() {
        lock(gate) {if(disposed) return; disposed=true; Invalidate(); wake.Set();}
        if(Thread.CurrentThread!=worker) worker.Join(500);
    }
}
}
