using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer=System.Windows.Forms.Timer;

namespace ContinuousReader {
internal static class Native {
    internal const int CommandMessage = 0x8001;
    internal const int StopHookMessage = 0x8002;
    internal const int ResetInputMessage = 0x8003;
    internal const int InputDiagnosticMessage = 0x8004;
    internal static readonly UIntPtr InputTag = new UIntPtr(0x43524452);
    [StructLayout(LayoutKind.Sequential)] internal struct KeyInfo { public uint Key, Scan, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] internal struct InputUnion {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        // INPUT must have the size of MOUSEINPUT, including on a 64-bit OS.
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseInput { public int X,Y; public uint Data,Flags,Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct Input { public uint Type; public InputUnion Data; }
    internal delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    internal delegate void WinEventProc(IntPtr hook,uint kind,IntPtr window,int objectId,int childId,uint thread,uint time);
    [DllImport("user32", SetLastError=true)] internal static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32")] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32", CharSet=CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern short GetKeyState(int key);
    [DllImport("user32")] internal static extern bool PostMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32",SetLastError=true)] internal static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEventProc callback,uint process,uint thread,uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32")] internal static extern int GetMessageTime();
    [StructLayout(LayoutKind.Sequential)] internal struct RawDevice { public ushort Page,Usage; public uint Flags; public IntPtr Window; }
    [StructLayout(LayoutKind.Sequential)] internal struct RawHeader { public uint Type,Size; public IntPtr Device; public UIntPtr WParam; }
    [StructLayout(LayoutKind.Sequential)] internal struct RawKeyboard { public ushort Scan,Flags,Reserved,Key; public uint Message,Extra; }
    [DllImport("user32",SetLastError=true)] internal static extern bool RegisterRawInputDevices(RawDevice[] devices,uint count,uint size);
    [DllImport("user32",SetLastError=true)] internal static extern uint GetRawInputData(IntPtr input,uint command,IntPtr buffer,ref uint bytes,uint headerSize);
    [DllImport("user32")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] internal static extern IntPtr GetClipboardOwner();
    [DllImport("user32",SetLastError=true)] internal static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32")] internal static extern bool CloseClipboard();
    [DllImport("user32",SetLastError=true)] internal static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32")] internal static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("kernel32",SetLastError=true)] internal static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32")] internal static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32", SetLastError=true)] static extern uint SendInput(uint count, Input[] input, int size);
    internal static bool Down(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }
    internal static uint ProcessOf(IntPtr window) { uint id; GetWindowThreadProcessId(window, out id); return id; }
    internal static Input[] CreateKeyInputs(params int[] keys) {
        Input[] input = new Input[keys.Length];
        for (int i=0; i<keys.Length; i++) {
            input[i].Type=1;
            input[i].Data.Keyboard=new KeyboardInput { Key=(ushort)Math.Abs(keys[i]), Flags=(keys[i]<0?2u:0u)|(Math.Abs(keys[i])==0x2D?1u:0u), Extra=InputTag };
        }
        return input;
    }
    internal static void Keys(params int[] keys) {
        Input[] input=CreateKeyInputs(keys);
        if (SendInput((uint)input.Length,input,Marshal.SizeOf(typeof(Input))) != input.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(),"无法发送复制按键；请检查目标窗口的权限级别。");
    }
}

