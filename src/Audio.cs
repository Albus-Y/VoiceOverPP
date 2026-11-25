using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ContinuousReader {
// Native boundary: tests can inject WinMM errors without changing system devices.
internal class WaveOutApi {
    [StructLayout(LayoutKind.Sequential, Pack=2)] struct Format { public ushort Tag,Channels; public uint Rate,BytesPerSecond; public ushort Align,Bits,Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct Header { public IntPtr Data; public uint Length,Recorded; public UIntPtr User; public uint Flags,Loops; public IntPtr Next; public UIntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct Position { public uint Type,Value,Reserved; }
    [DllImport("winmm")] static extern uint waveOutOpen(out IntPtr device, uint id, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm")] static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutWrite(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutPause(IntPtr device);
    [DllImport("winmm")] static extern uint waveOutRestart(IntPtr device);
    [DllImport("winmm")] static extern uint waveOutReset(IntPtr device);
    [DllImport("winmm")] static extern uint waveOutClose(IntPtr device);
    [DllImport("winmm")] static extern uint waveOutGetPosition(IntPtr device, ref Position position, uint size);
    internal virtual uint Open(out IntPtr device) {
        Format format=new Format {Tag=1,Channels=1,Rate=22050,BytesPerSecond=44100,Align=2,Bits=16};
        return waveOutOpen(out device,0xFFFFFFFF,ref format,IntPtr.Zero,IntPtr.Zero,0);
    }
    internal virtual uint Prepare(IntPtr device,IntPtr header,uint size) {return waveOutPrepareHeader(device,header,size);}
    internal virtual uint Unprepare(IntPtr device,IntPtr header,uint size) {return waveOutUnprepareHeader(device,header,size);}
    internal virtual uint Write(IntPtr device,IntPtr header,uint size) {return waveOutWrite(device,header,size);}
    internal virtual uint Pause(IntPtr device) {return waveOutPause(device);}
    internal virtual uint Restart(IntPtr device) {return waveOutRestart(device);}
    internal virtual uint Reset(IntPtr device) {return waveOutReset(device);}
    internal virtual uint Close(IntPtr device) {return waveOutClose(device);}
    internal virtual uint Probe(IntPtr device) {
        Position position=new Position {Type=4}; // TIME_BYTES; only the result code is needed.
        return waveOutGetPosition(device,ref position,(uint)Marshal.SizeOf(typeof(Position)));
    }
}
internal sealed class AudioOutputException : InvalidOperationException {
    internal readonly uint Code;
    internal AudioOutputException(string operation,uint code) : base(
        "音频设备暂时不可用（"+operation+"，代码 "+code+"）。请确认耳机或扬声器已连接，再重新朗读。") {Code=code;}
}
internal sealed class AudioOutput : IDisposable {
    readonly object gate=new object();
    readonly WaveOutApi api;
    readonly Action<string> log;
    IntPtr device;
    bool paused,playing,reopen;
    volatile bool disposed;
    uint fault;
    string faultOperation;
    internal bool Paused { get { lock(gate) return paused; } }
    internal AudioOutput() : this(new WaveOutApi(),ReaderLog.Write) { }
    internal AudioOutput(WaveOutApi api,Action<string> log) {this.api=api; this.log=log;}
    void Check(uint result,string operation) {if(result!=0) throw new AudioOutputException(operation,result);}
    void MarkFault(uint result,string operation) {
        if(result==0) return;
        fault=result; faultOperation=operation;
        log("audio-device-error operation="+operation+" code="+result);
    }
    void CloseDevice() {
        if(device!=IntPtr.Zero) {
            uint result=api.Close(device);
            if(result!=0) log("audio-close-error code="+result);
            device=IntPtr.Zero;
        }
    }
    void EnsureOpen() {
        if(fault!=0 || reopen) CloseDevice();
        if(device==IntPtr.Zero) {
            IntPtr opened;
            Check(api.Open(out opened),"打开输出");
            device=opened; fault=0; reopen=false;
            log("audio-device-open");
        }
    }
    internal void Pause(bool value) {
        lock(gate) {
            if(disposed) return;
            paused=value;
            if(device!=IntPtr.Zero && fault==0)
                MarkFault(value?api.Pause(device):api.Restart(device),value?"暂停":"继续");
        }
    }
    internal void Stop() {
        lock(gate) {
            paused=false; reopen=true;
            // UI commands must still cancel/queue jobs when an old handle has died.
            if(device==IntPtr.Zero || disposed) return;
            if(fault==0) MarkFault(api.Reset(device),"停止");
            // Each new reading resolves WAVE_MAPPER again, including when the old
            // device is still valid but the user selected another default output.
            if(!playing) CloseDevice();
        }
    }
    internal void Play(byte[] pcm,Func<bool> canceled) {
        Play(pcm,canceled,delegate {});
    }
    internal void Play(byte[] pcm,Func<bool> canceled,Action started) {
        if(pcm.Length==0 || canceled()) return;
        bool notified=false;
        for(int attempt=0;attempt<2;attempt++) {
            try {PlayOnce(pcm,canceled,delegate {if(!notified) {notified=true; started();}}); return;}
            catch(AudioOutputException ex) {
                lock(gate) {MarkFault(ex.Code,"播放"); CloseDevice();}
                if(canceled() || disposed) return;
                if(attempt==1) throw;
                log("audio-recover retry=1 code="+ex.Code);
                for(int i=0;i<20;i++) {if(canceled() || disposed) return; Thread.Sleep(10);}
            }
        }
    }
    void PlayOnce(byte[] pcm,Func<bool> canceled,Action started) {
        IntPtr data=IntPtr.Zero,header=IntPtr.Zero,owner=IntPtr.Zero;
        uint size=(uint)Marshal.SizeOf(typeof(WaveOutApi.Header)); bool prepared=false;
        try {
            data=Marshal.AllocHGlobal(pcm.Length); Marshal.Copy(pcm,0,data,pcm.Length);
            header=Marshal.AllocHGlobal((int)size);
            Marshal.StructureToPtr(new WaveOutApi.Header {Data=data,Length=(uint)pcm.Length},header,false);
            lock(gate) {
                if(canceled() || disposed) return;
                EnsureOpen(); owner=device; playing=true;
                Check(api.Prepare(owner,header,size),"准备音频"); prepared=true;
                Check(paused?api.Pause(owner):api.Restart(owner),paused?"暂停":"继续");
                Check(api.Write(owner,header,size),"提交音频");
            }
            // Notify outside the audio lock: SpeechService commands acquire the
            // session lock before stopping audio, so the reverse order can deadlock.
            if(!canceled() && !disposed) started();
            var clock=Stopwatch.StartNew(); long last=0,unpaused=0,nextProbe=0;
            while(true) {
                lock(gate) {
                    if(canceled() || disposed) {MarkFault(api.Reset(owner),"取消播放"); return;}
                    if(fault!=0) throw new AudioOutputException(faultOperation,fault);
                    if((((WaveOutApi.Header)Marshal.PtrToStructure(header,typeof(WaveOutApi.Header))).Flags&1)!=0) break;
                    long now=clock.ElapsedMilliseconds;
                    if(!paused) unpaused+=now-last;
                    last=now;
                    if(now>=nextProbe) {
                        uint result=api.Probe(owner);
                        if(result!=8) Check(result,"检查输出"); // Position queries may be unsupported.
                        nextProbe=now+250;
                    }
                    if(unpaused>pcm.Length*1000L/44100+10000)
                        throw new AudioOutputException("等待音频完成超时",1);
                }
                Thread.Sleep(10);
            }
        } finally {
            bool safe=true;
            lock(gate) {
                if(prepared) {
                    if((((WaveOutApi.Header)Marshal.PtrToStructure(header,typeof(WaveOutApi.Header))).Flags&1)==0)
                        MarkFault(api.Reset(owner),"回收音频");
                    uint result=api.Unprepare(owner,header,size);
                    var cleanup=Stopwatch.StartNew();
                    while(result==33 && cleanup.ElapsedMilliseconds<250) {Thread.Sleep(5); result=api.Unprepare(owner,header,size);}
                    if(result!=0) {
                        MarkFault(result,"释放音频");
                        uint closed=api.Close(owner);
                        if(device==owner) device=IntPtr.Zero;
                        // Never free a buffer still owned by a broken native driver.
                        // Rare unreleasable allocations remain alive until process exit.
                        safe=closed==0 || closed==5 || result==5;
                        if(!safe) log("audio-buffer-retained unprepare="+result+" close="+closed+" bytes="+pcm.Length);
                    }
                }
                playing=false;
                if(disposed || reopen || fault!=0) CloseDevice();
            }
            if(safe) {
                if(header!=IntPtr.Zero) Marshal.FreeHGlobal(header);
                if(data!=IntPtr.Zero) Marshal.FreeHGlobal(data);
            }
        }
    }
    public void Dispose() {
        lock(gate) {
            if(disposed) return;
            disposed=true; paused=false;
            if(device!=IntPtr.Zero) {MarkFault(api.Reset(device),"关闭输出"); if(!playing) CloseDevice();}
        }
    }
}
}
