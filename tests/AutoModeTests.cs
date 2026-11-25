using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

namespace ContinuousReader {
internal static class AutoModeTests {
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static int assertions;
    static void Check(bool condition,string text) {
        if(!condition) throw new Exception(text);
        assertions++; Console.WriteLine("PASS "+text);
    }
    static bool PumpUntil(Func<bool> condition,int milliseconds) {
        var elapsed=Stopwatch.StartNew();
        while(elapsed.ElapsedMilliseconds<milliseconds) {
            Application.DoEvents();
            if(condition()) return true;
            Thread.Sleep(5);
        }
        Application.DoEvents(); return condition();
    }
    static void PumpFor(int milliseconds) {PumpUntil(delegate {return false;},milliseconds);}
    static T Get<T>(object owner,string field) {return (T)owner.GetType().GetField(field,Private).GetValue(owner);}
    static void Set(object owner,string field,object value) {owner.GetType().GetField(field,Private).SetValue(owner,value);}
    static object Call(object owner,string name,params object[] args) {
        try {return owner.GetType().GetMethod(name,Private).Invoke(owner,args);}
        catch(TargetInvocationException error) {throw error.InnerException;}
    }
    static T Bind<T>(object owner,string method) where T:class {
        return Delegate.CreateDelegate(typeof(T),owner,owner.GetType().GetMethod(method,Private)) as T;
    }
    sealed class Device : WaveOutApi {
        readonly object gate=new object();
        readonly List<int> writes=new List<int>();
        IntPtr current;
        internal bool AutoComplete;
        internal int Count {get {lock(gate) return writes.Count;}}
        internal string Sequence {get {lock(gate) return string.Join(",",writes);}}
        internal override uint Open(out IntPtr device) {device=(IntPtr)1; return 0;}
        internal override uint Prepare(IntPtr device,IntPtr header,uint size) {return 0;}
        internal override uint Write(IntPtr device,IntPtr header,uint size) {
            lock(gate) {
                current=header;
                var value=(Header)Marshal.PtrToStructure(header,typeof(Header));
                writes.Add(Marshal.ReadByte(value.Data));
                if(AutoComplete) CompleteLocked();
                return 0;
            }
        }
        internal override uint Pause(IntPtr device) {return 0;}
        internal override uint Restart(IntPtr device) {return 0;}
        internal override uint Probe(IntPtr device) {return 0;}
        internal override uint Reset(IntPtr device) {lock(gate) {CompleteLocked(); return 0;}}
        internal override uint Unprepare(IntPtr device,IntPtr header,uint size) {lock(gate) {if(current==header) current=IntPtr.Zero; return 0;}}
        internal override uint Close(IntPtr device) {return 0;}
        internal void Complete() {lock(gate) CompleteLocked();}
        void CompleteLocked() {
            if(current==IntPtr.Zero) return;
            var value=(Header)Marshal.PtrToStructure(current,typeof(Header));
            value.Flags|=1; Marshal.StructureToPtr(value,current,false);
        }
    }
    sealed class CopySource : CaptureSource {
        uint sequence;
        internal string Text="C复制。";
        internal override IntPtr Foreground {get {return (IntPtr)1;}}
        internal override bool Modified {get {return false;}}
        internal override uint Sequence {get {return sequence;}}
        internal override uint OwnerProcess {get {return 1;}}
        internal override void Copy(string shortcut) {sequence++;}
        internal override string Read(IntPtr target) {return Text;}
    }
    sealed class Harness : IDisposable {
        readonly EventWaitHandle signal=new EventWaitHandle(false,EventResetMode.AutoReset);
        readonly object renderedGate=new object();
        readonly List<string> rendered=new List<string>();
        internal readonly MainForm Form;
        internal readonly Settings Settings;
        internal readonly SpeechService Speech;
        internal readonly AutoOcrWorkflow Auto;
        internal readonly Device Native=new Device();
        internal readonly CopySource Copy=new CopySource();
        internal int Notices,ManualCaptures;
        internal string Notice;
        internal bool FailCapture;
        internal readonly ManualResetEvent RecognitionEntered=new ManualResetEvent(false);
        internal volatile string Text="A原始。";
        internal string ManualText="M插读。";
        internal bool FailManual;
        internal int ManualErrors;
        internal volatile bool BlockRecognition,FailRecognition;
        internal int Captures,Calls,Opened,Closed;
        internal OcrRegionSettings OpenedRegion;
        internal Harness() {
            Settings=new Settings {AutoEnglish=false,OcrRegion=new OcrRegionSettings {X=10,Y=20,Width=300,Height=90,Layout="manual"}};
            Form=new MainForm(Settings,signal,delegate(OcrRegionSettings area) {
                OpenedRegion=area.Copy(); Interlocked.Increment(ref Opened);
                return new AutoCaptureSource(delegate(CancellationToken token) {
                    token.ThrowIfCancellationRequested(); Interlocked.Increment(ref Captures); return new Bitmap(8,8);
                },delegate {Interlocked.Increment(ref Closed);});
            },delegate(OcrRegionSettings area,CancellationToken token) {
                token.ThrowIfCancellationRequested(); Interlocked.Increment(ref ManualCaptures);
                if(FailCapture) throw new InvalidOperationException("注入截图错误");
                return new Bitmap(8,8);
            },delegate(string message) {Notice=message;Notices++;});
            // Hidden handle only: do not Show/OnShown, install hooks, acquire screenshots, or load voices.
            IntPtr handle=Form.Handle;
            Speech=new SpeechService("",Bind<Action<int,string,int>>(Form,"Report"),delegate {},
                delegate {return new AudioOutput(Native,delegate {});},delegate(string text,string voice,float speed,int volume,Func<bool> canceled) {
                    lock(renderedGate) rendered.Add(text);
                    var pcm=new byte[44100]; pcm[0]=(byte)text[0]; return pcm;
                });
            Set(Form,"speech",Speech);
            Set(Form,"capture",new SelectionCapture(Bind<Action<string>>(Form,"ReadCopied"),
                Bind<Action<string>>(Form,"CopyFailed"),delegate {return false;},Bind<Action>(Form,"RepeatLast"),Copy));
            var post=Bind<Action<Action>>(Form,"PostOcr");
            Auto=new AutoOcrWorkflow(delegate(Bitmap image,CancellationToken token) {
                Interlocked.Increment(ref Calls); string value=Text;
                if(BlockRecognition) {
                    RecognitionEntered.Set();
                    while(BlockRecognition) {token.ThrowIfCancellationRequested(); Thread.Sleep(5);}
                }
                token.ThrowIfCancellationRequested();
                if(FailRecognition) throw new InvalidOperationException("测试识别失败");
                return value;
            },post,Bind<Action<int,string,long>>(Form,"ObserveSubtitle"),Bind<Action<int,string>>(Form,"AutoOcrError"),delegate {},30);
            Set(Form,"autoOcr",Auto);
            Set(Form,"ocr",new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {
                if(FailManual) {Interlocked.Increment(ref ManualErrors);throw new InvalidOperationException("注入插读识别错误");}
                return ManualText;
            },post,Bind<Action<string>>(Form,"ReadRecognized"),Bind<Action<string>>(Form,"ManualOcrError")));
            if(!PumpUntil(delegate {return Get<bool>(Form,"ready");},3000)) throw new Exception("隐藏控制窗未接到语音就绪通知");
        }
        internal bool Active {get {return Get<bool>(Form,"autoMode");}}
        internal bool Paused {get {return Get<bool>(Form,"autoPaused");}}
        internal int SpeechId {get {return Get<int>(Form,"autoSpeechId");}}
        internal int OcrId {get {return Get<int>(Auto,"generation");}}
        internal string Status {get {return Get<Label>(Form,"status").Text;}}
        internal bool Rendered(string text) {lock(renderedGate) return rendered.Contains(text);}
        internal void SetRegion() {Call(Form,"SetAutoRegion",new OcrRegionSettings {X=500,Y=600,Width=400,Height=100,Layout="auto"});}
        internal void Start() {SetRegion(); Toggle();}
        internal void Key(int command) {
            Message m=Message.Create(Form.Handle,ContinuousReader.Native.CommandMessage,(IntPtr)command,(IntPtr)1);
            Call(Form,"WndProc",m);
        }
        internal void Toggle() {Call(Form,"ToggleAutoMode");}
        internal void Restart() {if(Active) Toggle(); Toggle();}
        internal int SelectManual() {return (int)Call(Form,"PrepareRegionCapture",false);}
        internal void SubmitManual(int ticket,bool cancel) {Call(Form,"SubmitManualSelection",ticket,cancel?null:new Bitmap(8,8));}
        internal void ClosedSource() {
            if(!PumpUntil(delegate {return Volatile.Read(ref Opened)==Volatile.Read(ref Closed);},3000)) throw new Exception("取消后截图来源未释放");
        }
        public void Dispose() {
            Set(Form,"exiting",true);
            Call(Form,"OnFormClosing",new FormClosingEventArgs(CloseReason.ApplicationExitCall,false));
            Form.Dispose(); signal.Dispose(); RecognitionEntered.Dispose();
        }
    }
    static void StartAndPauseResume() {
        using(var h=new Harness()) {
            h.Key(10);
            Check(h.Notices==1 && h.Notice.Contains("未选择字幕范围") && !h.Active && h.Opened==0,"未设字幕区域时 Q 弹出提示且不启动识别");
            h.Start(); Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"字幕首句开始播放");
            int id=h.SpeechId,calls=h.Calls;
            double before=h.Speech.StreamBufferedSeconds(id);
            h.Key(3);
            Check(h.Active && !h.Paused && h.Speech.Paused,"空格只暂停语音，字幕仍处于识别状态");
            h.Text="B暂停期间第一句。";
            Check(PumpUntil(delegate {return h.Speech.StreamBufferedSeconds(id)>before;},3000),"暂停期间第一句进入待播队列");
            double queued=h.Speech.StreamBufferedSeconds(id);
            h.Text="C暂停期间第二句。";
            Check(PumpUntil(delegate {return h.Speech.StreamBufferedSeconds(id)>queued;},3000),"暂停期间后续字幕按顺序追加");
            Check(h.Calls>calls && h.Native.Count==1 && h.SpeechId==id,"持续识别期间没有新声音输出，也没有替换播放流");
            h.Key(3);
            Check(!h.Speech.Paused && h.SpeechId==id && h.Native.Count==1,"恢复沿用暂停的音频及会话");
            h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==2;},3000),"当前句完成后读暂停期间第一句");
            h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000) && h.Native.Sequence=="65,66,67","暂停积累的字幕按出现顺序朗读");
            h.Key(10); h.ClosedSource(); calls=h.Calls; PumpFor(120);
            Check(!h.Active && !h.Speech.Active && h.Calls==calls,"再次按 Q 退出识别并清空待播声音");
            h.Key(10); Check(h.Active,"退出后 Q 可从已设区域重新开始");
            h.Key(3); h.Key(2); h.ClosedSource();
            Check(!h.Active && !h.Speech.Active,"X 在语音暂停期间仍彻底退出");
            h.Start(); h.Key(1); h.Key(10); PumpFor(120);
            Check(!h.Active && !h.Speech.Active && string.IsNullOrEmpty(h.Speech.LastReadText),"Q 退出会取消尚未完成的复制请求");

        }
    }
    static void SeekNextCaption() {
        using(var h=new Harness()) {
            h.Start(); Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"首条字幕已播放");
            h.Text="A原始。A后半。"; Check(PumpUntil(delegate {return h.Rendered("A后半。");},3000),"同条字幕的后半段已预合成");
            h.Text="B第二条。"; Check(PumpUntil(delegate {return h.Rendered("B第二条。");},3000),"下一条字幕已经排队");
            h.Key(5); Check(PumpUntil(delegate {return h.Native.Count==2;},3000) && h.Native.Sequence=="65,66","右键跳过整条字幕及其后半段");
            h.Key(5); h.Key(5); h.Text="B第二条。B补充。"; PumpFor(150);
            Check(h.Native.Count==2 && !h.Rendered("B补充。"),"等待新画面时连按不会跳过未来字幕或重读本条更新");
            h.Text="C第三条。";
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000) && h.Native.Sequence=="65,66,67","新字幕出现后自动接读");
            h.ManualText="M插读第一句。N插读第二句。"; h.SubmitManual(h.SelectManual(),false);
            Check(PumpUntil(delegate {return h.Native.Count==4;},3000),"字幕插读的第一句已播放");
            h.Key(5); Check(PumpUntil(delegate {return h.Native.Count==5;},3000),"插读中的右键按手动句子跳转");
            h.Text="D插读后。"; h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==6;},4000) && h.Native.Sequence=="65,66,67,77,78,68","跳句后的插读完成仍自动返回字幕");
        }
    }
    static void ResumeAfterManualWhilePaused() {
        using(var h=new Harness()) {
            h.Start(); Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"插读前字幕开始播放");
            h.Key(3); h.Key(1);
            Check(PumpUntil(delegate {return h.Native.Count==2;},3000),"暂停字幕语音期间 C 可临时朗读");
            h.Text="R返回后的画面。"; h.Native.Complete();
            Check(PumpUntil(delegate {return !h.Paused && h.Speech.CurrentId==h.SpeechId;},3000),"C 完成后恢复字幕识别");
            int calls=h.Calls; PumpFor(180);
            Check(h.Speech.Paused && h.Native.Count==2 && h.Calls>calls,"返回时字幕声音维持暂停并继续积累结果");
            h.Key(3);
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000) && h.Native.Sequence=="65,67,82","空格恢复后读返回期间积累的字幕");
        }
    }
    static void ManualReplacesAndReplay() {
        using(var h=new Harness()) {
            h.Native.AutoComplete=true;
            Call(h.Form,"StartReading","M manual history.",false);
            Check(PumpUntil(delegate {return !h.Speech.Active && h.Speech.LastReadText=="M manual history.";},3000),"手动历史正常保存");
            h.Native.AutoComplete=false; h.Start();
            Check(PumpUntil(delegate {return h.Native.Count==2;},4000),"字幕启动");
            h.Copy.Text=""; h.Key(1);
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000) && h.Active,"C 无新文字时临时重读历史，保留字幕模式");
            h.Text="R重读之后。"; h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==4;},3000),"历史重读结束返回字幕");
            h.Key(7);
            Check(PumpUntil(delegate {return h.Native.Count==5;},3000) && h.ManualCaptures==1 && h.Active,"A 通过截图入口进入临时插读");
            h.Text="T区域之后。"; h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==6;},3000) && h.Native.Sequence=="77,65,77,82,77,84","A 插读结束回到原字幕区域");
            h.FailCapture=true; h.Key(7);
            Check(PumpUntil(delegate {return !h.Paused;},3000) && h.Active,"A 截图失败后返回原字幕监测");
            h.FailCapture=false; h.ManualText=""; h.Key(7);
            Check(PumpUntil(delegate {return !h.Paused;},3000) && h.Active,"A 没有识别到文字时仍返回字幕");
            h.Copy.Text="N复制新文字。"; h.Key(1);
            Check(PumpUntil(delegate {return h.Native.Count==7;},3000) && h.Active,"C 有新文字时接管声音，保留字幕区域");
            int manual=h.Speech.CurrentId;
            h.Key(10); Call(h.Form,"Report",manual,"迟到完成",100); PumpFor(100);
            Check(!h.Active && !h.Speech.Active,"C 插读期间 Q 退出后，迟到结果不能恢复字幕");
        }
    }
    static void SwitchEngineAndSelectionRestore() {
        using(var h=new Harness()) {
            h.Start();
            Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"引擎切换测试已进入自动播放");
            Get<ComboBox>(h.Form,"ocrEngine").SelectedIndex=2;
            h.ClosedSource();
            Check(h.Active && h.Paused && !h.Speech.Active && h.Settings.OcrEngine=="small","更换 OCR 引擎会暂停自动识别与声音，保留恢复入口");
            int first=h.SpeechId; h.Restart();
            Check(h.SpeechId!=first && !h.Paused,"引擎切换后恢复使用新的语音会话");
            Check(PumpUntil(delegate {return h.Native.Count==2;},4000),"引擎切换恢复后重新读取当前字幕");
            Call(h.Form,"PauseAutoCore",true); h.ClosedSource(); int retained=h.SpeechId;
            Call(h.Form,"ResumeAuto");
            Check(!h.Paused && h.SpeechId==retained && !h.Speech.Paused,"模拟取消重新框选时保留原语音代号及播放进度");
            Call(h.Form,"PauseAutoCore",true); h.ClosedSource(); h.Speech.Stop();
            int calls=h.Calls;
            Call(h.Form,"ResumeAuto"); PumpFor(120);
            Check(h.Paused && h.Calls==calls && h.Status.Contains("保持暂停"),"取消框选时若原流已失败，保持暂停且不启动无效监测");
            h.Restart();
            Check(!h.Paused && h.Speech.Active && h.SpeechId!=retained,"无效流仍可通过显式恢复重建");
        }
    }
    static void ManualInterludeReturnsToSubtitles() {
        using(var h=new Harness()) {
            h.Start();
            Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"插读前字幕已经发声");
            int old=h.SpeechId,ticket=h.SelectManual(); PumpFor(120);
            Check(h.Active && !h.Paused && h.Speech.Active && !h.Speech.Paused && h.Speech.CurrentId==old,"S 拖选期间字幕继续使用原语音流");
            h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==2;},3000),"真实单次识别工作流提交插读声音");
            h.Text="B更新。"; int calls=h.Calls; PumpFor(150);
            Check(h.Calls==calls && h.Native.Sequence=="65,77","插读过程中自动字幕不会抢占声音");
            h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==3;},4000),"插读正常结束后自动读出更新字幕");
            Check(h.Active && !h.Paused && h.SpeechId!=old && h.Native.Sequence=="65,77,66","返回创建新的流且不重放旧字幕");
            Check(h.OpenedRegion.X==500 && h.Settings.OcrRegion.X==10,"返回原自动区域且不改变手动区域");
            ticket=h.SelectManual(); h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==4;},3000),"第二次插读仍可正常开始");
            h.Native.Complete();
            Check(PumpUntil(delegate {return !h.Paused;},3000),"第二次插读后自动返回");
            PumpFor(900);
            Check(h.Native.Count==4,"返回时字幕未变不会从头重读");
            h.Text="C之后。";
            Check(PumpUntil(delegate {return h.Native.Count==5;},4000),"返回后继续跟读后续更新");
        }
    }
    static void InterludeCancellationAndReplacement() {
        using(var h=new Harness()) {
            h.Start(); Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"取消测试字幕已开始");
            int old=h.SpeechId,ticket=h.SelectManual(); h.SubmitManual(ticket,true);
            Check(!h.Paused && h.Active && h.SpeechId==old && h.Speech.Active,"取消 S 框选保留原字幕流与队列");
            ticket=h.SelectManual(); h.ManualText=""; h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return !h.Paused;},3000),"空识别结果也自动返回");
            ticket=h.SelectManual(); h.FailManual=true; h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return !h.Paused;},3000) && h.ManualErrors==1 && h.Active,"识别失败后自动返回字幕监测");
            h.FailManual=false; h.ManualText="M第一次。";
            ticket=h.SelectManual(); h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==2;},3000),"连续 S 的第一次插读已开始");
            int first=h.Speech.CurrentId;
            ticket=h.SelectManual(); h.SubmitManual(ticket,true); PumpFor(100);
            Check(h.Paused && h.Speech.CurrentId==first && h.Speech.Active,"插读中取消新的框选，原插读继续");
            ticket=h.SelectManual(); h.ManualText="N替换。"; h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000),"连续 S 替换当前插读");
            Call(h.Form,"Report",first,"迟到完成",100); PumpFor(80);
            Check(h.Paused && h.Native.Count==3,"旧插读的迟到完成不能提前恢复字幕");
            h.Text="D当前。"; h.Native.Complete();
            Check(PumpUntil(delegate {return h.Native.Count==4;},4000) && h.Native.Sequence=="65,77,78,68","最后一次插读完成才返回当前字幕");
            ticket=h.SelectManual(); int replacement=h.SelectManual();
            h.SubmitManual(ticket,true);
            Check(!h.Paused && Get<bool>(h.Form,"manualSelectionPending"),"旧框选取消回调不能结束新框选");
            h.SubmitManual(replacement,true);
            Check(!h.Paused,"最新框选取消可以恢复字幕");
        }
    }
    static void InterludeExplicitActionsWin() {
        using(var h=new Harness()) {
            foreach(int command in new[]{2,10}) {
                h.Start(); int initial=h.Native.Count;
                Check(PumpUntil(delegate {return h.Native.Count>initial;},4000),"退出检查前字幕已开始");
                initial=h.Native.Count; h.SubmitManual(h.SelectManual(),false);
                Check(PumpUntil(delegate {return h.Native.Count>initial;},3000),"退出检查前插读已开始");
                int manual=h.Speech.CurrentId;
                h.Key(command); Call(h.Form,"Report",manual,"迟到完成",100); PumpFor(120);
                Check(!h.Active && !h.Speech.Active,"退出命令使插读和迟到返回失效");
            }
            h.Start(); int count=h.Native.Count;
            Check(PumpUntil(delegate {return h.Native.Count>count;},4000),"重新启动字幕");
            Call(h.Form,"PauseAuto");
            h.SubmitManual(h.SelectManual(),false); count=h.Native.Count;
            Check(PumpUntil(delegate {return h.Native.Count>count;},3000),"识别挂起时可插读");
            h.Native.Complete(); Check(PumpUntil(delegate {return !h.Speech.Active;},3000),"插读完成");
            Check(h.Paused && h.Active,"挂起状态不被插读自动恢复");
            h.Restart(); h.SubmitManual(h.SelectManual(),false);
            Check(PumpUntil(delegate {return h.Speech.CurrentId!=h.SpeechId;},3000),"锁屏前插读已开始");
            Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.SessionLock)); PumpFor(100);
            Check(h.Paused && !h.Speech.Active,"锁屏终止插读和返回");
            Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.SessionUnlock)); PumpFor(100);
            Check(h.Paused && !h.Speech.Active,"解锁后保持挂起");
        }
    }
    static void DesktopInvalidationBeforeDispatch() {
        using(var h=new Harness()) {
            h.Start();
            Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"桌面事件测试已进入自动播放");
            h.BlockRecognition=true;
            Check(PumpUntil(delegate {return h.RecognitionEntered.WaitOne(0);},3000),"桌面事件发生时存在在途 OCR");
            int oldTicket=h.OcrId;
            Exception failure=null;
            var thread=new Thread(delegate() {
                try {Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.SessionLock));}
                catch(Exception error) {failure=error;}
            });
            thread.Start();
            Check(thread.Join(3000) && failure==null,"锁屏事件可从系统事件线程安全处理");
            Check(h.Speech.Paused && !h.Auto.IsCurrent(oldTicket),"尚未派发 UI 回调前已暂停声音并失效在途 OCR");
            int heldId=h.SpeechId;
            h.SetRegion();
            Check(h.SpeechId==heldId && h.Speech.Paused,"锁屏后迟到的框选确认在 UI 暂停回调之前也不能启动新流");
            Check(PumpUntil(delegate {return h.Paused;},3000),"派发后控制面板同步为暂停状态");
            h.ClosedSource(); int writes=h.Native.Count; PumpFor(120);
            Check(h.Native.Count==writes,"锁屏前的迟到结果不会重新发声");
            int calls=h.Calls;
            Call(h.Form,"StartAuto"); Call(h.Form,"ResumeAuto"); PumpFor(80);
            Check(h.Paused && h.SpeechId==heldId && h.Calls==calls,"桌面仍锁定时普通恢复和取消框选恢复都不能重开监测");
            Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.SessionUnlock)); PumpFor(60);
            Check(h.Paused,"解锁不会擅自恢复自动识别");
            h.BlockRecognition=false; h.Text="E解锁。"; h.Restart();
            Check(PumpUntil(delegate {return h.Native.Count==writes+1;},4000),"明确恢复后从解锁时的当前画面读取");
            Call(h.Form,"OnDisplaySettingsChanged",null,EventArgs.Empty);
            Check(PumpUntil(delegate {return h.Paused;},3000) && !h.Speech.Active,"显示器设置事件也会暂停识别和声音");
        }
        using(var h=new Harness()) {
            Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.RemoteDisconnect));
            h.Start(); PumpFor(80);
            Check(!h.Active && h.Opened==0 && !h.Speech.Active,"未开启过自动模式时，断开的桌面也会拒绝迟到启动");
            Call(h.Form,"OnSessionSwitch",null,new SessionSwitchEventArgs(SessionSwitchReason.RemoteConnect));
            Check(!h.Active,"远程重新连接只解除桌面阻止，不自动开始识别");
            h.Start();
            Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"桌面重新连接后用户明确开启自动模式仍可正常使用");
        }
    }
    static void InterludeErrorsAndNewCommands() {
        using(var h=new Harness()) {
            h.Start(); Check(PumpUntil(delegate {return h.Native.Count==1;},4000),"其他边界测试字幕已开始");
            int ticket=h.SelectManual(); h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==2;},3000),"引擎切换前插读已开始");
            Get<ComboBox>(h.Form,"ocrEngine").SelectedIndex=2; PumpFor(100);
            Check(h.Active && h.Paused && !h.Speech.Active && !Get<bool>(h.Form,"manualInterlude"),"插读时切引擎取消返回并保持暂停");
            h.Restart(); ticket=h.SelectManual(); h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==3;},3000),"播放错误前插读已开始");
            Call(h.Form,"Report",h.Speech.CurrentId,"注入语音错误",-1); PumpFor(100);
            Check(h.Paused && !h.Speech.Active && h.Status.Contains("注入语音错误"),"播放错误不会自动循环尝试而是暂停");
            h.Restart(); ticket=h.SelectManual(); h.SubmitManual(ticket,false);
            Check(PumpUntil(delegate {return h.Native.Count==4;},3000),"新 Q 前插读已开始");
            int manual=h.Speech.CurrentId;
            h.Text="Z新区域。"; h.Start(); Call(h.Form,"Report",manual,"迟到完成",100);
            Check(PumpUntil(delegate {return h.Native.Count==5;},4000) && !h.Paused,"新 Q 启动后旧插读完成不能干扰新模式");
            ticket=h.SelectManual(); h.Toggle(); h.SubmitManual(ticket,false); PumpFor(100);
            Check(!h.Active && !h.Speech.Active && !Get<bool>(h.Form,"ocrBusy"),"框选期间退出使待提交框选失效");
        }
    }
    static void UiAcknowledgementAndErrors() {
        using(var h=new Harness()) {
            h.Start();
            // Deliberately do not pump the hidden form: exactly one observation may await UI delivery.
            Thread.Sleep(250);
            Check(h.Calls==1,"UI 暂不处理回调时 OCR 只保留一个待交付结果");
            Check(PumpUntil(delegate {return h.Calls>=2;},3000),"UI 确认交付后才继续下一帧识别");
            h.FailRecognition=true;
            Check(PumpUntil(delegate {return h.Paused;},3000) && !h.Speech.Active,"真实工作流识别异常经控制面板转为暂停");
            Check(h.Status.Contains("测试识别失败"),"异常原因保留在控制面板状态中");
            h.FailRecognition=false; h.Text="F恢复。"; h.Restart();
            Check(PumpUntil(delegate {return h.Rendered("F恢复。");},4000),"识别异常解除后显式恢复可继续工作");
            Check(!h.Form.Visible && Get<KeyboardHook>(h.Form,"hook")==null,"整个集成测试未显示窗口或安装键盘钩子");
        }
    }
    static void ClosingDisposesWorkers() {
        var h=new Harness(); h.Start();
        Check(PumpUntil(delegate {return h.Opened==1;},3000),"退出测试已打开注入截图来源");
        var elapsed=Stopwatch.StartNew(); h.Dispose();
        Check(elapsed.ElapsedMilliseconds<2500 && h.Closed==h.Opened,"主窗退出会释放自动截图来源并及时结束后台任务");
        Check(!h.Auto.IsCurrent(h.OcrId) && !h.Speech.Active,"退出后的 OCR 和语音状态均失效");
    }
    [STAThread] static int Main() {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try {
            StartAndPauseResume(); SeekNextCaption(); ResumeAfterManualWhilePaused(); ManualReplacesAndReplay(); SwitchEngineAndSelectionRestore();
            ManualInterludeReturnsToSubtitles(); InterludeCancellationAndReplacement(); InterludeExplicitActionsWin();
            InterludeErrorsAndNewCommands();
            DesktopInvalidationBeforeDispatch(); UiAcknowledgementAndErrors(); ClosingDisposesWorkers();
            Console.WriteLine("自动模式隐藏窗口整合测试通过："+assertions+" 项；未截图、未加载原生语音、未发声或安装键盘钩子。"); return 0;
        } catch(Exception error) {Console.Error.WriteLine(error); return 1;}
    }
}
}
