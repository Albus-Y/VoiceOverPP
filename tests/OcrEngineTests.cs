using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;

namespace ContinuousReader {
internal static class OcrEngineTests {
    static void Check(bool condition,string text) {
        if(!condition) throw new Exception(text);
        Console.WriteLine("PASS "+text);
    }
    static Bitmap Sample(string text) {
        Bitmap bitmap=new Bitmap(1800,240,PixelFormat.Format32bppArgb);
        using(Graphics graphics=Graphics.FromImage(bitmap)) {
            graphics.Clear(Color.White);
            using(Font font=new Font("Microsoft YaHei",32))
                graphics.DrawString(text,font,Brushes.Black,20,20);
        }
        return bitmap;
    }
    static int Main() {
        try {
            Check(ScreenOcr.NormalizeLine("屏 幕 框 选 ， Hello Windows 123 。")=="屏幕框选， Hello Windows 123。","汉字及标点空格合并，同时保留英文单词空格");
            Check(ScreenOcr.NormalizeLine("  “ 中 文 ” Hello world!  ")=="“中文” Hello world!","中文引号和首尾空格规范化");
            Check(ScreenOcr.NormalizeLine(" \t ")=="","空识别结果保持为空，不生成朗读内容");
            Check(ScreenOcr.FitSize(1920,1080,10000)==new Size(1920,1080),"普通屏幕区域保留原始分辨率");
            Size wide=ScreenOcr.FitSize(24000,1200,10000);
            Check(wide==new Size(10000,500),"超宽多屏区域按 OCR 最大边长同比缩小");
            Size large=ScreenOcr.FitSize(12000,12000,10000);
            Check((long)large.Width*large.Height<=16000000 && large.Width==large.Height,"大选区限制工作像素并保留比例，避免 x86 内存过载");
            using(Bitmap sample=Sample("屏幕框选朗读，离线识别文字。\nHello Windows 123")) {
                string recognized=ScreenOcr.Recognize(sample,CancellationToken.None);
                Check(recognized.Contains("屏幕框选朗读") && recognized.Contains("离线识别文字"),"本机离线 OCR 实际识别内存图片中的中文");
                Check(recognized.Contains("Hello Windows 123"),"中文 OCR 引擎同时识别英文及数字");
                Check(recognized.Contains(Environment.NewLine),"保留图片中文本行的顺序及换行");
                using(CancellationTokenSource canceled=new CancellationTokenSource()) {
                    canceled.Cancel(); bool observed=false;
                    try {ScreenOcr.Recognize(sample,canceled.Token);} catch(OperationCanceledException) {observed=true;}
                    Check(observed,"识别开始前取消不提交原生任务");
                }
            }
            using(Bitmap blank=Sample("")) {
                Check(ScreenOcr.Recognize(blank,CancellationToken.None)=="","空白区域实际识别结果为空");
            }
            using(Bitmap largeSample=new Bitmap(4000,3000,PixelFormat.Format32bppArgb)) {
                using(Graphics graphics=Graphics.FromImage(largeSample)) {
                    graphics.Clear(Color.White);
                    using(Font font=new Font("Microsoft YaHei",28))
                        for(int y=0;y<2800;y+=60) graphics.DrawString("这是用于验证取消和超时的文本区域。 Hello Windows 123",font,Brushes.Black,20,y);
                }
                using(CancellationTokenSource canceled=new CancellationTokenSource()) {
                    canceled.CancelAfter(10); bool observed=false;
                    Stopwatch watch=Stopwatch.StartNew();
                    try {ScreenOcr.Recognize(largeSample,canceled.Token);} catch(OperationCanceledException) {observed=true;}
                    Check(observed && watch.ElapsedMilliseconds<3000,"识别过程中取消及时返回");
                }
                bool timedOut=false;
                try {ScreenOcr.Recognize(largeSample,CancellationToken.None,1);} catch(TimeoutException) {timedOut=true;}
                Check(timedOut,"识别总时限包含预处理，不无限等待");
            }
            using(Bitmap finalSample=Sample("取消之后仍可继续识别 Hello again")) {
                Check(ScreenOcr.Recognize(finalSample,CancellationToken.None).Contains("Hello again"),"取消及超时后后续识别仍然正常");
            }
            Console.WriteLine("OCR 引擎测试全部通过。");
            return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
}
}
