using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ContinuousReader {
internal static class StreamingSpeechTests {
    static int assertions;
    static void Check(bool condition,string text) {
        if(!condition) throw new Exception(text);
        assertions++; Console.WriteLine("PASS "+text);
    }
    static bool Until(Func<bool> condition,int milliseconds) {
        var elapsed=Stopwatch.StartNew();
        while(elapsed.ElapsedMilliseconds<milliseconds) {if(condition()) return true; Thread.Sleep(5);}
        return condition();
    }
    sealed class Device : WaveOutApi {
        readonly object gate=new object();
        readonly List<int> writes=new List<int>();
        IntPtr header;
        internal int Opens,Resets;
        internal bool AutoComplete,FailWrites;
        bool paused;
        internal int Count {get {lock(gate) return writes.Count;}}
        internal string Sequence {get {lock(gate) return string.Join(",",writes);}}
        internal override uint Open(out IntPtr device) {device=(IntPtr)Interlocked.Increment(ref Opens); return 0;}
        internal override uint Prepare(IntPtr device,IntPtr value,uint size) {return 0;}
        internal override uint Write(IntPtr device,IntPtr value,uint size) {
            lock(gate) {
                if(FailWrites) return 6;
                header=value;
                Header buffer=(Header)Marshal.PtrToStructure(value,typeof(Header));
                writes.Add(Marshal.ReadByte(buffer.Data));
                if(AutoComplete && !paused) CompleteLocked();
                return 0;
            }
        }
        internal override uint Unprepare(IntPtr device,IntPtr value,uint size) {lock(gate) {if(header==value) header=IntPtr.Zero; return 0;}}
        internal override uint Pause(IntPtr device) {lock(gate) {paused=true; return 0;}}
        internal override uint Restart(IntPtr device) {lock(gate) {paused=false; if(AutoComplete) CompleteLocked(); return 0;}}
        internal override uint Reset(IntPtr device) {lock(gate) {Resets++; CompleteLocked(); return 0;}}
        internal override uint Close(IntPtr device) {return 0;}
        internal override uint Probe(IntPtr device) {return 0;}
        internal void Complete() {lock(gate) CompleteLocked();}
        void CompleteLocked() {
            if(header==IntPtr.Zero) return;
            Header buffer=(Header)Marshal.PtrToStructure(header,typeof(Header));
            buffer.Flags|=1; Marshal.StructureToPtr(buffer,header,false);
        }
    }
    sealed class Harness : IDisposable {
        readonly object gate=new object();
        readonly List<string> rendered=new List<string>();
        readonly List<string> renderedVoices=new List<string>();
        readonly List<int> completed=new List<int>();
        readonly List<string> errors=new List<string>();
        internal readonly Device Native=new Device();
        internal readonly ManualResetEvent Ready=new ManualResetEvent(false),Rendering=new ManualResetEvent(false),Release=new ManualResetEvent(false);
        internal readonly Settings Settings=new Settings {AutoEnglish=false,ChineseSpeed=2.5f};
        internal readonly SpeechService Speech;
        internal string BlockText,SilentText,SilentVoice,FailText;
        string status;
        internal bool IgnoreCancellation;
        internal int Concurrent,MaximumConcurrent;
        internal int Renders {get {lock(gate) return rendered.Count;}}
        internal int Errors {get {lock(gate) return errors.Count;}}
        internal string Error {get {lock(gate) return errors.Count==0?null:errors[errors.Count-1];}}
        internal string Status {get {lock(gate) return status;}}
        internal Harness() {
            Speech=new SpeechService("",delegate(int id,string text,int percent) {
                if(id==0) Ready.Set();
                lock(gate) {
                    status=text;
                    if(percent<0) {errors.Add(text); Ready.Set();}
                    if(percent==100) completed.Add(id);
                }
            },delegate {},delegate {return new AudioOutput(Native,delegate {});},Render);
            if(!Ready.WaitOne(3000) || Errors!=0) throw new Exception("假语音服务启动失败");
        }
        byte[] Render(string text,string voice,float speed,int volume,Func<bool> canceled) {
            int concurrent=Interlocked.Increment(ref Concurrent);
            if(concurrent>MaximumConcurrent) MaximumConcurrent=concurrent;
            try {
                lock(gate) {rendered.Add(text); renderedVoices.Add(voice);}
                if(text==BlockText) {
                    Rendering.Set();
                    while(!Release.WaitOne(5)) {if(!IgnoreCancellation && canceled()) return new byte[0];}
                }
                if(text==FailText) throw new InvalidOperationException("注入的合成失败");
                if(text==SilentText && (SilentVoice==null || voice==SilentVoice)) return new byte[0];
                var pcm=new byte[44100]; pcm[0]=(byte)text[0]; return pcm;
            } finally {Interlocked.Decrement(ref Concurrent);}
        }
        internal bool Done(int id) {lock(gate) return completed.Contains(id);}
        internal string Rendered {get {lock(gate) return string.Join("|",rendered);}}
        internal string RenderedVoices {get {lock(gate) return string.Join("|",renderedVoices);}}
        public void Dispose() {Release.Set(); Speech.Dispose(); Ready.Dispose(); Rendering.Dispose(); Release.Dispose();}
    }
    static void OrderedAppendAndPrefetch() {
        using(var h=new Harness()) {
            int id=h.Speech.BeginStream(h.Settings);
            Check(h.Speech.Active && !h.Speech.Paused,"自动会话无文字时保持活动并等待");
            Check(h.Speech.AppendStream(id,"A"),"第一段可以提交");
            Check(Until(delegate {return h.Native.Count==1;},3000),"第一段进入假音频设备");
            int resets=h.Native.Resets;
            Check(h.Speech.AppendStream(id,"B") && h.Speech.AppendStream(id,"C"),"播放期间可以继续追加两段");
            Check(Until(delegate {return h.Renders==3;},3000) && h.Native.Count==1,"第一段未播放完时已经预合成后续片段");
            Check(h.Speech.CurrentId==id && h.Native.Resets==resets,"追加不变更会话、不停止当前音频");
            Check(h.Speech.StreamBufferedSeconds(id)>=2.9,"缓冲时长包含正在播放和等待播放的音频");
            h.Native.Complete();
            Check(Until(delegate {return h.Native.Count==2;},3000),"第一段完成后接第二段");
            h.Native.Complete();
            Check(Until(delegate {return h.Native.Count==3;},3000),"第二段完成后接第三段");
            h.Native.Complete();
            Check(Until(delegate {return h.Speech.StreamBufferedSeconds(id)<.01;},3000),"全部播放后缓冲归零");
            Check(h.Native.Sequence=="65,66,67" && h.Native.Opens==1,"增量音频完整有序且复用同一输出设备");
            Check(h.Speech.Active && !h.Done(id) && !h.Speech.Move(1),"自动会话不误报整篇完成，也不使用手动跳句");
            Check(h.MaximumConcurrent==1 && h.Errors==0,"所有片段始终由单一合成 worker 处理");
        }
    }
    static void PauseBeforeAndDuringPlayback() {
        using(var h=new Harness()) {
            int id=h.Speech.BeginStream(h.Settings);
            Check(h.Speech.PauseStream(id,true) && h.Speech.Paused,"尚未收到第一段时即可暂停");
            h.Speech.AppendStream(id,"A"); Thread.Sleep(120);
            Check(h.Renders==0 && h.Native.Count==0,"暂停期间追加内容不会开始合成或播放");
            Check(h.Speech.PauseStream(id,false),"同一会话可解除暂停");
            Check(Until(delegate {return h.Native.Count==1;},3000),"解除暂停后第一段开始播放");
            h.Speech.PauseStream(id,true); h.Speech.AppendStream(id,"B"); Thread.Sleep(120);
            Check(h.Speech.Paused && h.Renders==1 && h.Native.Count==1,"播放中暂停会冻结音频及后续合成");
            h.Speech.PauseStream(id,false);
            Check(Until(delegate {return h.Renders==2;},3000),"解除暂停后继续预合成");
            h.Native.Complete();
            Check(Until(delegate {return h.Native.Count==2;},3000) && h.Native.Sequence=="65,66","暂停恢复保持原队列顺序");
            h.Native.Complete();
        }
    }
    static void FreshSessionDiscardsPausedTail() {
        using(var h=new Harness()) {
            h.BlockText="A";
            int old=h.Speech.BeginStream(h.Settings);
            h.Speech.AppendStream(old,"A");
            Check(h.Rendering.WaitOne(3000),"测试已进入尚未完成的合成");
            h.Speech.PauseStream(old,true); h.Release.Set(); Thread.Sleep(100);
            Check(h.Speech.Paused && h.Native.Count==0,"合成在暂停后返回也不能发声");
            int current=h.Speech.BeginStream(h.Settings);
            Check(!h.Speech.Paused && !h.Speech.AppendStream(old,"C") && !h.Speech.PauseStream(old,true),"重开流清除暂停并拒绝旧代号追加或暂停");
            h.Speech.AppendStream(current,"B");
            Check(Until(delegate {return h.Native.Count==1;},3000) && h.Native.Sequence=="66","重开流只播放当前画面内容，不播放旧合成结果");
            h.Native.Complete();
        }
        using(var h=new Harness()) {
            int old=h.Speech.BeginStream(h.Settings);
            h.Speech.AppendStream(old,"A");
            Check(Until(delegate {return h.Native.Count==1;},3000),"第二种恢复测试已播放旧内容");
            h.Speech.AppendStream(old,"B");
            Check(Until(delegate {return h.Renders==2;},3000),"旧队列已有等待播放的 PCM");
            h.Speech.PauseStream(old,true);
            int fresh=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(fresh,"C");
            Check(Until(delegate {return h.Native.Count==2;},3000) && h.Native.Sequence=="65,67","重新开始同时清除旧音频尾部和排队 PCM");
            h.Native.Complete();
        }
    }
    static void StopAndManualReplacement() {
        using(var h=new Harness()) {
            h.BlockText="A"; h.IgnoreCancellation=true;
            int old=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(old,"A");
            Check(h.Rendering.WaitOne(3000),"停止测试进入故意迟到的渲染");
            h.Speech.Stop(); h.Release.Set(); Thread.Sleep(100);
            Check(!h.Speech.Active && h.Native.Count==0 && !h.Speech.AppendStream(old,"B"),"停止使迟到合成和 OCR 追加全部失效");
            int manual=h.Speech.Read("C",h.Settings);
            Check(Until(delegate {return h.Native.Count==1;},3000) && h.Native.Sequence=="67","自动模式停止后手动朗读仍可正常启动");
            h.Native.Complete();
            Check(Until(delegate {return h.Done(manual);},3000) && h.Speech.LastReadText=="C","手动朗读仍保存完整重读历史并正常完成");
            int stream=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(stream,"B");
            Check(Until(delegate {return h.Native.Count==2;},3000),"可以再次进入自动模式");
            Check(h.Speech.LastReadText=="C","自动字幕片段不污染原有手动重读历史");
            string repeated; int repeat=h.Speech.Repeat(h.Settings,out repeated);
            Check(repeated=="C" && repeat!=stream && !h.Speech.AppendStream(stream,"A"),"原有重读入口仍替换当前会话并拒绝旧流");
            Check(Until(delegate {return h.Native.Count==3;},3000) && h.Native.Sequence=="67,66,67","手动重读停止正在播放的自动内容");
            h.Native.Complete();
            Check(Until(delegate {return h.Done(repeat);},3000),"自动与手动切换后手动任务可完成");
        }
        using(var h=new Harness()) {
            int first=h.Speech.Read("A",h.Settings);
            Check(Until(delegate {return h.Native.Count==1;},3000),"第一条普通手动请求已播放");
            int second=h.Speech.Read("B",h.Settings);
            Check(Until(delegate {return h.Native.Count==2;},3000) && h.Native.Resets>0,"第二条普通手动请求依旧立即停止上一条");
            h.Native.Complete();
            Check(Until(delegate {return h.Done(second);},3000) && !h.Done(first),"被替换的手动任务不会报告完成");
        }
    }
    static void BoundedQueueAndFailures() {
        using(var h=new Harness()) {
            int id=h.Speech.BeginStream(h.Settings);
            for(int i=0;i<12;i++) h.Speech.AppendStream(id,"A");
            Check(Until(delegate {return h.Native.Count==1 && h.Renders>=3;},3000),"预缓冲测试已准备足够音频");
            Thread.Sleep(120);
            Check(h.Renders==3,"播放受阻时只保留两个预合成片段，不无限生成 PCM");
            h.Speech.Stop();
            Check(h.Speech.StreamBufferedSeconds(id)==0,"停止清除当前缓冲估计");
        }
        using(var h=new Harness()) {
            int id=h.Speech.BeginStream(h.Settings); h.Speech.PauseStream(id,true);
            Check(h.Speech.AppendStream(id,new string('中',500000)),"文本队列能够完整保留到容量上限");
            bool rejected=false;
            try {h.Speech.AppendStream(id,"中");} catch(InvalidOperationException) {rejected=true;}
            Check(rejected && h.Speech.Paused && h.Native.Count==0,"达到容量上限明确报错，不静默丢弃已有内容");
        }
        using(var h=new Harness()) {
            h.SilentText="مرحبا";
            int id=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(id,h.SilentText,cue:1);
            Check(Until(delegate {return h.Status!=null && h.Status.Contains("有 1 处未能朗读");},3000) && h.Speech.Active && h.Errors==0,"字幕空音频计入漏读提示，会话继续等待新文字");
            Check(h.Speech.StreamBufferedSeconds(id)<.01,"字幕漏读释放文本缓冲");
            h.Native.AutoComplete=true;
            Check(h.Speech.AppendStream(id,"B",cue:2) && Until(delegate {return h.Native.Count==1;},3000) && h.Native.Sequence=="66","同一字幕会话接着朗读下一条文字");
        }
        using(var h=new Harness()) {
            h.Settings.AutoEnglish=true; h.SilentText="Demo Ömega"; h.SilentVoice="Samantha";
            h.Native.AutoComplete=true;
            int id=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(id,h.SilentText);
            Check(Until(delegate {return h.Native.Count==1;},3000) && h.Rendered=="Demo Ömega|Demo Ömega" && h.RenderedVoices=="Samantha|Daniel" && h.Errors==0,"字幕主声音无音频时，完整文本用同语种备用声音重试一次");
        }
        using(var h=new Harness()) {
            h.Settings.AutoEnglish=true; h.SilentText="A.";
            h.Native.AutoComplete=true;
            int id=h.Speech.Read("A. 后一句。",h.Settings);
            Check(Until(delegate {return h.Done(id);},3000) && h.Native.Count==1 && h.RenderedVoices=="Samantha|Daniel|Ting-Ting" && h.Errors==0,"备用声音也没有音频时只尝试一次，手动朗读继续读后文");
        }
        using(var h=new Harness()) {
            h.FailText="A";
            int id=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(id,"A");
            Check(Until(delegate {return h.Errors==1;},3000) && !h.Speech.Active && h.Renders==1 && h.Error.Contains("注入的合成失败"),"真实合成异常按错误报告并结束会话");
        }
        using(var h=new Harness()) {
            h.Native.FailWrites=true;
            int id=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(id,"A");
            Check(Until(delegate {return h.Errors==1;},3000) && !h.Speech.Active && h.Error.Contains("音频设备"),"播放线程的设备异常传回服务且只报告一次");
            h.Native.FailWrites=false; h.Native.AutoComplete=true;
            int next=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(next,"B");
            Check(Until(delegate {return h.Native.Count==1;},3000),"音频故障恢复后新流可正常发声");
        }
        using(var h=new Harness()) {
            h.BlockText="A"; h.FailText="A"; h.IgnoreCancellation=true;
            int old=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(old,"A");
            Check(h.Rendering.WaitOne(3000),"迟到错误测试已进入渲染");
            int next=h.Speech.BeginStream(h.Settings); h.Speech.AppendStream(next,"B"); h.Release.Set();
            Check(Until(delegate {return h.Native.Count==1;},3000) && h.Errors==0 && h.Native.Sequence=="66","旧代号的迟到合成异常不会污染新流");
            h.Native.Complete();
        }
    }
    static void DisposeWhilePaused() {
        var h=new Harness();
        int id=h.Speech.BeginStream(h.Settings); h.Speech.PauseStream(id,true); h.Speech.AppendStream(id,"A");
        var elapsed=Stopwatch.StartNew(); h.Dispose();
        Check(elapsed.ElapsedMilliseconds<2000 && h.Concurrent==0,"暂停和空闲等待可以及时退出，不遗留合成任务");
    }
    static int Main() {
        try {
            OrderedAppendAndPrefetch(); PauseBeforeAndDuringPlayback(); FreshSessionDiscardsPausedTail();
            StopAndManualReplacement(); BoundedQueueAndFailures(); DisposeWhilePaused();
            Console.WriteLine("自动朗读语音队列测试通过："+assertions+" 项；全部使用内存 PCM 和假设备，未播放声音。"); return 0;
        } catch(Exception error) {Console.Error.WriteLine(error); return 1;}
    }
}
}
