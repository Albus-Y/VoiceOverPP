using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
namespace ContinuousReader {
internal static class AudioRecoveryTests {
    // Normal calls still reach the real native device. Faults affect only this instance.
    sealed class Faults : WaveOutApi {
        internal int FailReset,FailWrite,FailProbe,FailPause,OpenCount,WriteCount;
        internal volatile bool NoDevice;
        internal readonly AutoResetEvent Wrote=new AutoResetEvent(false);
        internal override uint Open(out IntPtr device) {
            Interlocked.Increment(ref OpenCount);
            if(NoDevice) {device=IntPtr.Zero; return 6;}
            return base.Open(out device);
        }
        internal override uint Reset(IntPtr device) {
            uint result=base.Reset(device);
            return Interlocked.Exchange(ref FailReset,0)!=0?6:result;
        }
        internal override uint Write(IntPtr device,IntPtr header,uint size) {
            if(Interlocked.Exchange(ref FailWrite,0)!=0) return 6;
            uint result=base.Write(device,header,size);
            if(result==0) {Interlocked.Increment(ref WriteCount); Wrote.Set();}
            return result;
        }
        internal override uint Probe(IntPtr device) {
            return Interlocked.Exchange(ref FailProbe,0)!=0?6:base.Probe(device);
        }
        internal override uint Pause(IntPtr device) {
            return Interlocked.Exchange(ref FailPause,0)!=0?6:base.Pause(device);
        }
    }
    static void Check(bool value,string name) {if(!value) throw new Exception(name); Console.WriteLine("PASS "+name);}
    static bool Never() {return false;}
    internal static void Run(string resources) {
        var native=new Faults();
        using(var output=new AudioOutput(native,delegate {})) {
            Check(native.OpenCount==0,"未朗读时无需提前占用或打开音频设备");
            output.Play(new byte[4410],Never);
            native.FailReset=1;
            output.Stop(); // Exact screenshot path: old handle returns MMSYSERR_NODRIVER.
            output.Play(new byte[4410],Never);
            Check(native.OpenCount==2 && native.WriteCount==2,"旧输出停止返回代码6不会抛到调用方，随后重新打开并实际播放");
            native.FailWrite=1;
            output.Play(new byte[4410],Never);
            Check(native.OpenCount==3 && native.WriteCount==3,"提交音频失败时重开设备并重试当前片段");
            native.FailProbe=1;
            output.Play(new byte[4410],Never);
            Check(native.OpenCount==4 && native.WriteCount==5,"播放途中设备失效会重开并重播当前片段");
        }
        native=new Faults {NoDevice=true};
        using(var output=new AudioOutput(native,delegate {})) {
            var clock=Stopwatch.StartNew(); bool failed=false;
            try {output.Play(new byte[4410],Never);} catch(AudioOutputException ex) {failed=ex.Code==6;}
            Check(failed && native.OpenCount==2 && clock.ElapsedMilliseconds<2000,"持续没有设备时限次失败，不无限重试或卡住");
            native.NoDevice=false;
            output.Play(new byte[4410],Never);
            Check(native.WriteCount==1,"设备恢复后同一音频对象无需重启即可再次播放");
        }
        native=new Faults();
        using(var output=new AudioOutput(native,delegate {})) {
            output.Play(new byte[4410],Never); output.Stop();
            output.Play(new byte[4410],Never);
            Check(native.OpenCount==2,"即使旧设备仍有效，新朗读也会重新解析当前默认输出");
        }
        PauseRecovery(); CancelRecovery(); ServiceRecovery(resources);
    }
    static void PauseRecovery() {
        var native=new Faults();
        using(var output=new AudioOutput(native,delegate {})) {
            Exception error=null;
            var worker=new Thread(delegate() {try {output.Play(new byte[44100],Never);} catch(Exception ex) {error=ex;}});
            worker.Start();
            try {
                Check(native.Wrote.WaitOne(5000),"暂停恢复测试已开始原生播放");
                native.FailPause=1; output.Pause(true);
                Check(native.Wrote.WaitOne(5000) && output.Paused && native.OpenCount==2,"暂停时设备失效不会抛异常，恢复输出后保持暂停");
                Thread.Sleep(100);
                Check(worker.IsAlive && output.Paused,"自动恢复没有擅自解除暂停");
                output.Pause(false);
                Check(worker.Join(5000) && error==null,"用户恢复后原生音频正常完成");
            } finally {output.Dispose(); worker.Join(3000);}
        }
    }
    static void CancelRecovery() {
        var native=new Faults {FailProbe=1}; bool cancel=false; Exception error=null;
        using(var retry=new ManualResetEvent(false))
        using(var output=new AudioOutput(native,delegate(string line) {if(line.StartsWith("audio-recover")) retry.Set();})) {
            var worker=new Thread(delegate() {try {output.Play(new byte[44100],delegate {return Volatile.Read(ref cancel);});} catch(Exception ex) {error=ex;}});
            worker.Start();
            try {
                Check(retry.WaitOne(5000),"取消恢复测试进入设备重试阶段");
                Volatile.Write(ref cancel,true); output.Stop();
                Check(worker.Join(1000) && error==null && native.OpenCount==1,"恢复等待中仍能立即取消，不会重启已停止的朗读");
            } finally {Volatile.Write(ref cancel,true); output.Dispose(); worker.Join(3000);}
        }
    }
    static void ServiceRecovery(string resources) {
        var native=new Faults(); string error=null; int completed=0;
        using(var ready=new ManualResetEvent(false))
        using(var finished=new AutoResetEvent(false))
        using(var speech=new SpeechService(resources,delegate(int id,string text,int percent) {
            if(id==0) ready.Set();
            if(percent<0) {error=text; ready.Set(); finished.Set();}
            if(percent==100) {completed=id; finished.Set();}
        },delegate {},delegate {return new AudioOutput(native,delegate {});})) {
            Check(ready.WaitOne(10000) && error==null,"设备恢复测试语音服务就绪");
            int first=speech.Read("你好。",new Settings());
            Check(finished.WaitOne(10000) && completed==first && error==null,"设备故障前语音任务正常完成");
            native.FailReset=1;
            int second=speech.Read("恢复。",new Settings());
            Check(finished.WaitOne(10000) && completed==second && error==null && native.OpenCount==2,"复现截图调用链：新朗读重置返回6后任务仍排队并完成");
            native.NoDevice=true; native.FailReset=1;
            speech.Read("你好。",new Settings());
            Check(finished.WaitOne(10000) && error!=null && error.Contains("音频设备暂时不可用") && !speech.Active,"无可用输出时正常报告任务失败，语音线程继续存活");
            error=null; native.NoDevice=false;
            int last=speech.Read("好了。",new Settings());
            Check(finished.WaitOne(10000) && completed==last && error==null,"设备恢复后同一语音服务重新朗读成功");
        }
    }
}
}
