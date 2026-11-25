using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ContinuousReader {
// The recognizer and its language data are Windows components. Screenshots and
// recognized text stay in memory; this class never uses files or the clipboard.
internal static class ScreenOcr {
    const int RecognitionTimeoutMilliseconds=20000;
    const long MaximumWorkingPixels=16000000;
    static readonly SemaphoreSlim NativeSlot=new SemaphoreSlim(1,1);
    // At most one abandoned operation can own NativeSlot. Keep its COM wrappers
    // rooted even when both the completion callback and Status getter fail;
    // only a confirmed terminal state permits releasing its native image.
    static object retainedNative;
    static readonly Regex CjkSpaces=new Regex("(?<=[\\u2e80-\\u9fff\\uf900-\\ufaff\\u3000-\\u303f\\uff00-\\uffef])[ \\t]+(?=[\\u2e80-\\u9fff\\uf900-\\ufaff\\u3000-\\u303f\\uff00-\\uffef])",RegexOptions.CultureInvariant);
    static readonly Regex BeforePunctuation=new Regex("[ \\t]+([,.;:!?，。！？、；：”’）】》])",RegexOptions.CultureInvariant);
    static readonly Regex AfterOpeningPunctuation=new Regex("([“‘（【《])[ \\t]+",RegexOptions.CultureInvariant);

    // Call on a worker thread. The caller owns bitmap and can dispose it once
    // this method returns, including when the native operation was canceled.
    internal static string Recognize(Bitmap bitmap,CancellationToken cancellation) {
        return Recognize(bitmap,cancellation,RecognitionTimeoutMilliseconds);
    }
    internal static string Recognize(Bitmap bitmap,CancellationToken cancellation,int timeoutMilliseconds) {
        if(bitmap==null) throw new ArgumentNullException("bitmap");
        if(timeoutMilliseconds<=0) throw new ArgumentOutOfRangeException("timeoutMilliseconds");
        cancellation.ThrowIfCancellationRequested();
        try { return RecognizeCore(bitmap,cancellation,timeoutMilliseconds); }
        catch(FileNotFoundException error) { throw Unavailable(error); }
        catch(DllNotFoundException error) { throw Unavailable(error); }
        catch(TypeLoadException error) { throw Unavailable(error); }
        catch(PlatformNotSupportedException error) { throw Unavailable(error); }
        catch(COMException error) { throw new InvalidOperationException("系统 OCR 识别失败，请稍后重试。",error); }
    }
    static InvalidOperationException Unavailable(Exception error) {
        return new InvalidOperationException("当前系统无法使用离线 OCR。请在 Windows 10 或 Windows 11 上运行，并确保已安装所需语言的 OCR 功能。",error);
    }

    // Keep WinRT type resolution inside this method so older/stripped Windows
    // installations can report an ordinary, recoverable feature error.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string RecognizeCore(Bitmap bitmap,CancellationToken cancellation,int timeoutMilliseconds) {
        Stopwatch deadline=Stopwatch.StartNew();
        while(!NativeSlot.Wait(25,cancellation)) {
            cancellation.ThrowIfCancellationRequested();
            if(deadline.ElapsedMilliseconds>=timeoutMilliseconds)
                throw new TimeoutException("上一次文字识别尚未安全结束，请退出并重新打开软件后重试。");
        }
        SoftwareBitmap software=null;
        IAsyncOperation<OcrResult> operation=null;
        bool releaseSlot=true;
        try {
            CheckDeadline(deadline,timeoutMilliseconds,cancellation);
            OcrEngine engine=CreateEngine();
            int maximumDimension=checked((int)OcrEngine.MaxImageDimension);
            Size fitted=FitSize(bitmap.Width,bitmap.Height,maximumDimension);
            using(Bitmap prepared=new Bitmap(fitted.Width,fitted.Height,PixelFormat.Format32bppArgb)) {
                using(Graphics graphics=Graphics.FromImage(prepared)) {
                    graphics.Clear(Color.White);
                    graphics.CompositingMode=CompositingMode.SourceOver;
                    graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    graphics.DrawImage(bitmap,new Rectangle(Point.Empty,fitted),0,0,bitmap.Width,bitmap.Height,GraphicsUnit.Pixel);
                }
                CheckDeadline(deadline,timeoutMilliseconds,cancellation);
                int rowBytes=checked(fitted.Width*4);
                byte[] pixels=new byte[checked(rowBytes*fitted.Height)];
                BitmapData locked=prepared.LockBits(new Rectangle(Point.Empty,fitted),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try {
                    for(int row=0;row<fitted.Height;row++) {
                        if((row&63)==0) CheckDeadline(deadline,timeoutMilliseconds,cancellation);
                        Marshal.Copy(IntPtr.Add(locked.Scan0,row*locked.Stride),pixels,row*rowBytes,rowBytes);
                    }
                } finally {prepared.UnlockBits(locked);}
                using(DataWriter writer=new DataWriter()) {
                    writer.WriteBytes(pixels);
                    software=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,fitted.Width,fitted.Height,BitmapAlphaMode.Ignore);
                }
            }
            CheckDeadline(deadline,timeoutMilliseconds,cancellation);
            operation=engine.RecognizeAsync(software);
            while(operation.Status==AsyncStatus.Started) {
                CheckDeadline(deadline,timeoutMilliseconds,cancellation);
                cancellation.WaitHandle.WaitOne(25);
            }
            CheckDeadline(deadline,timeoutMilliseconds,cancellation);
            OcrResult result=operation.GetResults();
            StringBuilder text=new StringBuilder();
            foreach(OcrLine line in result.Lines) {
                string cleaned=NormalizeLine(line.Text);
                if(cleaned.Length==0) continue;
                if(text.Length>0) text.AppendLine();
                text.Append(cleaned);
            }
            cancellation.ThrowIfCancellationRequested();
            return text.ToString();
        } finally {
            try { if(operation==null) {
                if(software!=null) software.Dispose();
            } else {
                // Cancel is a request, not confirmation. Keep the copied native
                // image alive until OCR actually finishes, even after our timeout.
                IAsyncOperation<OcrResult> abandonedOperation=operation;
                SoftwareBitmap abandonedBitmap=software;
                bool terminal=false;
                try {terminal=Terminal(operation.Status);} catch { }
                if(!terminal) {
                    // Hold the sole native slot until cancellation is confirmed.
                    // A broken driver/OS component therefore cannot accumulate
                    // more in-flight screenshots with every later request.
                    releaseSlot=false;
                    object retention=new object[] {abandonedOperation,abandonedBitmap};
                    Interlocked.Exchange(ref retainedNative,retention);
                    int released=0;
                    Action releaseAbandoned=delegate {
                        if(Interlocked.Exchange(ref released,1)!=0) return;
                        Release(abandonedOperation,abandonedBitmap);
                        Interlocked.CompareExchange(ref retainedNative,null,retention);
                        NativeSlot.Release();
                    };
                    try {operation.Cancel();} catch { }
                    try {
                        operation.Completed=delegate(IAsyncOperation<OcrResult> completed,AsyncStatus status) {
                            if(Terminal(status)) releaseAbandoned();
                        };
                    } catch {
                        // A failing COM callback must not free storage still in
                        // use. A background waiter takes ownership in that case.
                        ThreadPool.QueueUserWorkItem(delegate {
                            try {
                                while(true) {
                                    AsyncStatus status=abandonedOperation.Status;
                                    if(Terminal(status)) {releaseAbandoned();return;}
                                    Thread.Sleep(100);
                                }
                            } catch {
                                // Status failure is not evidence of completion.
                                // retainedNative and NativeSlot stay held until
                                // a genuine Completed callback or process exit.
                            }
                        });
                    }
                } else Release(operation,software);
            } } finally {if(releaseSlot) NativeSlot.Release();}
        }
    }
    static bool Terminal(AsyncStatus status) {
        return status==AsyncStatus.Completed || status==AsyncStatus.Canceled || status==AsyncStatus.Error;
    }
    static void Release(IAsyncOperation<OcrResult> operation,SoftwareBitmap bitmap) {
        try {operation.Close();} catch { }
        try {bitmap.Dispose();} catch { }
    }
    static OcrEngine CreateEngine() {
        List<Language> available=new List<Language>();
        foreach(Language language in OcrEngine.AvailableRecognizerLanguages) available.Add(language);
        // A Chinese recognizer also handles embedded English words. Prefer it
        // over English-only recognition for the app's Chinese/English workflow.
        foreach(string prefix in new string[] {"zh-Hans","zh","en"}) {
            foreach(Language language in available) {
                if(!language.LanguageTag.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                OcrEngine chosen=OcrEngine.TryCreateFromLanguage(language);
                if(chosen!=null) return chosen;
            }
        }
        OcrEngine profile=OcrEngine.TryCreateFromUserProfileLanguages();
        if(profile!=null) return profile;
        foreach(Language language in available) {
            OcrEngine chosen=OcrEngine.TryCreateFromLanguage(language);
            if(chosen!=null) return chosen;
        }
        throw new InvalidOperationException("系统没有可用的 OCR 语言。请在 Windows 语言设置中添加中文或英文的光学字符识别功能。");
    }
    static void CheckDeadline(Stopwatch deadline,int milliseconds,CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        if(deadline.ElapsedMilliseconds>=milliseconds) throw new TimeoutException("文字识别超时，请缩小框选区域后重试。");
    }
    internal static Size FitSize(int width,int height,int maximumDimension) {
        if(width<=0 || height<=0 || maximumDimension<=0) throw new ArgumentOutOfRangeException("width");
        double scale=Math.Min(1d,Math.Min((double)maximumDimension/width,(double)maximumDimension/height));
        scale=Math.Min(scale,Math.Sqrt((double)MaximumWorkingPixels/((long)width*height)));
        return new Size(Math.Max(1,(int)Math.Floor(width*scale)),Math.Max(1,(int)Math.Floor(height*scale)));
    }
    internal static string NormalizeLine(string text) {
        if(string.IsNullOrWhiteSpace(text)) return "";
        text=CjkSpaces.Replace(text.Trim(),"");
        text=BeforePunctuation.Replace(text,"$1");
        return AfterOpeningPunctuation.Replace(text,"$1");
    }
}
}
