using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("VoiceOver++")]
[assembly: AssemblyProduct("VoiceOver++")]
[assembly: AssemblyDescription("复制或框选屏幕文字，独立持续朗读")]
[assembly: AssemblyVersion("2.2.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]
namespace ContinuousReader {
internal static class Program {
    [STAThread] static int Main(string[] args) {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try {
            bool created;
            using(Mutex mutex=new Mutex(true,Startup.MutexName,out created)) {
                if(!created) {
                    using(var showSignal=new EventWaitHandle(false,EventResetMode.AutoReset,Startup.ShowSignalName)) showSignal.Set();
                    return 0;
                }
                try {
                    using(var showSignal=new EventWaitHandle(false,EventResetMode.AutoReset,Startup.ShowSignalName))
                        Application.Run(new MainForm(Settings.Load(),showSignal));
                    return 0;
                } finally {mutex.ReleaseMutex();}
            }
        } catch(UnauthorizedAccessException ex) {
            ReaderLog.Write("startup-access-denied "+ex.Message);
            MessageBox.Show("无法访问已运行的实例或软件文件。若 VoiceOver++ 已以管理员身份运行，请先从原窗口退出，再打开“VoiceOver++.exe”。","VoiceOver++ 无法启动",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return 1;
        } catch(Exception ex) { ReaderLog.Write("fatal "+ex); MessageBox.Show(ex.Message,"VoiceOver++ 无法启动",MessageBoxButtons.OK,MessageBoxIcon.Error); return 1; }
    }
}
}
