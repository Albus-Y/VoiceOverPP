using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
namespace ContinuousReader {
internal static class CoreTests {
    static void Check(bool condition,string name) {if(!condition) throw new Exception(name); Console.WriteLine("PASS "+name);}
    static void CapsLockTests() {
        long now=1000;
        HotkeyState keys=new HotkeyState(delegate{return now;});
        Check(keys.Process(0x14,true,false).Swallow && keys.Process(0x14,false,true).Swallow,"单击 CapsLock 两个按键沿均拦截");
        now+=499;
        Check(!keys.Process(0x14,true,false).Swallow,"500ms 内第二次按下交给 Windows 切换大小写");
        Check(!keys.Process(0x14,true,false).Swallow,"第二次按住的重复事件保持正常 CapsLock 语义");
        Check(!keys.Process(0x14,false,true).Swallow,"双击第二次松开完整透传");
        now+=100;
        Check(keys.Process(0x14,true,false).Swallow && keys.Process(0x14,false,true).Swallow,"第三次按下重新作为前缀，不连续切换");
        now+=500;
        Check(keys.Process(0x14,true,false).Swallow,"间隔达到 500ms 不算双击");
        keys.Process(0x14,false,true); now+=50;
        keys.Process(0x41,true,false); keys.Process(0x41,false,true);
        Check(keys.Process(0x14,true,false).Swallow,"中间输入其他键取消双击候选");
        Check(keys.Process(0x43,true,false).Command==1,"单击后仍可按住 CapsLock+C 朗读");
        Check(keys.Process(0x43,true,false).Command==0,"长按 C 不重复触发");
        Check(keys.Process(0x14,false,true).Swallow && keys.Process(0x43,false,true).Swallow && !keys.ChordHeld,"先松开前缀键也拦截组合键释放");
        now+=50;
        Check(keys.Process(0x14,true,false).Swallow,"执行快捷键后立即按 CapsLock 不误判双击");
        keys.Process(0x14,false,true); now+=600;
        keys=new HotkeyState(delegate{return now;});
        keys.Process(0x14,true,false); now+=3000;
        Check(keys.Process(0x14,true,false).Swallow,"第一次长按自动重复不切换大小写");
        Check(keys.Process(0x14,false,true).Swallow,"第一次长按松开仍拦截");
        now+=100;
        Check(!keys.Process(0x14,true,false).Swallow,"双击间隔从第一次松开开始计时");
        keys.Process(0x14,false,true); now+=100;
        keys.Process(0x14,true,false); keys.Process(0x51,true,false); keys.Process(0x51,false,true); keys.Process(0x14,false,true);
        now+=100;
        Check(keys.Process(0x14,true,false).Swallow,"未绑定的 CapsLock 组合键也取消双击候选");
        Check(keys.Process(0x20,true,false).Command==3,"新前缀周期仍可暂停");
        keys.Process(0x20,false,true); keys.Process(0x14,false,true);
        now+=100;
        Check(keys.Process(0x14,true,false).Swallow && keys.Process(0x58,true,false).Command==2,"连续暂停后紧接停止不误判双击");
        keys.Process(0x58,false,true); keys.Process(0x14,false,true);
        keys=new HotkeyState(delegate{return now;}); keys.Process(0x14,true,false);
        Check(keys.Process(0x25,true,false).Command==4,"CapsLock+左键 后退");
        Check(keys.Process(0x25,true,false).Command==0,"长按方向键不重复跳转");
        Check(keys.Process(0x25,false,true).Swallow,"后退方向键的释放也被拦截");
        Check(keys.Process(0x27,true,false).Command==5,"CapsLock+右键 前进");
        keys.Process(0x27,false,true);
        Check(keys.Process(0x26,true,false).Command==0 && keys.Process(0x28,true,false).Command==0,"上下方向键没有新增功能");
    }
    static void SentenceTests(Settings settings) {
        ReadingPlan plan=TextPlan.CreatePlan("第一句有 Hello world 和中文。第二句开始。",settings);
        Check(plan.SentenceStarts.Count==2,"中英文混排按文本句子建立跳转位置");
        Check(plan.Pieces.Count>2 && plan.Pieces[0].Sentence==0 && plan.Pieces[plan.SentenceStarts[1]].Sentence==1,"声音切换片段不被误当成一句");
        Check(TextPlan.Sentences("数值为 3.14，继续计算。下一句。").Count==2,"小数点不切断句子");
        Check(TextPlan.Sentences("Dr. Smith is here. Next sentence!").Count==2,"常见英文缩写不切断句子");
        Check(TextPlan.Sentences("他说：“你好！”下一句。\r\n第三句？").Count==3,"连续标点和结束引号属于同一句");
        plan=TextPlan.CreatePlan(new string('中',220)+"。下一句。",settings);
        Check(plan.SentenceStarts.Count==2 && plan.SentenceStarts[1]>1,"单句的多个音频块共享一个跳转位置");
    }
    static void NavigationTests(string resources) {
        var settings=new Settings {ChineseSpeed=.5f,EnglishSpeed=.5f,AutoEnglish=false};
        using(var ready=new ManualResetEvent(false)) {
            SpeechService speech=null;
            var progress=new AutoResetEvent(false);
            int playingSentence=-1, starts=0; string error=null;
            speech=new SpeechService(resources,delegate(int id,string text,int percent) {
                if(id==0) ready.Set(); if(percent<0) {error=text; ready.Set(); progress.Set();}
            },delegate(string line) {
                if(!line.StartsWith("audio-start")) return;
                var match=System.Text.RegularExpressions.Regex.Match(line,@"sentence=(\d+)");
                if(match.Success) Volatile.Write(ref playingSentence,int.Parse(match.Groups[1].Value));
                Interlocked.Increment(ref starts); progress.Set();
            });
            try {
                Check(ready.WaitOne(10000) && error==null,"跳转测试语音服务就绪");
                Check(!speech.Move(1),"未朗读时前进无效");
                speech.Read("第一句是足够长的测试文字，可以保持播放一段时间。第二句用来检查前进位置是否正确。第三句是最后一句，用来检查边界。",settings);
                Check(progress.WaitOne(10000) && playingSentence==0 && error==null,"从第一句开始朗读");
                int id=speech.CurrentId;
                Check(!speech.Move(-1) && speech.CurrentId==id,"首句后退无效且不会重启");
                Check(speech.Move(1) && speech.CurrentSentence==1,"播放中前进到下一句");
                Check(progress.WaitOne(10000) && playingSentence==1 && error==null,"下一句从句首播放");
                speech.TogglePause();
                id=speech.CurrentId; int count=Volatile.Read(ref starts);
                Check(speech.Paused && !speech.Move(-1) && !speech.Move(1),"暂停时两个方向均无效");
                Thread.Sleep(250);
                Check(speech.CurrentId==id && speech.CurrentSentence==1 && starts==count && speech.Paused,"暂停跳转不改位置、不排队、不恢复播放");
                speech.TogglePause();
                Check(speech.Move(-1) && speech.CurrentSentence==0,"恢复后可以后退到上一句");
                Check(progress.WaitOne(10000) && playingSentence==0 && error==null,"后退从上一句句首播放");
                Check(speech.Move(1) && speech.Move(1) && speech.CurrentSentence==2,"快速连按累计跳两句");
                id=speech.CurrentId;
                Check(!speech.Move(1) && speech.CurrentId==id,"末句前进不循环也不重启");
                speech.Stop(); id=speech.CurrentId;
                Check(!speech.Move(-1) && !speech.Move(1) && speech.CurrentId==id,"停止后方向键无效");
                Check(error==null,"跳转取消旧音频未造成引擎错误");
            } finally {speech.Dispose(); progress.Dispose();}
        }
    }
    static void SilentFragmentTests(string resources) {
        using(var ready=new ManualResetEvent(false))
        using(var finished=new ManualResetEvent(false)) {
            int played=0,silent=0; string error=null,finalStatus=null;
            using(var speech=new SpeechService(resources,delegate(int id,string text,int percent) {
                if(id==0) ready.Set();
                if(percent<0) {error=text; ready.Set(); finished.Set();}
                if(percent==100) {finalStatus=text; finished.Set();}
            },delegate(string line) {
                if(line.StartsWith("audio-start")) Interlocked.Increment(ref played);
                if(line.StartsWith("silent-fragment")) Interlocked.Increment(ref silent);
            })) {
                Check(ready.WaitOne(10000) && error==null,"静音片段测试引擎就绪");
                speech.Read("前一句。\n~~”\n后一句。\n——\n最后一句。",new Settings {ChineseSpeed=3});
                Check(finished.WaitOne(15000) && error==null && finalStatus=="朗读完成","原文同类波浪号和破折号不再中断整篇朗读");
                Check(played==3 && silent==2,"两个空音频符号片段被跳过，后文三个正文片段实际播放");
                finished.Reset(); played=0; silent=0; finalStatus=null;
                speech.Read("---\n😀\n",new Settings());
                Check(finished.WaitOne(5000) && error==null && played==0 && silent==2 && finalStatus=="没有可发音的内容","全为不可发音符号时正常结束并准确提示");
                finished.Reset(); played=0; finalStatus=null;
                speech.Read("前一句。مرحبا后一句。",new Settings());
                Check(finished.WaitOne(5000) && error==null && played==2 && finalStatus=="朗读完成，有 1 处未能朗读（第 2 句）","无法合成的其他文字跳过后，同一句中文后文继续播放，完成时汇总漏读");
                finished.Reset(); played=0; finalStatus=null;
                speech.Read("مرحبا",new Settings());
                Check(finished.WaitOne(5000) && error==null && played==0 && finalStatus=="没有可发音的内容，有 1 处未能朗读（第 1 句）","全部文字无法合成时说明原因和漏读位置");
            }
        }
    }
    static int Main(string[] args) {
        try {
            CapsLockTests();
            HotkeyState keys=new HotkeyState();
            Check(keys.Process(0x14,true,false).Swallow,"CapsLock 前缀被捕获");
            Check(keys.Process(0x43,true,false).Command==1,"按事件状态识别 CapsLock+C");
            Check(keys.Process(0x43,true,false).Command==0,"长按 C 不重复触发");
            Check(keys.Process(0x14,false,true).Swallow,"组合键不切换大小写");
            Check(keys.Process(0x43,false,true).Swallow && !keys.ChordHeld,"先松开 CapsLock 也正确收尾");
            keys.Process(0x14,true,false);
            Check(keys.Process(0x14,false,true).Swallow,"单按 CapsLock 保持程序接管");
            keys=new HotkeyState();
            keys.Process(0xA2,true,false); keys.Process(0x14,true,false);
            Check(keys.Process(0x43,true,false).Command==0,"额外按住 Ctrl 不误触发");
            keys.Process(0x43,false,true); keys.Process(0xA2,false,true);
            Check(keys.Process(0x43,true,false).Command==1,"Ctrl 松开后快捷键恢复");
            keys.Process(0x43,false,true); keys.Process(0x14,false,true);
            keys.Process(0x14,true,false);
            Check(keys.Process(0x20,true,false).Command==3,"暂停快捷键");
            keys.Process(0x20,false,true);
            Check(keys.Process(0x58,true,false).Command==2,"停止快捷键");
            Settings settings=new Settings(); settings.ChineseSpeed=1; settings.EnglishSpeed=1;
            SentenceTests(settings);
            var pieces=TextPlan.Create("中文。Hello, world!中文😀𝑥。",settings);
            Check(pieces.Exists(p=>p.Voice=="Samantha") && pieces.Exists(p=>p.Voice=="Ting-Ting"),"混合文本切换声音");
            foreach(string name in new[]{"Demo Ömega","Demo O\u0308mega","Łeta","Đemo"}) {
                pieces=TextPlan.Create("读到（"+name+"）继续。",settings);
                Check(pieces.Count==3 && pieces[1].Text==name && pieces[1].Voice=="Samantha","完整拉丁姓名交给英文声音："+name);
            }
            pieces=TextPlan.Create("中文مرحبا后文",settings);
            Check(pieces.Count==3 && pieces[0].Text=="中文" && pieces[1].Text=="مرحبا" && pieces[1].FallbackVoice==null && pieces[2].Text=="后文","无对应声音的文字单独分段，保留前后中文");
            string longText=new string('中',179)+"😀"+new string('文',220)+"𝑥";
            pieces=TextPlan.Create(longText,settings);
            string joined="";
            foreach(var p in pieces) {
                joined+=p.Text;
                Check(!char.IsHighSurrogate(p.Text[p.Text.Length-1]),"分段不切断 Unicode 代理对");
                Check(!char.IsLowSurrogate(p.Text[0]),"分段开头无孤立低代理项");
                Check(p.Text.Length<=181,"长文分段上限");
            }
            Check(joined==longText,"长文分段不丢字");
            Check(TextPlan.Create("\t\r\n ",settings).Count==0,"空白不合成");
            Check(!TextPlan.HasLettersOrNumbers("~~”\n——😀\u200b") && TextPlan.HasLettersOrNumbers("𝑥") && TextPlan.HasLettersOrNumbers("Ⅲ") && TextPlan.HasLettersOrNumbers("مرحبا"),"符号与正文分类支持 Unicode 补充平面字母和数字");
            settings.AutoEnglish=false;
            Check(TextPlan.Create("Hello 中文",settings).TrueForAll(p=>p.Voice=="Ting-Ting"),"可关闭英文自动切换");
            using(Vocalizer engine=new Vocalizer(Path.GetFullPath(args[0]))) {
                foreach(string voice in new[]{"Ting-Ting","Tian-Tian","Yu-Shu","Li-Mu","Samantha","Susan","Tom","Ava","Daniel","Kate"}) {
                    bool isChinese=voice=="Ting-Ting"||voice=="Tian-Tian"||voice=="Yu-Shu"||voice=="Li-Mu";
                    byte[] pcm=engine.Render(isChinese?"你好，语音测试。":"This is a voice test.",voice,1,70,delegate{return false;});
                    Check(pcm.Length>1000,"语音资源 "+voice);
                }
                byte[] canceled=engine.Render(new string('中',200),"Ting-Ting",1,70,delegate{return true;});
                Check(canceled.Length==0,"合成可取消");
                Check(engine.Render("取消后再次朗读。","Ting-Ting",1,70,delegate{return false;}).Length>1000,"取消后引擎可复用");
                Check(engine.Render("~~”\n","Ting-Ting",2.5f,70,delegate{return false;}).Length==0,"纯符号片段允许空音频，倍速路径正常处理");
                Check(engine.Render("——","Ting-Ting",1,70,delegate{return false;}).Length==0,"纯破折号允许没有音频");
                Check(engine.Render("后面继续朗读。","Ting-Ting",1,70,delegate{return false;}).Length>1000,"空音频之后引擎继续生成正文音频");
                pieces=TextPlan.Create("示例（Demo Ömega）结束。",new Settings());
                Check(pieces.Count==3 && pieces[1].Text=="Demo Ömega" && engine.Render(pieces[1].Text,pieces[1].Voice,pieces[1].Speed,70,delegate{return false;}).Length>1000,"带变音符的完整拉丁文字使用实际语音引擎生成音频");
            }
            using(AudioOutput output=new AudioOutput()) {
                bool canceled=false; var duration=Stopwatch.StartNew();
                Thread canceler=new Thread(delegate() { Thread.Sleep(200); canceled=true; }); canceler.Start();
                output.Play(new byte[44100*5],delegate{return Volatile.Read(ref canceled);}); canceler.Join();
                Check(duration.ElapsedMilliseconds<1500,"停止能立即重置播放而非等待整段");
                duration.Restart();
                Thread pauser=new Thread(delegate() { Thread.Sleep(100); output.Pause(true); Thread.Sleep(350); output.Pause(false); }); pauser.Start();
                output.Play(new byte[44100/2],delegate{return false;}); pauser.Join();
                Check(duration.ElapsedMilliseconds>=750 && duration.ElapsedMilliseconds<2000,"暂停继续保留音频位置");
            }
            using(var ready=new ManualResetEvent(false))
            using(var playing=new ManualResetEvent(false))
            using(var complete=new ManualResetEvent(false)) {
                string error=null; int completedId=0;
                using(var speech=new SpeechService(Path.GetFullPath(args[0]),delegate(int id,string text,int percent) {
                    if(id==0) ready.Set();
                    if(percent<0) {error=text; ready.Set(); complete.Set();}
                    if(percent==100) {completedId=id; complete.Set();}
                },delegate(string line) { if(line.StartsWith("audio-start")) playing.Set(); })) {
                    Check(ready.WaitOne(10000) && error==null,"独立语音服务初始化");
                    settings.AutoEnglish=true;
                    speech.Read(new string('中',5000),settings);
                    Check(playing.WaitOne(5000),"长文开始播放");
                    speech.TogglePause(); Check(speech.Paused,"语音服务可暂停");
                    int replacement=speech.Read("新任务。",settings);
                    Check(!speech.Paused,"新任务解除旧任务暂停状态");
                    Check(complete.WaitOne(10000) && error==null && completedId==replacement,"暂停中换文只完成新任务");
                    Check(!speech.Active,"完成后恢复空闲");
                    complete.Reset();
                    int repeat=speech.Read("新任务。",settings);
                    Check(complete.WaitOne(10000) && completedId==repeat,"重复相同文本可重新朗读");
                    speech.Stop(); Check(!speech.Active,"主动停止恢复空闲");
                }
            }
            NavigationTests(Path.GetFullPath(args[0]));
            SilentFragmentTests(Path.GetFullPath(args[0]));
            AudioRecoveryTests.Run(Path.GetFullPath(args[0]));
            ReplayTests.Run(Path.GetFullPath(args[0]));
            StandaloneTests.Run(Path.GetFullPath(args[0]));
            return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
}
