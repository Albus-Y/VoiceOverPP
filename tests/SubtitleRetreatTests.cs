using System;
using System.Collections.Generic;

namespace ContinuousReader {
internal static class SubtitleRetreatTests {
    static int checks,failures;
    static void Check(bool condition,string message) {
        checks++;
        if(condition) Console.WriteLine("PASS "+message);
        else {failures++;Console.Error.WriteLine("FAIL "+message);}
    }
    sealed class Scenario {
        internal readonly SubtitleTracker Tracker=new SubtitleTracker();
        internal readonly List<string> Output=new List<string>();
        internal long Now;
        internal string Joined {get {return string.Join("",Output);}}
        internal void Frame(string text) {
            Now+=200;Output.AddRange(Tracker.Observe(text,Now,0));
        }
        internal void Hold(string text,int frames) {for(int i=0;i<frames;i++) Frame(text);}
        internal void Hold(string text) {Hold(text,6);}
    }
    static int Occurrences(string text,string part) {
        int count=0,start=0;
        while((start=text.IndexOf(part,start,StringComparison.Ordinal))>=0) {count++;start+=part.Length;}
        return count;
    }
    static void RepeatedTailNoise() {
        foreach(int noiseFrames in new[]{1,2,5}) foreach(string tail in new[]{"A","AB"}) {
            var s=new Scenario();s.Hold("角色");
            for(int frame=0;frame<100;frame++) s.Frame(frame%10<noiseFrames?"角色\n"+tail:"角色");
            s.Hold("角色");
            string label=noiseFrames+" 帧尾部噪声 / "+tail;
            Check(Occurrences(s.Joined,"角色")==1,"循环缩短不重复已读姓名："+label);
            Check(Occurrences(s.Joined,tail)<=1,"同段已确认尾部恢复也只追加一次："+label);
            if(noiseFrames==1) Check(s.Joined=="角色","单帧未确认尾部不被补读："+tail);
        }
    }
    static void MissingConfirmedTail() {
        string full="今天我们准备前往港口，寻找失踪的同伴。";
        var s=new Scenario();s.Hold(full);s.Hold("今天我们",30);s.Hold(full);
        Check(s.Joined==full,"尾部连续丢失六秒后恢复仍不重新朗读前缀或尾部");
        s.Hold(full+"大家一起出发。");
        Check(s.Joined==full+"大家一起出发。","缺字恢复后真正新增的后文仍按顺序读完");

        s=new Scenario();s.Frame("准备出发");s.Frame("准备出发");
        s.Hold("准备",10);s.Hold("准备出发");
        Check(s.Joined=="准备出发","已经确认但尚未提交的尾部不会因暂时缺失而丢掉或重复");

        s=new Scenario();s.Hold("角色\n准备出发。");s.Hold("角色\n准备",10);s.Hold("角色",10);
        s.Hold("角色\n准备出发。大家集合。");
        Check(s.Joined=="角色准备出发。大家集合。","多行姓名与正文的尾部缺失不重置姓名和已读正文");
    }
    static void UnconfirmedTailRecovery() {
        var s=new Scenario();s.Frame("角色\nA");s.Hold("角色",12);
        Check(s.Joined=="角色","第一帧就是假长尾时仍能确认并读出稳定短句");
        s.Hold("角色准备出发。");
        Check(s.Joined=="角色准备出发。","初帧假尾消失后不同的真实后文继续追加");

        s=new Scenario();s.Hold("今天");s.Frame("今天A");s.Hold("今天");s.Hold("今天我们出发");
        Check(s.Joined=="今天我们出发","已读前缀后的单帧假尾不阻塞或重读真正增长的后文");

        s=new Scenario();s.Frame("HelloX");s.Hold("Hello",12);
        Check(s.Joined=="Hello","首帧未确认英文尾字消失后完整英文短词不会永久等待");
        s.Hold("Hello world.");
        Check(s.Joined.Replace(" ","")=="Helloworld.","英文短词恢复稳定后后续单词保持完整顺序");

        s=new Scenario();s.Frame("Hello world");s.Frame("Hello world");
        for(int i=0;i<30;i++)s.Frame(i%2==0?"Hello":"Hello world");
        Check(s.Joined.Replace(" ","")=="Helloworld","已确认英文尾部反复丢失和恢复不会重置安静时间或永久等待");

        s=new Scenario();s.Hold("准备出发。");s.Frame("准备出发。A");
        s.Frame("准备出发。大家");s.Hold("准备出发。大家集合。");
        Check(s.Joined=="准备出发。大家集合。","未确认假尾被真实增长直接替换时不要求中间先返回短前缀");
    }
    static void CueBoundaries() {
        string full="我知道你在想什么。",shorter="我知道";
        var s=new Scenario();s.Hold(full);s.Hold(shorter,20);
        Check(s.Joined==full,"纯前缀缩短本身不足以证明新台词，即使持续稳定也不重读");
        s.Hold("请跟我来。");
        Check(s.Joined==full+"请跟我来。","前缀缩短后不同的新台词仍正常换句");

        s=new Scenario();s.Hold(full);s.Hold("",4);s.Hold(shorter);
        Check(s.Joined==full+shorter,"字幕明确消失至少六百毫秒后允许同前缀短台词从头读");

        s=new Scenario();s.Hold("角色");s.Frame("");s.Hold("角色");
        Check(s.Joined=="角色","短暂空白不作为换句证据");
        s.Hold("",4);s.Hold("角色");
        Check(s.Joined=="角色角色","明确空白之后相同姓名或台词可以再次朗读");
        s.Tracker.Reset();s.Hold("角色");
        Check(s.Joined=="角色角色角色","主动恢复的 Reset 清除旧进度并从头读当前内容");

        s=new Scenario();s.Hold("密码是1234，请牢记。");s.Hold("密码是1235，请牢记。");
        Check(s.Joined=="密码是1234，请牢记。密码是1235，请牢记。","真实数字变化不被前缀保护吞掉");
        s=new Scenario();s.Hold("我们可以进入这个房间。");s.Hold("我们不可以进入这个房间。");
        Check(s.Joined=="我们可以进入这个房间。我们不可以进入这个房间。","真实否定词变化仍建立新台词");

        s=new Scenario();s.Hold("密码1234");s.Hold("密码123",15);
        Check(s.Joined=="密码1234","数字末位消失也属于纯前缀缩短，不能单凭缺字重读");
        s.Hold("",4);s.Hold("密码123");
        Check(s.Joined=="密码1234密码123","明确空白后截短的数字作为新台词朗读");
    }
    static void RetreatWithPunctuation() {
        var s=new Scenario();s.Hold("Hello world");s.Hold("Hello!",10);s.Hold("Hello world!");
        Check(s.Joined=="Hello world","英文尾部缺失同时标点变化也不能回退已读位置并重读尾词");
        s=new Scenario();s.Hold("今天出发，去港口。");s.Hold("今天出发！",10);s.Hold("今天出发去港口！");
        Check(s.Joined=="今天出发，去港口。","中文尾部缺失和标点变化叠加时保持已确认内容和进度");
        s.Hold("今天出发去港口！大家集合。");
        Check(s.Joined=="今天出发，去港口。大家集合。","尾部和标点恢复后真正的新后文仍只追加一次");
    }
    static void InterludeDiscardsOldPending() {
        var s=new Scenario();s.Frame("旧句还没播完");s.Frame("旧句还没播完");
        Check(s.Joined=="","插读前旧句存在已确认但尚未提交的尾部");
        s.Tracker.DiscardPending();s.Now+=5000;s.Hold("新画面。");
        Check(s.Joined=="新画面。","插读后换句不能补播旧句未提交的尾部");
        s=new Scenario();s.Hold("今天出发。");s.Tracker.DiscardPending();s.Now+=5000;s.Hold("今天出发。");
        Check(s.Joined=="今天出发。","插读保留已读进度，原画面不重读");
        s.Hold("今天出发。大家集合。");
        Check(s.Joined=="今天出发。大家集合。","插读后原句继续增长时只追加新后文");
    }
    static int Main() {
        try {
            RepeatedTailNoise();MissingConfirmedTail();UnconfirmedTailRecovery();CueBoundaries();RetreatWithPunctuation();
            InterludeDiscardsOldPending();
            Console.WriteLine("字幕尾部回退测试："+checks+" 项，失败 "+failures+" 项。");
            return failures==0?0:1;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
}
}
