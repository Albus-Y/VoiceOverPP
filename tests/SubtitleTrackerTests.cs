using System;
using System.Collections.Generic;
using System.Text;
namespace ContinuousReader {
internal static class SubtitleTrackerTests {
    static int checks;
    static void Check(bool value,string message) {checks++;if(!value) throw new Exception(message);Console.WriteLine("PASS "+message);}
    sealed class Scenario {
        internal readonly SubtitleTracker Tracker=new SubtitleTracker();
        internal readonly List<string> Output=new List<string>();
        internal long Now;
        internal string Joined {get {return string.Join("",Output);}}
        internal List<string> Frame(string text,long elapsed,double seconds) {
            Now+=elapsed;List<string> added=Tracker.Observe(text,Now,seconds);Output.AddRange(added);return added;
        }
        internal List<string> Frame(string text) {return Frame(text,200,0);}
        internal void Hold(string text) {for(int i=0;i<6;i++) Frame(text);}
    }
    static void StableAndIncremental() {
        var s=new Scenario();
        Check(s.Frame("大家好。").Count==0,"单帧文字不能直接提交");
        Check(string.Join("",s.Frame("大家好。"))=="大家好。","第二个独立帧确认带标点短句");
        s.Hold("大家好。");Check(s.Joined=="大家好。","静止字幕不会重复朗读");

        s=new Scenario();string growing="今天我们要前往港口，寻找失踪的同伴。";
        bool early=false;
        for(int i=1;i<=growing.Length;i++) {s.Frame(growing.Substring(0,i));if(i<growing.Length && s.Output.Count>0) early=true;}
        s.Hold(growing);
        Check(early,"逐字更新期间稳定前缀就能开口，不等待整句结束");
        Check(s.Joined==growing,"逐字字幕只输出新增片段，没有重复或漏字");
        Check(s.Output.Count<growing.Length/2,"逐字字幕合并成短语而不是逐字启动");

        s=new Scenario();s.Frame("今天我们");s.Frame("今天我们");
        for(int i=1;i<=4;i++) s.Frame("今天我们"+new string('去',i));
        Check(s.Output.Count>0 && s.Now<=1200,"不断增长不重置最老稳定文字的等待期限");
        s.Hold("今天我们去去去去");Check(s.Joined=="今天我们去去去去","短句尾部在停止增长后自动读完");

        s=new Scenario();s.Hold("好");Check(s.Joined=="好","没有标点的单字台词安静后也能读");
        s=new Scenario();s.Hold("……！？");Check(s.Output.Count==0,"纯标点和装饰不提交语音");
    }
    static void ReplacementAndBlank() {
        var s=new Scenario();s.Frame("我们出发");s.Frame("我们出发");
        s.Frame("等等，有人来了！");s.Frame("等等，有人来了！");s.Hold("等等，有人来了！");
        Check(s.Joined=="我们出发等等，有人来了！","换段时先提交旧段已确认尾部，再顺序读新段");
        s=new Scenario();s.Hold("我知道了。");s.Hold("我知道你在想什么。");
        Check(s.Joined=="我知道了。我知道你在想什么。","同开头但不同结尾的新台词从头读");
        s=new Scenario();s.Hold("我知道你在想什么。");s.Hold("我知道");
        Check(s.Joined=="我知道你在想什么。","只有前缀变短不能把已读文字当成新段");
        for(int i=0;i<5;i++)s.Frame("");s.Hold("我知道");
        Check(s.Joined=="我知道你在想什么。我知道","明确消失后同开头的短台词正常朗读");
        s=new Scenario();s.Hold("请前往港口。");s.Hold("请前往机场。");
        Check(s.Joined=="请前往港口。请前往机场。","句末少数字变化不能吞掉下一段");

        s=new Scenario();s.Hold("我们出发吧。");s.Frame("");s.Hold("我们出发吧。");
        Check(s.Joined=="我们出发吧。","单帧空白不重置已读字幕");
        for(int i=0;i<5;i++)s.Frame("");s.Hold("我们出发吧。");
        Check(s.Joined=="我们出发吧。我们出发吧。","明确消失后相同台词重现会再次朗读");
        s=new Scenario();s.Hold("原有对话仍在这里。");s.Frame("一次错误的新文本。");s.Hold("原有对话仍在这里。");
        Check(s.Joined=="原有对话仍在这里。","单次异常识别不触发换段");
    }
    static void Corrections() {
        var s=new Scenario();s.Hold("今天我们前往港口。");s.Hold("今夭我们前往港口。");s.Hold("今天我们前往港口。");
        Check(s.Joined=="今天我们前往港口。","内部单字 OCR 抖动不回头重读已提交内容");
        s=new Scenario();s.Frame("今夭我们前往港口");s.Frame("今天我们前往港口");s.Hold("今天我们前往港口");
        Check(s.Joined=="今天我们前往港口","尚未提交的错字修正后才读");
        s=new Scenario();s.Hold("今天我们前往港口。");s.Hold("今天我们将前往港口。");s.Frame("今天我们将前往港口。那里有人。");s.Hold("今天我们将前往港口。那里有人。");
        Check(s.Joined=="今天我们前往港口。那里有人。","已读前缀插入修正后新增文字位置仍正确");

        s=new Scenario();s.Hold("密码是1234，请牢记。");s.Hold("密码是1235，请牢记。");
        Check(s.Joined=="密码是1234，请牢记。密码是1235，请牢记。","数字变化作为新内容处理，不模糊去重吞掉数字");
        s=new Scenario();s.Hold("我们可以进入这个房间。");s.Hold("我们不可以进入这个房间。");
        Check(s.Joined=="我们可以进入这个房间。我们不可以进入这个房间。","否定词变化不会作为普通 OCR 噪声丢弃");
        s=new Scenario();s.Hold("大家好。");s.Hold("大家好！");
        Check(s.Joined=="大家好。","只有标点变化不重新读整句");
        s=new Scenario();s.Hold("今天我们前往港口。");s.Frame("今天我们");s.Hold("今天我们前往港口。");
        Check(s.Joined=="今天我们前往港口。","临时缺失尾部不会造成已读位置倒退");
    }
    static void BoundariesAndReset() {
        var s=new Scenario();string text="Hello extraordinary123 world.";
        for(int i=1;i<=text.Length;i++) s.Frame(text.Substring(0,i));s.Hold(text);
        Check(string.Join(" ",s.Output).Contains("extraordinary123"),"增长中的英文单词和数字保持完整");
        Check(s.Joined.Replace(" ","")==text.Replace(" ",""),"英文增量没有漏字或重复");
        s=new Scenario();s.Hold("请输入 12345678901234567890");
        Check(s.Output.Exists(delegate(string x) {return x.Contains("12345678901234567890");}),"长数字不被固定字数截断");
        s=new Scenario();string supplementary="这里发现一个𠮷字之后继续朗读";
        for(int i=1;i<=supplementary.Length;i++) s.Frame(supplementary.Substring(0,i));s.Hold(supplementary);
        Check(s.Joined==supplementary,"扩展汉字代理对在逐字出现和片段切分中保持完整");
        foreach(string fragment in s.Output) Check(!char.IsLowSurrogate(fragment[0]) && !char.IsHighSurrogate(fragment[fragment.Length-1]),"片段边界没有半个代理对");

        s=new Scenario();s.Hold("现在准备出发。");s.Tracker.Reset();s.Hold("现在准备出发。");
        Check(s.Joined=="现在准备出发。现在准备出发。","恢复前 Reset 清除旧去重状态，从当前画面重新开始");
        var tracker=new SubtitleTracker();tracker.Observe("不能重复计算稳定证据。",100,0);
        Check(tracker.Observe("不能重复计算稳定证据。",100,0).Count==0 && tracker.Observe("不能重复计算稳定证据。",99,0).Count==0,"重复时间与迟到帧不能确认候选文字");
        bool rejected=false;try{tracker.Observe(new string('字',SubtitleTracker.MaximumTextLength+1),200,0);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"异常大的区域明确拒绝，不悄悄截断或无限积累文本");
        s=new Scenario();s.Hold("你 好\r\n世界。");Check(s.Joined=="你好世界。","汉字间 OCR 空格和排版换行不会制造不同台词");
    }
    static void CombinedChanges() {
        string original="今天我们准备前往远方的港口。",tail="那里有人在等待。";
        for(int at=0;at<original.Length-3;at++) {
            var s=new Scenario();s.Hold(original);
            string changed=original.Substring(0,at)+"夭"+original.Substring(at+1)+tail;
            s.Hold(changed);
            Check(s.Joined==original+tail,"已读内部替换和新后缀同时出现，位置 "+at);
            s=new Scenario();s.Hold(original);
            changed=original.Substring(0,at)+"将"+original.Substring(at)+tail;s.Hold(changed);
            Check(s.Joined==original+tail,"已读内部插入和新后缀同时出现，位置 "+at);
            s=new Scenario();s.Hold(original);
            changed=original.Remove(at,1)+tail;s.Hold(changed);
            Check(s.Joined==original+tail,"已读内部删除和新后缀同时出现，位置 "+at);
        }
        foreach(string text in new[]{"Hello world, how are you?","前往B12仓库领取123456号物品","这里有一个𠮷字，请保持完整","速度很快但不能重复任何文字"}) {
            for(int step=1;step<=4;step++) {
                var s=new Scenario();
                for(int count=step;count<text.Length;count+=step)s.Frame(text.Substring(0,count));
                s.Hold(text);
                string body="";foreach(char c in text)if(char.IsLetterOrDigit(c) || char.IsSurrogate(c))body+=c;
                string actual="";foreach(char c in s.Joined)if(char.IsLetterOrDigit(c) || char.IsSurrogate(c))actual+=c;
                Check(body==actual,"不同出字步长保持完整顺序："+step+" / "+text);
            }
        }
    }
    static void PersistentJitterAndPunctuation() {
        string final="今天我们要去港口找人集合出发";
        var s=new Scenario();
        s.Frame("今夭我们要去港口");s.Frame("今天我们要去港口找人");s.Frame("今夭我们要去港口找人集合");
        for(int i=0;i<12;i++)s.Frame(i%2==0?final:final.Replace('天','夭'));
        Check(s.Joined.Length==final.Length && s.Joined.Substring(2)==final.Substring(2),"未确认字持续交替时有限等待投票，后续稳定文字不会永久卡住："+s.Joined);
        Check(s.Joined[1]=='天' || s.Joined[1]=='夭',"投票结果只使用实际识别过的字符");

        s=new Scenario();s.Frame("今天我们要去港口");s.Frame("今天我们要去港口");
        s.Frame("今夭我们要去港口找人");s.Frame("今天我们要去港口找人集合");
        for(int i=0;i<12;i++)s.Frame(i%2==0?final.Replace('天','夭'):final);
        Check(s.Joined==final,"已经确认的正确前缀跨抖动保持，新增尾部完整提交："+s.Joined);

        foreach(string changed in new[]{"今天我们准备出发！下一站港口。","今天我们准备出发下一站港口。","今天我们准备，出发。下一站港口。"}) {
            s=new Scenario();s.Hold("今天我们准备出发。");s.Hold(changed);
            Check(s.Joined=="今天我们准备出发。下一站港口。","标点改变、漏掉或插入后再追加不会整句重读："+changed+" / "+s.Joined);
        }
        s=new Scenario();s.Hold("今天我们准备，出发。");s.Hold("今天我们准备出发！下一站港口。");
        Check(s.Joined=="今天我们准备，出发。下一站港口。","已读中间标点消失时原始偏移量仍正确");

        s=new Scenario();s.Frame("今夭我们要去港口集合");s.Frame("今天我们要去港口集合");
        s.Frame("今夭我们要去港口集合");s.Frame("今天我们要去港口集合");
        s.Frame("今夭我们要去港口集合");s.Frame("今天我们要去港口集合");s.Hold("今天我们要去港口集合");
        Check(s.Joined=="今天我们要去港口集合","有限窗口平票采用最近观测版本，不凭空生成纠错字符");

        s=new Scenario();s.Frame("今天我们要去港口集合");s.Frame("今夭我们要去港口集合");
        s.Frame("今天我们要去港口集合");s.Frame("今夭我们要去港口集合");
        s.Frame("今天我们要去港口集合");s.Frame("今天我们要去港口集合");s.Hold("今天我们要去港口集合");
        Check(s.Joined=="今天我们要去港口集合","抖动收敛后正常连续证据优先提交");

        foreach(string changed in new[]{"速度设置为15倍，请确认。","速度设置为-1.5倍，请确认。","速度设置为1.5%，请确认。"}) {
            s=new Scenario();s.Hold("速度设置为1.5倍，请确认。");s.Hold(changed);
            Check(s.Joined=="速度设置为1.5倍，请确认。"+changed,"数值小数点、符号和百分号参与语义判定："+changed);
        }
    }
    static void NaturalWordBoundaries() {
        string text="今天我们准备前往远方港口寻找失踪同伴";
        int calls=0;
        var tracker=new SubtitleTracker(delegate(string pending,int desired) {calls++;return Math.Min(6,desired);});
        tracker.Observe(text,200,0);List<string> first=tracker.Observe(text,400,0);
        Check(calls>0 && first.Count>0 && first[0]==text.Substring(0,6),"无标点长度切分可由系统分词将切点向前调整");
        string combined=string.Join("",first);for(int i=3;i<=8;i++)combined+=string.Join("",tracker.Observe(text,i*200,0));
        Check(combined==text,"按词界退让后保留的小尾部仍会读完");
        calls=0;tracker=new SubtitleTracker(delegate {calls++;return 1;});
        tracker.Observe("准备出发。",200,0);tracker.Observe("准备出发。",400,0);
        Check(calls==0,"自然标点切分不经过额外词界调整");
        tracker.Reset();tracker.Observe("准备出发",200,0);tracker.Observe("准备出发",400,0);tracker.Observe("准备出发",600,0);
        Check(calls==0,"安静后整段尾部释放不经过额外词界调整");
        tracker=new SubtitleTracker(delegate {return 0;});tracker.Observe(text,200,0);
        Check(tracker.Observe(text,400,0).Count>0,"分词返回零时安全回退，不无限等待");
        tracker=new SubtitleTracker(delegate {return 3;});tracker.Observe("extraordinary123 world after",200,0);
        List<string> english=tracker.Observe("extraordinary123 world after",400,0);
        Check(english.Count==0,"分词器不能迫使英文长词在内部切断");
    }
    static int Main() {try {StableAndIncremental();ReplacementAndBlank();Corrections();BoundariesAndReset();CombinedChanges();PersistentJitterAndPunctuation();NaturalWordBoundaries();Console.WriteLine("字幕跟踪测试通过："+checks+" 项。");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
}
