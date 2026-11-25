using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
namespace ContinuousReader {
internal static class StandaloneTests {
    static void Check(bool condition,string text) {if(!condition) throw new Exception(text); Console.WriteLine("PASS "+text);}
    internal static void Run(string resources) {
        string root=Directory.GetParent(resources).FullName;
        var settings=new Settings();
        Check(string.Equals(settings.ResolveResources(root),resources,StringComparison.OrdinalIgnoreCase),"资源默认位于软件目录自身的 resources 下");
        Check(string.Equals(settings.ResolveResources(Path.GetPathRoot(root)),Path.Combine(Path.GetPathRoot(root),"resources"),StringComparison.OrdinalIgnoreCase),"放在盘符根目录时也按程序目录解析资源");
        using(var input=new MemoryStream(Encoding.UTF8.GetBytes("{}"))) {
            var loaded=(Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(input);
            Check(loaded.ResourcePath=="resources" && loaded.ChineseVoice=="Ting-Ting" && loaded.AutoEnglish,"缺省配置字段仍保留独立版默认值");
            Check(Math.Abs(loaded.ChineseSpeed-2.0f)<.001 && Math.Abs(loaded.EnglishSpeed-1.0f)<.001,"默认语速不再读取外部 NVDA 配置");
        }
        foreach(string path in new[]{"../outside",root,"resources/../../outside",""}) {
            settings.ResourcePath=path; bool rejected=false;
            try {settings.ResolveResources(root);} catch(InvalidDataException) {rejected=true;}
            Check(rejected,"拒绝软件目录外或无效的资源路径");
        }
        foreach(string relative in new[]{"vocalizer/libs/ve.dll","vocalizer/libs/nuan_platform.dll","vocalizer/libs/msvcr110.dll","sonic/sonic.dll"})
            Check(File.Exists(Path.Combine(resources,relative)),"独立目录包含 "+relative);
        Check(Directory.GetFiles(Path.Combine(resources,"vocalizer","voice"),"*.hdr",SearchOption.AllDirectories).Length==10,"只携带界面支持的十种声音配置");
        // The core suite has already exercised the engine and all ten voices.
        foreach(string moduleName in new[]{"ve.dll","nuan_platform.dll","msvcr110.dll","sonic.dll"}) {
            string loadedPath=null;
            foreach(ProcessModule module in Process.GetCurrentProcess().Modules)
                if(string.Equals(Path.GetFileName(module.FileName),moduleName,StringComparison.OrdinalIgnoreCase)) loadedPath=module.FileName;
            Check(loadedPath!=null && Path.GetFullPath(loadedPath).StartsWith(resources+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"实际加载的 "+moduleName+" 来自当前独立包");
        }
    }
}
}
