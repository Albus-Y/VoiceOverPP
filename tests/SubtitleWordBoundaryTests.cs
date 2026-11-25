using System;
using ContinuousReader;
internal static class SubtitleWordBoundaryTests {
    static int Main() {
        try {
            Check(SubtitleWordBoundary.Find("我们准备前往港口",3)==2,"不能拆开准备");
            Check(SubtitleWordBoundary.Find("我们准备前往港口",5)==4,"不能拆开前往");
            Check(SubtitleWordBoundary.Find("我们准备前往港口",7)==6,"不能拆开港口");
            Check(SubtitleWordBoundary.Find("我们准备前往港口",4)==4,"完整词界保持");
            Check(SubtitleWordBoundary.Find("",0)==0,"空文本安全");
            Console.WriteLine("系统中文分词边界通过：5 项断言。");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
    static void Check(bool value,string text) {if(!value) throw new Exception(text);}
}