internal struct KeyDecision { internal bool Swallow; internal int Command; }
// Track modifiers from events: GetAsyncKeyState is not reliable inside a low-level callback.
internal sealed class HotkeyState {
    bool caps, used, bypassCaps, tapCandidate;
    long lastCapsRelease;
    readonly Func<long> milliseconds;
    internal const int MultiPressTimeout=500; // NVDA keyboard.multiPressTimeout default.
    readonly bool[] held = new bool[256];
    readonly bool[] swallowed = new bool[256];
    internal HotkeyState() : this(delegate {return (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency);}) { }
    internal HotkeyState(Func<long> milliseconds) {this.milliseconds=milliseconds;}
    internal bool ChordHeld { get { return caps || swallowed[0x43] || swallowed[0x53] || swallowed[0x41] || swallowed[0x51]; } }
    internal bool IsDown(int key) { return key>=0 && key<held.Length && held[key]; }
    internal bool SwallowsHeld(int key) {return key==0x14?caps && !bypassCaps:swallowed[key];}
    internal void Reset() {
        caps=used=bypassCaps=tapCandidate=false; lastCapsRelease=0;
        Array.Clear(held,0,held.Length); Array.Clear(swallowed,0,swallowed.Length);
    }
    bool Shift {get {return held[0x10]||held[0xA0]||held[0xA1];}}
    bool OtherModifier {get {return held[0x11]||held[0x12]||held[0xA2]||held[0xA3]||held[0xA4]||held[0xA5]||held[0x5B]||held[0x5C];}}
    internal KeyDecision Process(int vk,bool down,bool up) {
        if(vk<0 || vk>=256) return new KeyDecision();
        bool wasDown=held[vk];
        if(down) held[vk]=true; else if(up) held[vk]=false;
        if (vk==0x14) {
            if (down && !wasDown) {
                long elapsed=milliseconds()-lastCapsRelease;
                bypassCaps=tapCandidate && elapsed>=0 && elapsed<MultiPressTimeout;
                tapCandidate=false; caps=true; used=false;
            }
            if (up && caps) {
                bool passThrough=bypassCaps;
                // An unused first release arms the second press. A shortcut or the
                // second (normal) CapsLock press cannot arm another toggle.
                tapCandidate=!used && !bypassCaps;
                if(tapCandidate) lastCapsRelease=milliseconds();
                caps=false; bypassCaps=false;
                return new KeyDecision {Swallow=!passThrough};
            }
            // Pass both edges (and repeats) of the second press to Windows, just
            // as NVDA bypasses its modifier. No synthetic toggle on a single tap.
            return new KeyDecision {Swallow=!bypassCaps};
        }
        if(down) {tapCandidate=false; if(caps) used=true;}
        if (swallowed[vk]) {
            if (up) swallowed[vk]=false;
            return new KeyDecision {Swallow=true};
        }
        if (down && !wasDown && caps && !bypassCaps && !OtherModifier) {
            int command=vk==0x41 ? (Shift?8:7) : vk==0x51 ? (Shift?9:10) : Shift?0 : vk==0x43 ? 1 : vk==0x58 ? 2 : vk==0x20 ? 3 : vk==0x25 ? 4 : vk==0x27 ? 5 : vk==0x53 ? 6 : 0;
            if (command!=0) {
                used=true; swallowed[vk]=true;
                return new KeyDecision {Swallow=true,Command=command};
            }
        }
        return new KeyDecision();
    }
}

// Both input routes run on the same message-pump thread. Merge physical edges,
// not commands on a long debounce timer: two intentional taps must remain two taps.
internal sealed class KeyboardInputState {
    readonly HotkeyState keys;
    readonly bool[] haveTime=new bool[256],owned=new bool[256],hookHeld=new bool[256];
    readonly bool[] haveHookDown=new bool[256],haveHookUp=new bool[256];
    readonly uint[] latest=new uint[256],pressStart=new uint[256],hookDown=new uint[256],hookUp=new uint[256];
    internal KeyboardInputState() : this(new HotkeyState()) { }
    internal KeyboardInputState(HotkeyState keys) { this.keys=keys; }
    internal bool ChordHeld { get { return keys.ChordHeld; } }
    static int Distance(uint first,uint second) { return unchecked((int)(first-second)); }
    bool DuplicateRaw(int key,bool down,uint time) {
        bool have=down?haveHookDown[key]:haveHookUp[key];
        uint other=down?hookDown[key]:hookUp[key];
        if(!have) return false;
        // A new physical press after the previous release is never debounced.
        if(down && haveHookUp[key] && Distance(hookUp[key],other)>=0 && Distance(time,hookUp[key])>0) return false;
        if(!down && keys.IsDown(key) && Distance(pressStart[key],other)>0) return false;
        int difference=Distance(time,other);
        return difference>=-8 && difference<=8;
    }
    internal KeyDecision Process(int key,bool down,bool up,uint time,bool raw) {
        if(key<=0 || key>=255 || down==up) return new KeyDecision();
        bool wasHookHeld=hookHeld[key],wasOwned=owned[key];
        if(!raw) {
            if(down) { if(!wasHookHeld) {hookDown[key]=time;haveHookDown[key]=true;} hookHeld[key]=true; }
            if(up) {hookUp[key]=time;haveHookUp[key]=true;hookHeld[key]=false;owned[key]=false;}
        }
        bool stale=haveTime[key] && Distance(time,latest[key])<0;
        if(stale && !raw && down && !wasHookHeld && keys.IsDown(key)) {
            int age=Distance(time,pressStart[key]);
            if(age>=-8 && age<=8) owned[key]=keys.SwallowsHeld(key);
            return new KeyDecision {Swallow=owned[key]};
        }
        if(stale || (raw && DuplicateRaw(key,down,time)))
            return new KeyDecision {Swallow=!raw && wasOwned};
        bool wasDown=keys.IsDown(key);
        if(down && !wasDown) pressStart[key]=time;
        latest[key]=time; haveTime[key]=true;
        KeyDecision decision=keys.Process(key,down,up);
        if(!raw) {
            if(down && !wasHookHeld) {
                // If our hook first sees a repeat from a raw-only hold, let its
                // remaining edges through. The game's original down already passed.
                int age=Distance(time,pressStart[key]);
                owned[key]=decision.Swallow && (!wasDown || (age>=-8 && age<=8));
            }
            decision.Swallow=up?wasOwned:owned[key];
        } else decision.Swallow=false;
        return decision;
    }
    internal void Reset() {
        keys.Reset();
        foreach(bool[] values in new[]{haveTime,owned,hookHeld,haveHookDown,haveHookUp}) Array.Clear(values,0,values.Length);
    }
}

