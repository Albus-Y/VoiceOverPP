using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;

namespace ContinuousReader {
internal static class StartupTests {
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string name,IntPtr file,uint flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr FindResource(IntPtr module,IntPtr name,IntPtr type);
    [DllImport("kernel32")] static extern IntPtr LoadResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32")] static extern IntPtr LockResource(IntPtr resource);
    [DllImport("kernel32")] static extern uint SizeofResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr module);
    static int checks;
    static void Check(bool value,string name) {if(!value) throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static void Manifest(string file) {
        // Load as data only: this must not execute an entry point or show UAC.
        IntPtr module=LoadLibraryEx(file,IntPtr.Zero,2);
        Check(module!=IntPtr.Zero,"只读映射编译后的程序："+Path.GetFileName(file));
        try {
            IntPtr resource=FindResource(module,(IntPtr)1,(IntPtr)24);
            Check(resource!=IntPtr.Zero,"程序确实嵌入应用清单");
            uint size=SizeofResource(module,resource);
            IntPtr data=LockResource(LoadResource(module,resource));
            Check(data!=IntPtr.Zero && size>0 && size<1024*1024,"清单资源大小有效");
            byte[] bytes=new byte[size];Marshal.Copy(data,bytes,0,bytes.Length);
            var xml=new XmlDocument {XmlResolver=null};
            using(var stream=new MemoryStream(bytes)) xml.Load(stream);
            XmlNode level=xml.SelectSingleNode("//*[local-name()='requestedExecutionLevel']");
            Check(level!=null && level.Attributes["level"].Value=="requireAdministrator" && level.Attributes["uiAccess"].Value=="false","主程序清单要求管理员权限，保持 UIAccess 关闭");
        } finally {FreeLibrary(module);}
    }
    static int Main(string[] args) {
        try {
            string root=Path.GetFullPath(args[0]);
            Check(Startup.MutexName=="Local\\ContinuousReaderV1" && Startup.ShowSignalName=="Local\\ContinuousReaderShowV11","与已有便携版保持同一单实例标识，防止快捷键竞争");
            Manifest(Path.Combine(root,"VoiceOver++.exe"));
            Console.WriteLine("启动测试通过："+checks+" 项断言，未启动进程或触发 UAC。");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
}
