using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
namespace ContinuousReader {
internal static class ReplayTests {
    static void Check(bool condition,string text) {if(!condition) throw new Exception(text); Console.WriteLine("PASS "+text);}
    sealed class Source : CaptureSource {
        internal long Time;
        internal IntPtr Window=(IntPtr)1;
        internal uint Stamp=10;
        internal string Text="陈旧剪贴板";
        internal bool Held,Busy,CopyError;
        internal int Copies,Reads;
        internal string LastShortcut;
        internal Action DuringRead;
        internal override long Now {get {return Time;}}
        internal override IntPtr Foreground {get {return Window;}}
        internal override uint Sequence {get {return Stamp;}}
        internal override uint OwnerProcess {get {return 999;}} // Helper processes remain supported.
        internal override bool Modified {get {return Held;}}
        internal override void Copy(string shortcut) {LastShortcut=shortcut; Copies++; if(CopyError) throw new InvalidOperationException("测试复制被拒绝");}
        internal override string Read(IntPtr window) {Reads++; if(Busy) throw new ExternalException("测试占用"); if(DuringRead!=null) DuringRead(); return Text;}
    }
    sealed class Capture : IDisposable {
        internal readonly Source Source=new Source();
        internal readonly SelectionCapture Reader;
        internal int Missing,Errors,Success;
        internal string Text;
        internal Capture() {
            Reader=new SelectionCapture(delegate(string text) {Success++; Text=text;},delegate {Errors++;},delegate {return false;},delegate {Missing++;},Source);
        }
        internal void Copy() {Reader.Begin(Source.Window); Reader.Poll();}
        public void Dispose() {Reader.Dispose();}
    }
    internal static void Run(string resources) {CaptureTests(); HistoryTests(resources);}
    static void CaptureTests() {
        using(var c=new Capture()) {
            c.Copy(); Check(c.Source.LastShortcut=="ctrl-insert","复制默认发送 Ctrl+Insert");
            c.Reader.Begin(c.Source.Window,"ctrl-c"); c.Reader.Poll();
            Check(c.Source.LastShortcut=="ctrl-c","显式选择 Ctrl+C 进入相同的复制状态机");
            string option="ctrl-insert";
            c.Source.Held=true; c.Reader.Begin(c.Source.Window,option);
            option="ctrl-c"; c.Reader.Poll();
            c.Source.Held=false; c.Reader.Poll();
            Check(c.Source.LastShortcut=="ctrl-insert","等待快捷键释放时仍使用触发请求时的选择");
            c.Reader.Begin(c.Source.Window,option); c.Reader.Poll();
            Check(c.Source.LastShortcut=="ctrl-c","下一次请求使用新选择");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Time=2001; c.Reader.Poll(); c.Reader.Poll();
            Check(c.Missing==1 && c.Errors==0 && c.Success==0 && c.Source.Reads==0,"无新复制时只触发一次重读，绝不读取陈旧剪贴板");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Time=1900; c.Source.Stamp++; c.Source.Text="延迟复制的同一段文字"; c.Reader.Poll(); c.Reader.Poll();
            Check(c.Success==1 && c.Missing==0 && c.Errors==0,"复制延迟但在期限内更新时使用新选区，不误重读");
            c.Copy(); c.Source.Stamp++; c.Reader.Poll();
            Check(c.Success==2 && c.Missing==0,"相同正文再次复制仍视为有效新选区");
        }
        foreach(string text in new[]{"","\r\n\t "}) using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.Text=text; c.Reader.Poll();
            Check(c.Missing==1 && c.Errors==0 && c.Success==0,"没有文本或仅空白时走重读，不弹复制失败提示");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Time=2500; c.Source.Stamp++; c.Source.Text="定时器延迟时已到达的选区"; c.Reader.Poll();
            Check(c.Success==1 && c.Missing==0 && c.Errors==0,"定时器调度延迟跨过期限时先检查已复制的新文字，不误重播");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Busy=true; c.Source.Stamp++; c.Reader.Poll(); c.Source.Time=2001; c.Reader.Poll();
            Check(c.Errors==1 && c.Missing==0 && c.Success==0,"剪贴板已更新但一直占用时报告真实错误，不误重播");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.Busy=true; c.Reader.Poll(); c.Source.Time=100; c.Source.Busy=false; c.Source.Text="读取恢复"; c.Reader.Poll();
            Check(c.Success==1 && c.Errors==0 && c.Missing==0,"剪贴板短暂占用解除后仍正常取得选区");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Window=(IntPtr)2; c.Source.Time=2001; c.Reader.Poll();
            Check(c.Errors==1 && c.Missing==0 && c.Success==0,"复制等待期间切换窗口会取消，不重播旧内容");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.DuringRead=delegate {c.Source.Window=(IntPtr)2;}; c.Reader.Poll();
            Check(c.Errors==1 && c.Missing==0 && c.Success==0,"读取剪贴板时切换窗口也不会提交迟到结果");
        }
        using(var c=new Capture()) {
            c.Source.Held=true; c.Copy(); c.Source.Time=3001; c.Reader.Poll();
            Check(c.Source.Copies==0 && c.Errors==1 && c.Missing==0,"修饰键一直未释放时不注入复制、不重播");
        }
        using(var c=new Capture()) {
            c.Source.CopyError=true; c.Copy();
            Check(c.Errors==1 && c.Missing==0 && c.Success==0,"发送复制键失败时保持真实错误，不重播");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Reader.Cancel(); c.Source.Time=3000; c.Reader.Poll();
            Check(c.Missing==0 && c.Success==0 && c.Errors==0,"停止会取消等待中的无选区重读");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Window=(IntPtr)2; c.Copy(); c.Source.Stamp++; c.Source.Text="最后一个选区"; c.Reader.Poll();
            Check(c.Success==1 && c.Text=="最后一个选区" && c.Errors==0 && c.Missing==0,"连续触发复制只保留最后一个请求");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.DuringRead=delegate {c.Reader.Cancel();}; c.Reader.Poll();
            Check(c.Success==0 && c.Missing==0 && c.Errors==0,"读取过程发生取消时丢弃迟到结果");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.DuringRead=delegate {c.Reader.Begin(c.Source.Window);}; c.Reader.Poll();
            c.Source.DuringRead=null; c.Reader.Poll(); c.Source.Stamp++; c.Source.Text="新请求"; c.Reader.Poll();
            Check(c.Success==1 && c.Text=="新请求" && c.Errors==0 && c.Missing==0,"读取过程收到新请求时旧结果不会覆盖新请求");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.Time=2500;
            c.Source.DuringRead=delegate {c.Reader.Begin(c.Source.Window); throw new ExternalException("迟到的占用错误");}; c.Reader.Poll();
            c.Source.DuringRead=null; c.Reader.Poll(); c.Source.Stamp++; c.Source.Text="未被旧错误取消的新请求"; c.Reader.Poll();
            Check(c.Success==1 && c.Errors==0 && c.Missing==0,"旧请求迟到的剪贴板异常不会取消新请求");
        }
        using(var c=new Capture()) {
            c.Copy(); c.Source.Stamp++; c.Source.DuringRead=delegate {c.Source.Stamp++;}; c.Reader.Poll();
            Check(c.Success==0 && c.Missing==0,"读取期间剪贴板再次变化时不提交混合内容");
            c.Source.DuringRead=null; c.Reader.Poll();
            Check(c.Success==1 && c.Errors==0,"剪贴板稳定后再提交一次结果");
        }
        var source=new Source(); int error=0;
        using(var reader=new SelectionCapture(delegate {throw new InvalidOperationException("测试提交失败");},delegate {error++;},delegate {return false;},delegate {},source)) {
            reader.Begin(source.Window); reader.Poll(); source.Stamp++; reader.Poll(); reader.Poll();
            Check(error==1,"选区提交回调抛异常时只报告一次，不漏报或重复回调");
        }
    }
    sealed class Device : WaveOutApi {
        internal volatile bool Missing;
        internal override uint Open(out IntPtr device) {if(Missing) {device=IntPtr.Zero; return 6;} return base.Open(out device);}
    }
    static void HistoryTests(string resources) {
        var native=new Device(); string error=null,finalStatus=null; int completed=0;
        var firstSentences=new Dictionary<int,int>(); var observed=new object();
        Func<int,int> firstSentence=delegate(int request) {lock(observed) {int value; return firstSentences.TryGetValue(request,out value)?value:-1;}};
        using(var ready=new ManualResetEvent(false))
        using(var finished=new AutoResetEvent(false))
        using(var remembered=new AutoResetEvent(false))
        using(var speech=new SpeechService(resources,delegate(int id,string text,int percent) {
            if(id==0) ready.Set(); if(percent<0) {error=text; ready.Set(); finished.Set();}
            if(percent==100) {completed=id; finalStatus=text; finished.Set();}
        },delegate(string line) {
            if(line.StartsWith("history-save")) remembered.Set();
            if(line.StartsWith("audio-start")) {
                var match=System.Text.RegularExpressions.Regex.Match(line,@"id=(\d+).*sentence=(\d+)");
                if(match.Success) lock(observed) {
                    int request=int.Parse(match.Groups[1].Value);
                    if(!firstSentences.ContainsKey(request)) firstSentences.Add(request,int.Parse(match.Groups[2].Value));
                }
            }
        },delegate {return new AudioOutput(native,delegate {});})) {
            Check(ready.WaitOne(10000) && error==null,"历史重读测试服务就绪");
            string text; int initial=speech.CurrentId;
            var settings=new Settings {ChineseSpeed=3,EnglishSpeed=3};
            Check(speech.Repeat(settings,out text)==0 && text==null && speech.CurrentId==initial && !speech.Active,"首次无历史重读不创建任务，也不从剪贴板取旧内容");
            string original="这是第一句，重读应当从这里开始。第二句话用来验证跳转。";
            int id=speech.Read(original,settings);
            Check(remembered.WaitOne(10000) && speech.LastReadText==original,"只有原生输出已接受音频后才记住完整全文");
            speech.TogglePause(); Check(speech.Paused,"历史任务可以暂停");
            id=speech.Repeat(settings,out text);
            Check(id>0 && text==original && !speech.Paused,"暂停中重读解除暂停，创建全新的朗读任务");
            Check(finished.WaitOne(15000) && completed==id && error==null && firstSentence(id)==0,"暂停中重读从第一句开始并读完全文");
            id=speech.Repeat(settings,out text);
            Check(finished.WaitOne(15000) && completed==id && error==null,"已读完仍可再次重读");
            speech.Stop(); Check(speech.LastReadText==original,"停止保留上一次实际朗读的全文");
            id=speech.Repeat(settings,out text);
            Check(finished.WaitOne(15000) && completed==id && text==original,"停止后可从头重读");
            id=speech.Read("مرحبا",settings);
            Check(finished.WaitOne(10000) && completed==id && error==null && finalStatus.Contains("未能朗读") && speech.LastReadText==original,"全部漏读的文本给出提示并保留上一次朗读历史");
            speech.Read("---",settings);
            Check(finished.WaitOne(10000) && error==null && speech.LastReadText==original,"全静音符号不会覆盖实际朗读历史");
            native.Missing=true; speech.Read("音频故障的新文字。",settings);
            Check(finished.WaitOne(10000) && error!=null && speech.LastReadText==original,"没有输出设备的失败任务不会覆盖历史");
            native.Missing=false; error=null;
            for(int i=0;i<6;i++) id=speech.Repeat(settings,out text);
            Check(finished.WaitOne(15000) && completed==id && error==null && text==original,"快速多次重读仅完成最后一个任务，且不造成音频异常");
            remembered.Reset(); id=speech.Repeat(settings,out text);
            Check(remembered.WaitOne(10000) && speech.Move(1),"重读中仍可以跳到第二句");
            id=speech.Repeat(settings,out text);
            Check(finished.WaitOne(15000) && completed==id && firstSentence(id)==0 && text==original,"跳句后重读回到整篇开头，不误记剩余片段");
            string replacement="这是一段新的内容。";
            id=speech.Read(replacement,settings);
            Check(finished.WaitOne(10000) && completed==id && speech.LastReadText==replacement,"新的正文实际朗读后正确替换历史全文");
            id=speech.Repeat(settings,out text);
            Check(finished.WaitOne(10000) && completed==id && text==replacement && error==null,"重读使用最近的新全文，不会停留在旧历史");
        }
    }
}
}