// Raw keyboard registration is a fallback for other applications. Registering it
// while our own window is foreground prevents Windows Magnifier's Win+Plus route
// on affected Windows builds, even though our low-level hook passes those keys.
internal sealed class RawKeyboardRegistration {
    readonly IntPtr window;
    readonly uint ownerProcess;
    readonly Func<Native.RawDevice[],bool> register;
    readonly Func<int> lastError;
    internal bool Registered {get;private set;}
    internal bool Suppressed {get;private set;}
    internal int Error {get;private set;}
    internal RawKeyboardRegistration(IntPtr window,uint ownerProcess,Func<Native.RawDevice[],bool> register,Func<int> lastError) {
        this.window=window;this.ownerProcess=ownerProcess;this.register=register;this.lastError=lastError;
    }
    internal void Update(uint foregroundProcess) {
        bool wanted=foregroundProcess!=0 && foregroundProcess!=ownerProcess;
        Suppressed=!wanted;
        if(wanted==Registered) {Error=0;return;}
        var devices=new[]{new Native.RawDevice {Page=1,Usage=6,Flags=wanted?0x100u:1u,Window=wanted?window:IntPtr.Zero}};
        if(register(devices)) {Registered=wanted;Error=0;}
        else Error=lastError();
    }
}

internal static class RawKeyboardDecoder {
    internal static bool Decode(IntPtr buffer,uint bytes,out int key,out bool down) {
        key=0; down=false;
        int headerSize=Marshal.SizeOf(typeof(Native.RawHeader)),keyboardSize=Marshal.SizeOf(typeof(Native.RawKeyboard));
        if(buffer==IntPtr.Zero || bytes<headerSize+keyboardSize) return false;
        Native.RawHeader header=(Native.RawHeader)Marshal.PtrToStructure(buffer,typeof(Native.RawHeader));
        if(header.Type!=1 || header.Size<headerSize+keyboardSize || header.Size>bytes) return false;
        Native.RawKeyboard keyboard=(Native.RawKeyboard)Marshal.PtrToStructure(IntPtr.Add(buffer,headerSize),typeof(Native.RawKeyboard));
        if(keyboard.Scan==0xFF || keyboard.Key==0 || keyboard.Key>=255 || keyboard.Extra==Native.InputTag.ToUInt32()) return false;
        key=keyboard.Key; down=(keyboard.Flags&1)==0;
        if(key==0x10) key=keyboard.Scan==0x36?0xA1:0xA0;
        else if(key==0x11) key=(keyboard.Flags&2)!=0?0xA3:0xA2;
        else if(key==0x12) key=(keyboard.Flags&2)!=0?0xA5:0xA4;
        return true;
    }
}

