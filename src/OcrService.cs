using System;
using System.Drawing;
using System.Threading;

namespace ContinuousReader {
// The workflow owns cancellation/generation; this service never reads UI controls.
internal sealed class OcrService : IDisposable {
    readonly PortableOcr portable;
    string selected="windows";
    internal OcrService() {portable=new PortableOcr(AppDomain.CurrentDomain.BaseDirectory);}
    internal void Select(string engine) {Volatile.Write(ref selected,Settings.NormalizeOcrEngine(engine));}
    internal string Recognize(Bitmap image,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string engine=Volatile.Read(ref selected);
        return engine=="windows"?ScreenOcr.Recognize(image,token):portable.Recognize(engine,image,token);
    }
    public void Dispose() {portable.Dispose();}
}
}
