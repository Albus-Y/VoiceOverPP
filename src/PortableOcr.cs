using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;

namespace ContinuousReader {
// A self-contained x64 process keeps the existing x86 speech DLLs isolated.
// Frames and OCR text use anonymous pipes only; no screenshot files/HTTP/clipboard.
internal sealed class PortableOcr : IDisposable {
    readonly object gate=new object();
    readonly SemaphoreSlim operation=new SemaphoreSlim(1,1);
    readonly string root;
    readonly int timeoutMs;
    Process process;
    volatile bool disposed;
    internal PortableOcr(string baseDirectory):this(baseDirectory,45000) {}
    internal PortableOcr(string baseDirectory,int timeoutMs) {root=Path.GetFullPath(baseDirectory); this.timeoutMs=timeoutMs;}
    internal string Recognize(string engine,Bitmap image,CancellationToken token) {
        if(engine!="tiny" && engine!="small") throw new ArgumentException("未知 OCR 引擎。");
        operation.Wait(token);
        Process current=null;
        bool reusable=false;
        try {
            token.ThrowIfCancellationRequested();
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                deadline.CancelAfter(timeoutMs);
                current=GetProcess();
                using(deadline.Token.Register(delegate {Kill(current);})) {
                    try {
                        byte[] png=Encode(image);
                        deadline.Token.ThrowIfCancellationRequested();
                        var writer=new BinaryWriter(current.StandardInput.BaseStream,Encoding.UTF8,true);
                        writer.Write(engine=="tiny"?1:2); writer.Write(png.Length); writer.Write(png); writer.Flush();
                        var reader=new BinaryReader(current.StandardOutput.BaseStream,Encoding.UTF8,true);
                        int status=reader.ReadInt32(),length=reader.ReadInt32();
                        if((status!=0 && status!=1) || length<0 || length>2*1024*1024) throw new InvalidDataException("OCR 组件返回了无效数据。");
                        byte[] bytes=reader.ReadBytes(length);
                        if(bytes.Length!=length) throw new EndOfStreamException();
                        string text=new UTF8Encoding(false,true).GetString(bytes);
                        deadline.Token.ThrowIfCancellationRequested();
                        reusable=true;
                        if(status!=0) throw new InvalidOperationException(text);
                        return text;
                    } catch(Exception ex) {
                        token.ThrowIfCancellationRequested();
                        if(deadline.IsCancellationRequested) throw new TimeoutException("OCR 超时，已重置识别组件，请缩小选区后重试。");
                        if(!reusable) throw new InvalidOperationException("OCR 组件已退出或通信失败，下次框选会自动重启。",ex);
                        throw;
                    }
                }
            }
        } finally {
            if(current!=null && (!reusable || disposed)) Forget(current);
            operation.Release();
        }
    }
    Process GetProcess() {
        lock(gate) {
            if(disposed) throw new ObjectDisposedException("PortableOcr");
            if(process!=null && !process.HasExited) return process;
            if(process!=null) {process.Dispose(); process=null;}
            if(!Environment.Is64BitOperatingSystem) throw new PlatformNotSupportedException("Tiny / Small 需要 64 位 Windows；请改选 Windows OCR。");
            string path=Path.Combine(root,"ocr","runtime","OcrWorker.exe");
            if(!File.Exists(path)) throw new FileNotFoundException("缺少便携 OCR 组件，请保留整个 ocr 文件夹；也可改选 Windows OCR。",path);
            int parent; using(var self=Process.GetCurrentProcess()) parent=self.Id;
            var start=new ProcessStartInfo(path,"--parent "+parent) {
                WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            start.EnvironmentVariables.Remove("PYTHONHOME"); start.EnvironmentVariables.Remove("PYTHONPATH");
            start.EnvironmentVariables["PYTHONNOUSERSITE"]="1";
            start.EnvironmentVariables["PATH"]=Path.GetDirectoryName(path)+";"+Path.Combine(Path.GetDirectoryName(path),"_internal")+";"+Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var created=new Process {StartInfo=start};
            created.ErrorDataReceived+=delegate { /* Drain diagnostics, never log screenshot text. */ };
            try {created.Start(); created.BeginErrorReadLine(); process=created; return created;}
            catch {Kill(created); created.Dispose(); throw;}
        }
    }
    static byte[] Encode(Bitmap image) {
        if(image==null) throw new ArgumentNullException("image");
        double scale=Math.Min(1,Math.Min(4096.0/Math.Max(image.Width,image.Height),Math.Sqrt(16000000.0/((double)image.Width*image.Height))));
        using(var output=new MemoryStream()) {
            if(scale<1) {
                using(var resized=new Bitmap(Math.Max(1,(int)(image.Width*scale)),Math.Max(1,(int)(image.Height*scale)),PixelFormat.Format24bppRgb)) {
                    using(var graphics=Graphics.FromImage(resized)) {graphics.InterpolationMode=InterpolationMode.HighQualityBicubic; graphics.DrawImage(image,0,0,resized.Width,resized.Height);}
                    resized.Save(output,ImageFormat.Png);
                }
            } else image.Save(output,ImageFormat.Png);
            if(output.Length>64*1024*1024) throw new InvalidDataException("所选图像过大，请分块框选。");
            return output.ToArray();
        }
    }
    static void Kill(Process target) {try {if(target!=null && !target.HasExited) target.Kill();} catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}}
    void Forget(Process target) {
        lock(gate) {if(ReferenceEquals(process,target)) process=null;}
        Kill(target); target.Dispose();
    }
    public void Dispose() {
        Process old;
        lock(gate) {if(disposed) return; disposed=true; old=process; process=null;}
        // The in-flight recognition owns the streams and releases its Process object.
        // Do not wait for inference on the UI thread.
        Kill(old);
        if(operation.Wait(0)) {try {if(old!=null) old.Dispose();} finally {operation.Release();}}
    }
}
}
