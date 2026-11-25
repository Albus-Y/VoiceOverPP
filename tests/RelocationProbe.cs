using System;
namespace ContinuousReader {
internal static class RelocationProbe {
    static int Main() {
        try {
            var settings=Settings.Load();
            string resources=settings.ResolveResources();
            using(var engine=new Vocalizer(resources)) {
                foreach(string voice in new[]{"Ting-Ting","Tian-Tian","Yu-Shu","Li-Mu","Samantha","Susan","Tom","Ava","Daniel","Kate"}) {
                    bool chinese=voice=="Ting-Ting"||voice=="Tian-Tian"||voice=="Yu-Shu"||voice=="Li-Mu";
                    byte[] pcm=engine.Render(chinese?"独立目录语音测试。":"Standalone folder voice test.",voice,chinese?settings.ChineseSpeed:settings.EnglishSpeed,settings.Volume,delegate {return false;});
                    if(pcm.Length<1000) throw new Exception("未生成预期音频："+voice);
                    Console.WriteLine("PASS relocated voice="+voice+" bytes="+pcm.Length);
                }
            }
            StandaloneTests.Run(resources);
            Console.WriteLine("PASS relocation root="+AppDomain.CurrentDomain.BaseDirectory);
            return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
}
}
