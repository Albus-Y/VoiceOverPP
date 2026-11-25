using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
namespace ContinuousReader {
internal static class OcrFaultTests {
    static int Main(string[] args) {
        try {
            string root=args[0],runtime=Path.Combine(root,"ocr","runtime");
            using(var image=new Bitmap(20,20)) {
                foreach(string mode in new[]{"crash","truncated","oversize","hang"}) {
                    File.WriteAllText(Path.Combine(runtime,"mode.txt"),mode);
                    using(var portable=new PortableOcr(root,1500)) {
                        bool rejected=false; var watch=Stopwatch.StartNew();
                        try {portable.Recognize("tiny",image,CancellationToken.None);}
                        catch(TimeoutException) {rejected=mode=="hang";}
                        catch(InvalidOperationException) {rejected=mode!="hang";}
                        if(!rejected || watch.ElapsedMilliseconds>5000) throw new Exception(mode+" 没有及时安全失败");
                        Console.WriteLine("PASS OCR 组件故障安全处理："+mode);
                    }
                }
            }
            return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
}
}
