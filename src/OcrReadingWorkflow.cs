using System;
using System.Drawing;
using System.Threading;

namespace ContinuousReader {
// One worker and one pending image: repeated captures cannot accumulate OCR work.
// UI callbacks check the ticket again after dispatch, including errors and empty results.
internal sealed class OcrReadingWorkflow : IDisposable {
    sealed class Job {
        internal int Ticket;
        internal Bitmap Image;
        internal Func<CancellationToken,Bitmap> Capture;
        internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
        internal void Dispose() { if(Image!=null) Image.Dispose(); Cancel.Dispose(); }
    }
    readonly object gate=new object();
    readonly AutoResetEvent wake=new AutoResetEvent(false);
    readonly Func<Bitmap,CancellationToken,string> recognize;
    readonly Action<Action> post;
    readonly Action<string> success,error;
    readonly Thread worker;
    Job pending,active;
    int generation;
    bool disposed;
    internal OcrReadingWorkflow(Func<Bitmap,CancellationToken,string> recognize,Action<Action> post,Action<string> success,Action<string> error) {
        this.recognize=recognize; this.post=post; this.success=success; this.error=error;
        worker=new Thread(Run) {IsBackground=true,Name="屏幕文字识别"};
        worker.SetApartmentState(ApartmentState.MTA); worker.Start();
    }
    internal int Begin() {
        lock(gate) {
            if(disposed) throw new ObjectDisposedException("OcrReadingWorkflow");
            generation++;
            if(active!=null) active.Cancel.Cancel();
            if(pending!=null) { pending.Dispose(); pending=null; }
            return generation;
        }
    }
    internal bool IsCurrent(int ticket) { lock(gate) return !disposed && ticket==generation; }
    // Takes ownership even if the ticket has expired.
    internal void Submit(int ticket,Bitmap image) {
        if(image==null) throw new ArgumentNullException("image");
        lock(gate) {
            if(disposed || ticket!=generation) { image.Dispose(); return; }
            if(pending!=null) pending.Dispose();
            pending=new Job {Ticket=ticket,Image=image}; wake.Set();
        }
    }
    internal int CancelPending() { lock(gate) return disposed?-1:Begin(); }
    internal void SubmitCapture(int ticket,Func<CancellationToken,Bitmap> capture) {
        if(capture==null) throw new ArgumentNullException("capture");
        lock(gate) {
            if(disposed || ticket!=generation) return;
            if(pending!=null) pending.Dispose();
            pending=new Job {Ticket=ticket,Capture=capture}; wake.Set();
        }
    }
    internal void Cancel() { CancelPending(); }
    void Run() {
        try {
            while(true) {
                wake.WaitOne();
                Job job;
                lock(gate) {
                    if(disposed) return;
                    job=pending; pending=null; active=job;
                }
                if(job==null) continue;
                string text=null,failure=null;
                try {
                    if(job.Capture!=null) job.Image=job.Capture(job.Cancel.Token);
                    job.Cancel.Token.ThrowIfCancellationRequested();
                    if(job.Image==null) throw new InvalidOperationException("未取得屏幕图像，请重新识别。");
                    text=recognize(job.Image,job.Cancel.Token);
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { failure=ex.Message; }
                bool deliver;
                lock(gate) {
                    deliver=!disposed && job.Ticket==generation && !job.Cancel.IsCancellationRequested;
                    active=null; job.Dispose();
                }
                if(deliver) {
                    int ticket=job.Ticket;
                    string result=text,notice=failure;
                    try { post(delegate {
                        if(!IsCurrent(ticket)) return;
                        if(notice!=null) error(notice); else success(result??"");
                    }); } catch(InvalidOperationException) { }
                }
            }
        } finally { wake.Dispose(); }
    }
    public void Dispose() {
        lock(gate) {
            if(disposed) return;
            disposed=true; generation++;
            if(active!=null) active.Cancel.Cancel();
            if(pending!=null) { pending.Dispose(); pending=null; }
            wake.Set();
        }
        // A driver operation may still be unwinding. Its own worker owns the image.
        if(Thread.CurrentThread!=worker) worker.Join(500);
    }
}
}
