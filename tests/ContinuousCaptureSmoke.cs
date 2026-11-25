using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using ContinuousReader;
internal static class ContinuousCaptureSmoke {
    [MTAThread] static int Main(string[] args) {
        try {
            if(args.Length!=5) throw new ArgumentException("需要软件目录及实机测试区域 x y width height");
            OcrRegionSettings saved;
            using(ScreenDpi.Enter()) {
                var layout=CaptureLayout.Read();
                saved=new OcrRegionSettings {X=int.Parse(args[1]),Y=int.Parse(args[2]),Width=int.Parse(args[3]),Height=int.Parse(args[4]),Layout=layout.Signature};
            }
            var watch=Stopwatch.StartNew();var tracker=new SubtitleTracker(SubtitleWordBoundary.Find);
            using(var capture=new ContinuousRegionCapture(saved)) using(var ocr=new PortableOcr(args[0])) {
                for(int i=0;i<120;i++) {
                    long start=watch.ElapsedMilliseconds;
                    using(Bitmap image=capture.Capture(CancellationToken.None)) {
                        string text=ocr.Recognize("tiny",image,CancellationToken.None);
                        foreach(string part in tracker.Observe(text,watch.ElapsedMilliseconds,0)) Console.WriteLine("SUBTITLE "+part);
                        Console.WriteLine("FRAME {0} capture+ocr={1}ms size={2}x{3} chars={4}",i,watch.ElapsedMilliseconds-start,image.Width,image.Height,text.Length);
                    }
                    Thread.Sleep(200);
                }
            }
            Console.WriteLine("持续捕获实机探针完成，未保存图片。");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