// Called on the UI thread, never inside the low-level hook. Do not collect titles,
// text, ordinary key presses or full executable paths in input diagnostics.
internal static class InputDiagnostics {
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,uint process);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32",SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int kind,out int value,int size,out int needed);
    static string Elevation(uint process) {
        IntPtr handle=OpenProcess(0x1000,false,process),token=IntPtr.Zero;
        if(handle==IntPtr.Zero) return "unknown";
        try {
            if(!OpenProcessToken(handle,8,out token)) return "unknown";
            int value,needed;
            return GetTokenInformation(token,20,out value,4,out needed)?(value!=0?"yes":"no"):"unknown";
        } finally {if(token!=IntPtr.Zero)CloseHandle(token);CloseHandle(handle);}
    }
    internal static string Describe(IntPtr window) {
        uint process=Native.ProcessOf(window);string name="unknown";
        try {using(var target=Process.GetProcessById((int)process)) name=target.ProcessName;} catch { }
        return "pid="+process+" process="+name+" elevated="+Elevation(process);
    }
    internal static string Self {get {using(var process=Process.GetCurrentProcess()) return "self-elevated="+Elevation((uint)process.Id);}}
}

// Dedicated message pump: UI rendering, clipboard delays and hiding the form cannot block the hook.
internal sealed class KeyboardHook : IDisposable {
    sealed class PumpWindow : NativeWindow {
        readonly ApplicationContext context;
        readonly KeyboardHook owner;
        readonly IntPtr rawBuffer;
        readonly RawKeyboardRegistration registration;
        readonly Native.WinEventProc foregroundCallback;
        readonly IntPtr foregroundEvents;
        internal PumpWindow(ApplicationContext context,KeyboardHook owner) {
            this.context=context;this.owner=owner;
            CreateHandle(new CreateParams {Caption="ContinuousReaderHotkeys",Parent=new IntPtr(-3)});
            rawBuffer=Marshal.AllocHGlobal(64);
            registration=new RawKeyboardRegistration(Handle,Native.ProcessOf(Handle),
                delegate(Native.RawDevice[] devices) {return Native.RegisterRawInputDevices(devices,1,(uint)Marshal.SizeOf(typeof(Native.RawDevice)));},
                Marshal.GetLastWin32Error);
            // Out-of-context WinEvents run on this message-pump thread. React to
            // activation immediately, including dialogs and selection overlays.
            foregroundCallback=delegate {RefreshRawInput(Native.GetForegroundWindow());};
            foregroundEvents=Native.SetWinEventHook(3,3,IntPtr.Zero,foregroundCallback,0,0,0); // EVENT_SYSTEM_FOREGROUND
            RefreshRawInput(Native.GetForegroundWindow());
        }
        internal void RefreshRawInput(IntPtr foreground) {
            registration.Update(Native.ProcessOf(foreground));
            owner.rawReady=registration.Registered;
            owner.rawSuppressed=registration.Suppressed;
            owner.rawError=registration.Error;
        }
        protected override void WndProc(ref Message m) {
            if(m.Msg==Native.StopHookMessage) {context.ExitThread(); return;}
            if(m.Msg==Native.ResetInputMessage) {owner.state.Reset();owner.chordHeld=false;owner.suspended=m.WParam!=IntPtr.Zero;return;}
            if(m.Msg==0xFF && rawBuffer!=IntPtr.Zero) {
                uint bytes=64;
                uint copied=Native.GetRawInputData(m.LParam,0x10000003,rawBuffer,ref bytes,(uint)Marshal.SizeOf(typeof(Native.RawHeader)));
                int key;bool down;
                if(copied!=uint.MaxValue && copied<=64 && RawKeyboardDecoder.Decode(rawBuffer,copied,out key,out down))
                    owner.OnRaw(key,down,unchecked((uint)Native.GetMessageTime()));
            }
            // DefWindowProc must see WM_INPUT so Windows can clean up its packet.
            base.WndProc(ref m);
        }
        internal void Shutdown() {
            if(foregroundEvents!=IntPtr.Zero) Native.UnhookWinEvent(foregroundEvents);
            registration.Update(0);
            Marshal.FreeHGlobal(rawBuffer);DestroyHandle();
            GC.KeepAlive(foregroundCallback);
        }
    }
    readonly Native.HookProc callback;
    readonly IntPtr window;
    readonly Thread thread;
    readonly ManualResetEvent started=new ManualResetEvent(false);
    readonly KeyboardInputState state=new KeyboardInputState();
    IntPtr hook,pumpHandle;
    Exception startupError;
    volatile bool chordHeld,rawReady,rawSuppressed,suspended,hookReady;
    volatile int lastKey,lastSource,commands,rawError;
    uint lastHookPrefix,lastRawPrefix;
    bool haveHookPrefix,haveRawPrefix;
    uint latestHookCaps;
    bool haveHookCaps,renewRequested;
    long lastInstallTime;
    IntPtr lastForeground;
    long lastKeyTime;
    internal bool ChordHeld { get { return chordHeld; } }
    internal string TimingDiagnostic {get {return "hookTime="+latestHookCaps+" rawTime="+lastRawPrefix;}}
    internal string DiagnosticText {
        get {
            int key=lastKey;
            string routes=(hookReady?"钩子":"钩子待恢复")+" + "+(rawReady?"后台输入":rawSuppressed?"本程序前台，后台输入已让行":"后台输入不可用，代码 "+rawError);
            if(key==0) return routes+" · 尚未收到 CapsLock";
            return routes+" · 最近："+(lastSource==2?"后台输入":lastSource==1?"模拟按键":"键盘钩子")+" · 已触发 "+commands+" 次";
        }
    }
    internal KeyboardHook(IntPtr window) {
        this.window=window; callback=OnKey;
        thread=new Thread(Run) {IsBackground=true,Name="独立全局快捷键线程"}; thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if(!started.WaitOne(5000)) throw new InvalidOperationException("快捷键线程启动超时。");
        if(startupError!=null) throw new InvalidOperationException("无法启动快捷键监听。",startupError);
    }
    void Install() {
        lastInstallTime=Stopwatch.GetTimestamp();
        IntPtr fresh=Native.SetWindowsHookEx(13,callback,Native.GetModuleHandle(null),0);
        if(fresh==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),"无法注册全局快捷键。");
        IntPtr old=hook; hook=fresh;
        hookReady=true;
        if(old!=IntPtr.Zero) Native.UnhookWindowsHookEx(old);
    }
    void Run() {
        PumpWindow pump=null; Timer refresh=null;
        try {
            using(var context=new ApplicationContext()) {
                pump=new PumpWindow(context,this); pumpHandle=pump.Handle;
                try {Install();} catch {if(!rawReady) throw;}
                // Windows silently removes timed-out hooks; renewal recovers without restarting audio.
                int refreshTicks=0;
                refresh=new Timer {Interval=500};
                refresh.Tick+=delegate {
                    IntPtr foreground=Native.GetForegroundWindow();
                    // Also retry failed registrations and cover missed WinEvents.
                    pump.RefreshRawInput(foreground);
                    if(foreground!=lastForeground) {
                        lastForeground=foreground;renewRequested=true;
                        Native.PostMessage(window,Native.InputDiagnosticMessage,(IntPtr)3,foreground);
                    }
                    refreshTicks=Math.Min(30,refreshTicks+1);
                    long now=Stopwatch.GetTimestamp();
                    bool recover=renewRequested && now-lastInstallTime>=Stopwatch.Frequency;
                    bool periodic=refreshTicks>=30 && now-Interlocked.Read(ref lastKeyTime)>Stopwatch.Frequency*2;
                    if((recover || periodic) && !chordHeld) {
                        refreshTicks=0;
                        try {
                            Install();renewRequested=false;
                            if(recover) Native.PostMessage(window,Native.InputDiagnosticMessage,(IntPtr)4,foreground);
                        } catch(Exception ex) {ThreadPool.QueueUserWorkItem(delegate {ReaderLog.Write("hook-renew-error "+ex.Message);});}
                    }
                };
                refresh.Start(); started.Set(); Application.Run(context);
            }
        } catch(Exception ex) {startupError=ex; started.Set();}
        finally {if(refresh!=null)refresh.Dispose(); if(hook!=IntPtr.Zero)Native.UnhookWindowsHookEx(hook); if(pump!=null)pump.Shutdown();}
    }
    IntPtr OnKey(int code,IntPtr message,IntPtr data) {
        if(code<0) return Native.CallNextHookEx(hook,code,message,data);
        Native.KeyInfo key=(Native.KeyInfo)Marshal.PtrToStructure(data,typeof(Native.KeyInfo));
        if(key.Extra==Native.InputTag) return Native.CallNextHookEx(hook,code,message,data);
        if(suspended) return Native.CallNextHookEx(hook,code,message,data);
        int vk=(int)key.Key;
        bool down=message.ToInt32()==0x100 || message.ToInt32()==0x104;
        bool up=message.ToInt32()==0x101 || message.ToInt32()==0x105;
        KeyDecision decision=state.Process(vk,down,up,key.Time,false); chordHeld=state.ChordHeld;
        int source=(key.Flags&0x10)!=0?1:0;
        if(down && vk==0x14) {latestHookCaps=key.Time;haveHookCaps=true;renewRequested=false;}
        if(down && (vk==0x14 || decision.Command!=0)) {
            lastKey=vk; lastSource=source; Interlocked.Exchange(ref lastKeyTime,Stopwatch.GetTimestamp());
            if(vk==0x14 && (!haveHookPrefix || unchecked(key.Time-lastHookPrefix)>=1000)) {
                lastHookPrefix=key.Time;haveHookPrefix=true;Native.PostMessage(window,Native.InputDiagnosticMessage,(IntPtr)1,Native.GetForegroundWindow());
            }
        }
        Dispatch(decision.Command,source);
        return decision.Swallow?(IntPtr)1:Native.CallNextHookEx(hook,code,message,data);
    }
    void OnRaw(int key,bool down,uint time) {
        if(suspended) return;
        KeyDecision decision=state.Process(key,down,!down,time,true);chordHeld=state.ChordHeld;
        int hookDistance=unchecked((int)(time-latestHookCaps));
        if(down && key==0x14 && (!haveHookCaps || hookDistance<-8 || hookDistance>8)) renewRequested=true;
        if(down && (key==0x14 || decision.Command!=0)) {
            lastKey=key;lastSource=2;Interlocked.Exchange(ref lastKeyTime,Stopwatch.GetTimestamp());
            if(key==0x14 && (!haveRawPrefix || unchecked(time-lastRawPrefix)>=1000)) {
                lastRawPrefix=time;haveRawPrefix=true;Native.PostMessage(window,Native.InputDiagnosticMessage,(IntPtr)2,Native.GetForegroundWindow());
            }
        }
        Dispatch(decision.Command,2);
    }
    void Dispatch(int command,int source) {
        if(command==0) return;
        commands++;
        Native.PostMessage(window,Native.CommandMessage,(IntPtr)(command|(source==2?0x200:source==1?0x100:0)),Native.GetForegroundWindow());
    }
    internal void SuspendInput(bool suspend) {
        if(suspend) suspended=true;
        if(pumpHandle!=IntPtr.Zero) Native.PostMessage(pumpHandle,Native.ResetInputMessage,suspend?(IntPtr)1:IntPtr.Zero,IntPtr.Zero);
    }
    public void Dispose() {
        if(pumpHandle!=IntPtr.Zero) Native.PostMessage(pumpHandle,Native.StopHookMessage,IntPtr.Zero,IntPtr.Zero);
        if(thread.Join(3000)) started.Dispose(); GC.KeepAlive(callback);
    }
}

