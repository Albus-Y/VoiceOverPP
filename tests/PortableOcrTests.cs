using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace ContinuousReader {
internal static class PortableOcrTests {
    static int assertions;
    static void Check(bool value,string text) {assertions++; if(!value) throw new Exception(text); Console.WriteLine("PASS "+text);}
    static Settings FromJson(string json) {
        using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(json))) return (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
    }
    static void SettingsCompatibility() {
        Check(FromJson("{}").OcrEngine=="windows","旧设置缺少字段时默认 Windows OCR");
        foreach(string name in new[]{"windows","tiny","small"}) {
            var settings=FromJson("{\"OcrEngine\":\""+name+"\"}");
            using(var stream=new MemoryStream()) {
                new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream,settings);
                stream.Position=0;
                var copy=(Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                Check(copy.OcrEngine==name,"设置往返保存保留 "+name);
            }
            Settings snapshot=settings.Copy(); snapshot.OcrEngine="other";
            Check(settings.OcrEngine==name,"设置快照不影响原对象 "+name);
        }
        foreach(string value in new[]{null,"","Medium","../tiny","TINY"}) Check(Settings.NormalizeOcrEngine(value)=="windows","无效 OCR 设置安全回到 Windows");
        // This executable lives in tests/ or an isolated relocation directory.
        // Preserve even a pre-existing probe configuration byte-for-byte.
        byte[] previous=File.Exists(Settings.FilePath)?File.ReadAllBytes(Settings.FilePath):null;
        try {
            new Settings {OcrEngine="small"}.Save();
            Check(Settings.Load().OcrEngine=="small","实际磁盘保存/加载保留引擎选择");
            File.WriteAllText(Settings.FilePath,"{\"OcrEngine\":\"unknown\"}");
            Check(Settings.Load().OcrEngine=="windows","从磁盘加载无效选项时恢复默认");
        } finally {
            if(previous!=null) File.WriteAllBytes(Settings.FilePath,previous); else File.Delete(Settings.FilePath);
        }
    }
    static Bitmap English() {
        var image=new Bitmap(620,100);
        using(var graphics=Graphics.FromImage(image)) using(var font=new Font("Arial",28)) {
            graphics.Clear(Color.White); graphics.DrawString("Hello world 2026",font,Brushes.Black,12,20);
        }
        return image;
    }
    static Bitmap Chinese() {
        var image=new Bitmap(640,140);
        using(var graphics=Graphics.FromImage(image)) using(var font=new Font("Microsoft YaHei",36,FontStyle.Bold|FontStyle.Italic)) {
            graphics.Clear(Color.White); graphics.DrawString("离线识别测试",font,Brushes.Black,24,36);
        }
        return image;
    }
    static void RealEngines(string root) {
        using(var service=new OcrServiceForRoot(root)) using(var image=Chinese()) {
            foreach(string engine in new[]{"tiny","small","tiny","small"}) {
                var watch=Stopwatch.StartNew();
                string text=service.Recognize(engine,image,CancellationToken.None).Trim();
                Console.WriteLine(engine+" text="+text+" total-ms="+watch.ElapsedMilliseconds);
                Check(text=="离线识别测试",engine+" 正确识别内存生成的中文粗斜体文字");
            }
            using(var english=English()) foreach(string engine in new[]{"tiny","small"}) {
                string text=service.Recognize(engine,english,CancellationToken.None);
                Check(text.Replace(" ","").Contains("Helloworld2026"),engine+" 能识别少量英文与数字");
            }
            using(var blank=new Bitmap(160,100)) {
                using(var g=Graphics.FromImage(blank)) g.Clear(Color.White);
                Check(service.Recognize("tiny",blank,CancellationToken.None)=="","空白图返回空字符串，不重复旧文本");
            }
            using(var canceled=new CancellationTokenSource()) {
                canceled.Cancel(); bool caught=false;
                try {service.Recognize("small",image,canceled.Token);} catch(OperationCanceledException) {caught=true;}
                Check(caught,"已经取消的请求不启动识别");
            }
        }
        // Cancel during process startup/inference, then ensure a fresh request recovers.
        using(var portable=new PortableOcr(root)) using(var image=Chinese()) using(var cancel=new CancellationTokenSource()) {
            cancel.CancelAfter(30); bool caught=false;
            try {portable.Recognize("small",image,cancel.Token);} catch(OperationCanceledException) {caught=true;}
            Check(caught,"进行中的本地识别支持取消");
            Check(portable.Recognize("tiny",image,CancellationToken.None).Trim()=="离线识别测试","取消后下一次请求自动重启组件并成功");
        }
        using(var portable=new PortableOcr(root,10)) using(var image=Chinese()) {
            bool timed=false;
            try {portable.Recognize("tiny",image,CancellationToken.None);} catch(TimeoutException) {timed=true;}
            Check(timed,"原生组件超时会被终止并返回可处理提示");
        }
        using(var portable=new PortableOcr(root)) using(var image=Chinese()) {
            portable.Dispose(); bool caught=false;
            try {portable.Recognize("tiny",image,CancellationToken.None);} catch(ObjectDisposedException) {caught=true;}
            Check(caught,"退出后的识别请求不能创建孤立组件");
        }
        using(var portable=new PortableOcr(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")))) using(var image=Chinese()) {
            bool caught=false;
            try {portable.Recognize("tiny",image,CancellationToken.None);} catch(FileNotFoundException ex) {caught=ex.Message.Contains("Windows OCR");}
            Check(caught,"便携组件缺失时给出恢复目录或切回系统 OCR 的提示");
        }
    }
    // Relocation passes a different root without consulting the original installation.
    sealed class OcrServiceForRoot : IDisposable {
        readonly PortableOcr portable;
        internal OcrServiceForRoot(string root) {portable=new PortableOcr(root);}
        internal string Recognize(string engine,Bitmap image,CancellationToken token) {return portable.Recognize(engine,image,token);}
        public void Dispose() {portable.Dispose();}
    }
    static int Main(string[] args) {
        try {
            string root=args.Length>0?Path.GetFullPath(args[0]):Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).FullName;
            SettingsCompatibility(); RealEngines(root);
            Console.WriteLine("便携 OCR 测试通过："+assertions+" 项断言。"); return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
}
}
