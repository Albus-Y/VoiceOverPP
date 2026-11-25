using System;
using System.Runtime.InteropServices;

namespace ContinuousReader {
internal static class KeyboardInputTests {
    static int checks;
    static void Check(bool value,string name) {
        if(!value) throw new Exception(name);
        checks++; Console.WriteLine("PASS "+name);
    }
    sealed class Stream {
        internal long Now=1000;
        internal KeyboardInputState State;
        internal int Count,Last;
        internal Stream() { State=new KeyboardInputState(new HotkeyState(delegate {return Now;})); }
        internal KeyDecision Edge(int key,bool down,uint time,bool raw) {
            Now=time;
            var result=State.Process(key,down,!down,time,raw);
            if(result.Command!=0) {Count++;Last=result.Command;}
            return result;
        }
        internal void Both(int key,bool down,uint time,bool rawFirst) {
            Edge(key,down,time,rawFirst); Edge(key,down,time,!rawFirst);
        }
    }
    static void Routes() {
        foreach(bool raw in new[]{false,true}) {
            foreach(int key in new[]{0x43,0x58,0x20,0x25,0x27,0x53,0x51}) {
                var s=new Stream();
                var caps=s.Edge(0x14,true,1000,raw);
                var first=s.Edge(key,true,1010,raw);
                s.Edge(key,true,1100,raw); s.Edge(key,true,1200,raw);
                var capsUp=s.Edge(0x14,false,1250,raw);
                Check(s.State.ChordHeld==(key==0x43 || key==0x53 || key==0x51),"复制或框选需等待命令键释放 route="+raw+" key="+key);
                var up=s.Edge(key,false,1260,raw);
                Check(s.Count==1 && s.Last==(key==0x43?1:key==0x58?2:key==0x20?3:key==0x25?4:key==0x27?5:key==0x53?6:10),"单通道及长按仅触发一次 route="+raw+" key="+key);
                Check(!s.State.ChordHeld && caps.Swallow==!raw && first.Swallow==!raw && capsUp.Swallow==!raw && up.Swallow==!raw,"仅钩子拦截按下及释放 route="+raw+" key="+key);
            }
        }
        foreach(bool rawFirst in new[]{false,true}) {
            var s=new Stream();
            s.Both(0x14,true,1000,rawFirst);
            s.Both(0x20,true,1010,rawFirst);
            s.Both(0x20,true,1100,!rawFirst);
            s.Both(0x14,false,1120,!rawFirst);
            s.Both(0x20,false,1130,rawFirst);
            Check(s.Count==1 && !s.State.ChordHeld,"两路顺序交换不重复暂停或残留按住状态 rawFirst="+rawFirst);
            s.Both(0x14,true,1140,!rawFirst); s.Both(0x20,true,1150,!rawFirst);
            s.Both(0x20,false,1160,rawFirst);s.Both(0x14,false,1170,rawFirst);
            Check(s.Count==2,"快速第二次暂停保持有效，不使用命令级防抖 rawFirst="+rawFirst);
        }
    }
    static void DelaysAndMissingEdges() {
        foreach(bool rawFirst in new[]{false,true}) {
            var s=new Stream();
            s.Edge(0x14,true,1000,rawFirst);s.Edge(0x20,true,1010,rawFirst);
            s.Edge(0x20,false,1020,rawFirst);s.Edge(0x14,false,1030,rawFirst);
            s.Edge(0x14,true,1000,!rawFirst);s.Edge(0x20,true,1010,!rawFirst);
            s.Edge(0x20,false,1020,!rawFirst);s.Edge(0x14,false,1030,!rawFirst);
            Check(s.Count==1 && !s.State.ChordHeld,"延迟到达的另一通道整组按键不会重新播放 rawFirst="+rawFirst);
            s.Both(0x14,true,1100,rawFirst);s.Both(0x53,true,1110,!rawFirst);
            Check(s.Count==2 && s.Last==6,"延迟组结束后下一组快捷键仍有效 rawFirst="+rawFirst);
        }
        var mixed=new Stream();
        mixed.Edge(0x14,true,1000,false);mixed.Edge(0x53,true,1010,true);
        mixed.Edge(0x14,false,1020,true);mixed.Edge(0x53,false,1030,true);
        Check(mixed.Count==1 && mixed.Last==6 && !mixed.State.ChordHeld,"钩子只收到前缀时，后台输入补齐命令及释放");
        mixed.Edge(0x14,true,1100,true);mixed.Edge(0x20,true,1110,false);
        mixed.Edge(0x20,false,1120,false);mixed.Edge(0x14,false,1130,false);
        Check(mixed.Count==2 && mixed.Last==3 && !mixed.State.ChordHeld,"后台输入只收到前缀时，钩子补齐暂停");
        var owned=new Stream();
        owned.Edge(0x14,true,1000,false);owned.Edge(0x20,true,1010,false);
        owned.Edge(0x20,false,1020,true);
        Check(owned.Edge(0x20,false,1020,false).Swallow,"后台输入先收到释放，钩子仍成对拦截自己的按键");
        var unowned=new Stream();
        unowned.Edge(0x14,true,1000,true);unowned.Edge(0x20,true,1010,true);
        Check(!unowned.Edge(0x20,true,1300,false).Swallow && !unowned.Edge(0x20,false,1310,false).Swallow,"原始按下已透传，钩子中途恢复时不吞掉游戏的释放");
        Check(unowned.Count==1,"钩子恢复时的长按不再次暂停");
        var fast=new Stream();
        fast.Both(0x14,true,1000,false);fast.Both(0x20,true,1010,false);
        fast.Both(0x20,false,1020,false);fast.Edge(0x20,true,1022,true);
        Check(fast.Count==2,"一次释放后的新后台按下不会被八毫秒时钟容差误吞");
        fast.Edge(0x20,false,1024,true);fast.Edge(0x20,true,1026,true);
        Check(fast.Count==3,"新后台按下的释放不会被当成上一组的重复释放");
        var wrap=new Stream();
        wrap.Both(0x14,true,uint.MaxValue-10,false);wrap.Both(0x20,true,uint.MaxValue-2,true);
        wrap.Both(0x20,false,3,false);wrap.Both(0x14,false,4,true);
        Check(wrap.Count==1 && !wrap.State.ChordHeld,"系统运行时间的三十二位回绕不残留按键");
    }
    // All 70 interleavings that preserve ordering within each Windows route.
    // Raw-message and hook timestamps may have a small creation-time difference.
    static void Interleavings(int hookIndex,int rawIndex,int[] order,int length,int offset,ref int cases) {
        if(length==8) {
            var s=new Stream();int h=0,r=0;
            int[] keys={0x14,0x20,0x20,0x14};bool[] down={true,true,false,false};
            bool hookPaired=true;bool[] consumed=new bool[2];
            foreach(int source in order) {
                bool raw=source==1;int index=raw?r++:h++;
                var result=s.Edge(keys[index],down[index],(uint)(1000+index*20+(raw?offset:0)),raw);
                if(!raw) {
                    int slot=keys[index]==0x14?0:1;
                    if(down[index]) consumed[slot]=result.Swallow; else hookPaired&=result.Swallow==consumed[slot];
                }
            }
            if(s.Count!=1 || s.Last!=3 || s.State.ChordHeld || !hookPaired)
                throw new Exception("双通道时序失败 offset="+offset+" order="+string.Join(",",order));
            cases++; return;
        }
        if(hookIndex<4) {order[length]=0;Interleavings(hookIndex+1,rawIndex,order,length+1,offset,ref cases);}
        if(rawIndex<4) {order[length]=1;Interleavings(hookIndex,rawIndex+1,order,length+1,offset,ref cases);}
    }
    static void AllInterleavings() {
        // If an entire physical press has already completed through raw input,
        // a very late hook cannot retroactively consume it; no pairing required.
        int cases=0;
        foreach(int offset in new[]{-5,0,5}) Interleavings(0,0,new int[8],0,offset,ref cases);
        Check(cases==210,"两路按键的 210 种交错时序及时间微差只暂停一次");
    }
    static void ModifiersAndReset() {
        foreach(int modifier in new[]{0xA0,0xA1,0xA2,0xA3,0xA4,0xA5,0x5B,0x5C}) {
            var s=new Stream();
            s.Both(modifier,true,1000,false);s.Both(0x14,true,1010,true);s.Both(0x53,true,1020,false);
            Check(s.Count==0,"额外修饰键不误触发 key="+modifier);
            s.Both(0x53,false,1030,true);s.Both(modifier,false,1040,true);s.Both(0x53,true,1050,true);
            Check(s.Count==1,"额外修饰键释放后立即恢复 key="+modifier);
        }
        var tap=new Stream();
        tap.Both(0x14,true,1000,false);tap.Both(0x14,false,1010,true);
        Check(!tap.Edge(0x14,true,1100,false).Swallow,"两路输入下双击 CapsLock 第二次仍可切换大小写");
        tap.Edge(0x14,true,1100,true);
        Check(!tap.Edge(0x53,true,1110,false).Swallow && tap.Count==0,"双击旁路仍可正常输入 S");
        tap.Both(0x53,false,1120,false);tap.Edge(0x14,false,1130,true);
        Check(!tap.Edge(0x14,false,1130,false).Swallow,"双击旁路的释放成对透传");
        var reset=new Stream();
        reset.Both(0xA2,true,1000,true);reset.Both(0x14,true,1010,true);
        reset.State.Reset();
        Check(!reset.State.ChordHeld,"锁屏重置会清除按住状态");
        reset.Both(0x14,true,2000,false);reset.Both(0x53,true,2010,false);
        Check(reset.Count==1 && reset.Last==6,"解锁后无残留修饰键或双击状态");
    }
    static void MagnifierKeysPassThrough() {
        foreach(int win in new[]{0x5B,0x5C})
        foreach(int key in new[]{0xBB,0x6B,0xBD,0x6D})
        foreach(bool rawFirst in new[]{false,true}) {
            var s=new Stream();
            int[] keys={win,key,key,key,win};
            bool[] downs={true,true,true,false,false};
            bool passed=true;
            for(int i=0;i<keys.Length;i++) {
                uint time=(uint)(1000+i*20);
                passed&=!s.Edge(keys[i],downs[i],time,rawFirst).Swallow;
                passed&=!s.Edge(keys[i],downs[i],time,!rawFirst).Swallow;
            }
            Check(passed && s.Count==0 && !s.State.ChordHeld,
                "系统放大镜快捷键的按下、长按和释放全部透传 win="+win+" key="+key+" rawFirst="+rawFirst);
        }
    }
    static void RawInputForegroundTransitions() {
        const uint self=100,game=200;
        var window=new IntPtr(1234);
        int calls=0; bool succeed=true;
        Native.RawDevice requested=new Native.RawDevice();
        var registration=new RawKeyboardRegistration(window,self,delegate(Native.RawDevice[] devices) {
            calls++; requested=devices[0];
            Check(devices.Length==1 && requested.Page==1 && requested.Usage==6,"只调整键盘的原始输入注册");
            return succeed;
        },delegate {return 5;});
        registration.Update(self);
        Check(calls==0 && !registration.Registered && registration.Suppressed,"面板前台启动不注册原始键盘，系统放大快捷键可用");
        registration.Update(game);
        Check(calls==1 && registration.Registered && !registration.Suppressed && requested.Flags==0x100 && requested.Window==window,
            "切到游戏恢复 INPUTSINK 后台键盘及目标窗口");
        registration.Update(game+1); registration.Update(game);
        Check(calls==1,"在其他应用之间切换不重复注册");
        registration.Update(self);
        Check(calls==2 && !registration.Registered && registration.Suppressed && requested.Flags==1 && requested.Window==IntPtr.Zero,
            "返回同进程面板、对话框或框选窗口时按 Windows 要求移除注册，目标必须为空");
        registration.Update(self);
        Check(calls==2,"前台重复通知不重复移除");
        succeed=false; registration.Update(game);
        Check(!registration.Registered && registration.Error==5,"后台注册失败不误报已启用");
        succeed=true; registration.Update(game);
        Check(registration.Registered && registration.Error==0,"后续焦点检查可恢复失败的注册");
        succeed=false; registration.Update(self);
        Check(registration.Registered && registration.Error==5,"移除失败保留真实注册状态以便重试");
        succeed=true; registration.Update(self);
        Check(!registration.Registered && registration.Error==0,"前台移除失败后可以重试让行");
        registration.Update(game); registration.Update(0);
        Check(!registration.Registered && registration.Suppressed && requested.Window==IntPtr.Zero,
            "前台暂时为空或结束监听时移除注册");
    }
    static void Packets() {
        int h=Marshal.SizeOf(typeof(Native.RawHeader)),k=Marshal.SizeOf(typeof(Native.RawKeyboard));
        Check(h==(IntPtr.Size==4?16:24) && k==16,"RAWINPUT 结构与进程位数一致");
        IntPtr data=Marshal.AllocHGlobal(h+k);
        try {
            var header=new Native.RawHeader {Type=1,Size=(uint)(h+k)};
            var keyboard=new Native.RawKeyboard {Scan=0x1F,Key=0x53};
            int key;bool down;
            Marshal.StructureToPtr(header,data,false);Marshal.StructureToPtr(keyboard,IntPtr.Add(data,h),false);
            Check(RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down) && key==0x53 && down,"真实键盘包解析为 S 按下");
            keyboard.Flags=1;Marshal.StructureToPtr(keyboard,IntPtr.Add(data,h),false);
            Check(RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down) && !down,"BREAK 标记解析为释放");
            foreach(int vk in new[]{0x10,0x11,0x12}) foreach(bool right in new[]{false,true}) {
                keyboard.Key=(ushort)vk;keyboard.Scan=(ushort)(right?0x36:0x2A);keyboard.Flags=(ushort)(right?2:0);
                Marshal.StructureToPtr(keyboard,IntPtr.Add(data,h),false);
                Check(RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down) && key==(vk==0x10?0xA0:vk==0x11?0xA2:0xA4)+(right?1:0),"左右修饰键与低级钩子编码一致 vk="+vk+" right="+right);
            }
            keyboard.Key=0x53;keyboard.Extra=Native.InputTag.ToUInt32();Marshal.StructureToPtr(keyboard,IntPtr.Add(data,h),false);
            Check(!RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down),"排除本程序注入的复制按键");
            keyboard.Extra=0;keyboard.Scan=0xFF;Marshal.StructureToPtr(keyboard,IntPtr.Add(data,h),false);
            Check(!RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down),"键盘溢出包不会误触发");
            Check(!RawKeyboardDecoder.Decode(IntPtr.Zero,0,out key,out down) && !RawKeyboardDecoder.Decode(data,(uint)(h+k-1),out key,out down),"缺失或截断的数据不会越界读取");
            header.Type=0;Marshal.StructureToPtr(header,data,false);
            Check(!RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down),"鼠标包不会当成键盘");
            header.Type=1;header.Size=(uint)(h+k+1);Marshal.StructureToPtr(header,data,false);
            Check(!RawKeyboardDecoder.Decode(data,(uint)(h+k),out key,out down),"包声明大于实际缓冲区时拒绝读取");
        } finally {Marshal.FreeHGlobal(data);}
    }
    static void RegionHotkeys() {
        foreach(bool rawFirst in new[]{false,true}) foreach(int shift in new[]{0x10,0xA0,0xA1}) {
            var s=new Stream();
            s.Both(shift,true,1000,rawFirst); s.Both(0x14,true,1010,!rawFirst);s.Both(0x41,true,1020,rawFirst);
            Check(s.Count==1 && s.Last==8,"左右 Shift 与通用 Shift 均可设定区域 route="+rawFirst+" shift="+shift);
            s.Both(0x41,true,1030,!rawFirst);s.Both(shift,false,1040,rawFirst);s.Both(0x41,true,1050,rawFirst);
            Check(s.Count==1,"长按 A 或中途松开 Shift 不会变成直接朗读");
            s.Both(0x14,false,1060,!rawFirst);
            Check(s.State.ChordHeld,"先松 CapsLock 时仍等待 A 完整释放");
            s.Both(0x41,false,1070,rawFirst);
            Check(!s.State.ChordHeld,"设定区域组合键完整释放后无残留状态");
            s.Both(0x14,true,1100,rawFirst);s.Both(0x41,true,1110,!rawFirst);
            Check(s.Count==2 && s.Last==7,"设定结束后可立即按 CapsLock+A 识别区域");
            s.Both(0x41,false,1120,rawFirst);s.Both(0x14,false,1130,rawFirst);
        }
        foreach(int modifier in new[]{0xA2,0xA3,0xA4,0xA5,0x5B,0x5C}) {
            var s=new Stream();s.Both(modifier,true,1000,false);s.Both(0x14,true,1010,true);s.Both(0xA0,true,1020,false);s.Both(0x41,true,1030,true);
            Check(s.Count==0,"设置区域时仍拒绝额外 Ctrl / Alt / Win："+modifier);
        }
        var late=new Stream();late.Both(0x41,true,1000,false);late.Both(0x14,true,1010,false);late.Both(0xA0,true,1020,true);late.Both(0x41,true,1030,true);
        Check(late.Count==0,"原本按住 A 后补按修饰键，不从自动重复事件触发识别");
        int cases=0;
        foreach(int offset in new[]{-5,0,5}) RegionInterleavings(0,0,new int[12],0,offset,0x41,8,ref cases);
        Check(cases==2772,"三键组合的 2772 种双通道交错只设定一次区域，释放成对");
    }
    static void AutomaticHotkeys() {
        foreach(bool rawFirst in new[]{false,true}) foreach(int shift in new[]{0x10,0xA0,0xA1}) {
            var s=new Stream();s.Both(0x14,true,1000,rawFirst);s.Both(shift,true,1010,!rawFirst);s.Both(0x51,true,1020,rawFirst);
            Check(s.Count==1 && s.Last==9,"CapsLock+Shift+Q 设定字幕区域 route="+rawFirst+" shift="+shift);
            s.Both(0x51,true,1030,!rawFirst);s.Both(shift,false,1040,rawFirst);s.Both(0x51,true,1050,!rawFirst);
            Check(s.Count==1,"设区组合长按及中途释放 Shift 只触发一次");
            s.Both(0x14,false,1060,rawFirst);Check(s.State.ChordHeld,"自动模式等待 Q 释放");
            s.Both(0x51,false,1070,!rawFirst);Check(!s.State.ChordHeld,"自动模式释放后没有残留按键");
            s.Both(0x14,true,1100,rawFirst);s.Both(0x51,true,1110,!rawFirst);
            Check(s.Count==2 && s.Last==10,"CapsLock+Q 独立切换字幕朗读");
        }
        foreach(bool shifted in new[]{false,true}) foreach(int modifier in new[]{0x11,0x12,0xA2,0xA3,0xA4,0xA5,0x5B,0x5C}) {
            var s=new Stream();s.Both(modifier,true,1000,false);s.Both(0x14,true,1010,true);
            if(shifted)s.Both(0xA0,true,1020,false);
            s.Both(0x51,true,1030,true);Check(s.Count==0,"自动模式拒绝额外修饰键 key="+modifier+" shifted="+shifted);
        }
        var late=new Stream();late.Both(0x51,true,1000,false);late.Both(0x14,true,1010,false);late.Both(0xA1,true,1020,true);late.Both(0x51,true,1030,true);
        Check(late.Count==0,"先按住 Q 再补修饰键不从重复事件误触发");
        var tap=new Stream();tap.Both(0x14,true,1000,false);tap.Both(0x14,false,1010,true);tap.Both(0x14,true,1100,false);
        Check(!tap.Edge(0x51,true,1110,false).Swallow && tap.Count==0,"CapsLock 双击旁路仍正常输入 Q");
        int cases=0;foreach(int offset in new[]{-5,0,5})RegionInterleavings(0,0,new int[12],0,offset,0x51,9,ref cases);
        Check(cases==2772,"字幕设区三键组合 2772 种双通道交错仅触发一次，释放成对");
    }
    static void RegionInterleavings(int hookIndex,int rawIndex,int[] order,int length,int offset,int commandKey,int command,ref int cases) {
        if(length==12) {
            var s=new Stream();int h=0,r=0;
            int[] keys={0x14,0xA0,commandKey,commandKey,0xA0,0x14};bool[] down={true,true,true,false,false,false};
            bool paired=true;var swallowed=new bool[256];
            foreach(int source in order) {
                bool raw=source==1;int index=raw?r++:h++;
                var decision=s.Edge(keys[index],down[index],(uint)(1000+index*20+(raw?offset:0)),raw);
                if(!raw) {if(down[index]) swallowed[keys[index]]=decision.Swallow; else paired&=swallowed[keys[index]]==decision.Swallow;}
            }
            if(s.Count!=1 || s.Last!=command || s.State.ChordHeld || !paired) throw new Exception("三键双通道交错失败 key="+commandKey+" offset="+offset+" order="+string.Join(",",order));
            cases++;return;
        }
        if(hookIndex<6) {order[length]=0;RegionInterleavings(hookIndex+1,rawIndex,order,length+1,offset,commandKey,command,ref cases);}
        if(rawIndex<6) {order[length]=1;RegionInterleavings(hookIndex,rawIndex+1,order,length+1,offset,commandKey,command,ref cases);}
    }
    static void CopyShortcuts() {
        foreach(string value in new[]{null,"","unexpected","ctrl-insert","ctrl-c","CTRL-C"}) {
            int[] sent=null;
            var source=new CaptureSource(delegate(int[] keys) {sent=keys;});
            source.Copy(value);
            bool controlC=string.Equals(value,"ctrl-c",StringComparison.OrdinalIgnoreCase);
            int key=controlC?0x43:0x2D;
            Check(sent!=null && string.Join(",",sent)=="17,"+key+","+(-key)+",-17","复制发送完整的按下和释放组合："+value);
            Native.Input[] events=Native.CreateKeyInputs(sent);
            Check(events[0].Data.Keyboard.Flags==0 && events[3].Data.Keyboard.Flags==2 &&
                events[1].Data.Keyboard.Flags==(controlC?0u:1u) &&
                events[2].Data.Keyboard.Flags==(controlC?2u:3u),"Insert 扩展键和释放标记正确："+value);
            foreach(Native.Input input in events)
                Check(input.Data.Keyboard.Extra==Native.InputTag,"复制注入事件带自身标记，避免递归触发");
        }
        foreach(string json in new[]{"{}","{\"CopyShortcut\":null}","{\"CopyShortcut\":\"ctrl-c\"}","{\"CopyShortcut\":\"ctrl-insert\"}"}) {
            var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Settings));
            using(var input=new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))) {
                var settings=(Settings)serializer.ReadObject(input);
                string expected=json.Contains("ctrl-c")?"ctrl-c":"ctrl-insert";
                Check(Settings.NormalizeCopyShortcut(settings.CopyShortcut)==expected,"旧设置迁移和复制选择正确："+json);
                settings.CopyShortcut=expected;
                using(var output=new System.IO.MemoryStream()) {
                    serializer.WriteObject(output,settings); output.Position=0;
                    Check(((Settings)serializer.ReadObject(output)).CopyShortcut==expected,"保存再加载保留复制组合键");
                }
            }
        }
        Check(new Settings().CopyShortcut=="ctrl-insert","全新配置默认 Ctrl+Insert");
    }
    static int Main() {
        try {CopyShortcuts();Routes();DelaysAndMissingEdges();AllInterleavings();ModifiersAndReset();MagnifierKeysPassThrough();RawInputForegroundTransitions();Packets();RegionHotkeys();AutomaticHotkeys();Console.WriteLine("输入通道测试通过，断言 "+checks+" 项。");return 0;}
        catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
}