internal static class ClipboardText {
    // Same data path as NVDA api.getClipData: OpenClipboard + CF_UNICODETEXT.
    internal static string Read(IntPtr window) {
        if(!Native.OpenClipboard(window)) throw new ExternalException("剪贴板暂时被占用，请稍后重试。");
        try {
            if(!Native.IsClipboardFormatAvailable(13)) return "";
            IntPtr handle=Native.GetClipboardData(13);
            if(handle==IntPtr.Zero) return "";
            IntPtr data=Native.GlobalLock(handle);
            if(data==IntPtr.Zero) throw new ExternalException("无法读取剪贴板文本。");
            try {return Marshal.PtrToStringUni(data)??"";} finally {Native.GlobalUnlock(handle);}
        } finally {Native.CloseClipboard();}
    }
}

// Injectable OS boundary: capture timing/clipboard races can be tested while the
// desktop is locked, without sending keys or altering the user's clipboard.
internal class CaptureSource {
    readonly Action<int[]> sendKeys;
    internal CaptureSource():this(Native.Keys) {}
    internal CaptureSource(Action<int[]> sendKeys) {this.sendKeys=sendKeys;}
    internal virtual long Now { get {return (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency);} }
    internal virtual IntPtr Foreground { get {return Native.GetForegroundWindow();} }
    internal virtual uint Sequence { get {return Native.GetClipboardSequenceNumber();} }
    internal virtual uint OwnerProcess { get {return Native.ProcessOf(Native.GetClipboardOwner());} }
    internal virtual bool Modified { get {return Native.Down(0x11)||Native.Down(0x10)||Native.Down(0x12)||Native.Down(0x5B)||Native.Down(0x5C);} }
    internal virtual void Copy(string shortcut) {
        int key=Settings.NormalizeCopyShortcut(shortcut)=="ctrl-c"?0x43:0x2D;
        sendKeys(new[]{0x11,key,-key,-0x11});
    }
    internal virtual string Read(IntPtr target) {return ClipboardText.Read(target);}
}
internal sealed class SelectionCapture : IDisposable {
    readonly Timer timer=new Timer { Interval=20 };
    readonly Action<string> success, failure;
    readonly Action missing;
    readonly Func<bool> chordHeld;
    readonly CaptureSource source;
    IntPtr target;
    string copyShortcut;
    long deadline;
    uint sequence;
    bool copying,running,sawUpdate;
    int version;
    internal SelectionCapture(Action<string> success,Action<string> failure,Func<bool> chordHeld,Action missing)
        : this(success,failure,chordHeld,missing,new CaptureSource()) { }
    internal SelectionCapture(Action<string> success,Action<string> failure,Func<bool> chordHeld,Action missing,CaptureSource source) {
        this.success=success; this.failure=failure; this.chordHeld=chordHeld; this.missing=missing; this.source=source;
        timer.Tick+=delegate {Poll();};
    }
    internal void Begin(IntPtr foreground,string shortcut="ctrl-insert") {
        copyShortcut=Settings.NormalizeCopyShortcut(shortcut);
        version++; running=true; target=foreground; copying=false; sawUpdate=false; deadline=source.Now+3000;
        timer.Start();
        ReaderLog.Write("copy-request target="+foreground);
    }
    internal void Cancel() {running=false; version++; timer.Stop();}
    void Fail(string text) {Cancel(); failure(text);}
    void Missing(string reason) {Cancel(); ReaderLog.Write("copy-no-text reason="+reason); missing();}
    internal void Poll() {
        if(!running) return;
        int ticket=version;
        try {PollCore(ticket);}
        catch(Exception ex) {if(running && ticket==version) {ReaderLog.Write("capture-error "+ex); Fail("开始朗读失败："+ex.Message);}}
    }
    void PollCore(int ticket) {
        if(source.Foreground!=target) { Fail("复制前窗口发生变化，请重新选择文本并按 CapsLock+C。"); return; }
        if(!copying) {
            if(source.Now>deadline) {Fail("请松开快捷键后重试。"); return;}
            if(chordHeld()||source.Modified) return;
            sequence=source.Sequence; copying=true; deadline=source.Now+2000;
            source.Copy(copyShortcut);
            if(running && ticket==version) ReaderLog.Write("copy-sent sequence="+sequence);
            return;
        }
        bool expired=source.Now>deadline;
        uint fresh=source.Sequence;
        if(fresh==sequence) {
            if(expired) {
                if(sawUpdate) Fail("剪贴板暂时无法稳定读取，请重新选择文本后重试。");
                else Missing("unchanged");
            }
            return; // Never treat stale clipboard data as a new selection.
        }
        sawUpdate=true;
        string text;
        try {
            text=source.Read(target);
        } catch(ExternalException) {
            if(!running || ticket!=version) return;
            if(expired) Fail("剪贴板暂时无法稳定读取，请重新选择文本后重试。");
            return;
        }
        if(!running || ticket!=version) return;
        if(source.Foreground!=target) {Fail("复制时窗口发生变化，请重新选择文本并按 CapsLock+C。"); return;}
        if(source.Sequence!=fresh) {if(expired) Fail("剪贴板暂时无法稳定读取，请重新选择文本后重试。"); return;}
        if(string.IsNullOrWhiteSpace(text)) {Missing("empty"); return;}
        // Clipboard ownership may belong to a helper process (e.g. browsers).
        uint owner=source.OwnerProcess;
        Cancel(); ReaderLog.Write("copy-updated ownerPid="+owner);
        try {success(text);}
        catch(Exception ex) {ReaderLog.Write("capture-delivery-error "+ex); failure("开始朗读失败："+ex.Message);}
    }
    public void Dispose() {Cancel(); timer.Dispose();}
}
}
