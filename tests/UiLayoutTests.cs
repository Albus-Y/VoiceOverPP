using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

namespace ContinuousReader {
internal static class UiLayoutTests {
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool AreDpiAwarenessContextsEqual(IntPtr first,IntPtr second);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowStyle(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam);
    static int assertions;

    [STAThread] static int Main() {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try {
            var settings=new Settings();
            using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
            using(var form=new MainForm(settings,signal)) {
                // Create only hidden HWNDs. In particular, do not call Show/OnShown:
                // this probe must not start keyboard hooks, speech, or another tray app.
                CreateHandles(form);
                LayoutTree(form);
                IntPtr context=GetWindowDpiAwarenessContext(form.Handle);
                uint dpi=GetDpiForWindow(form.Handle);
                Check(GetAwarenessFromDpiAwarenessContext(context)==2,"主窗必须感知每个显示器的 DPI");
                Check(AreDpiAwarenessContextsEqual(context,new IntPtr(-4)),"主窗必须使用 PerMonitorV2");
                Check(dpi>=96,"窗口 DPI 应为有效显示器 DPI");
                Check(Math.Abs(form.CurrentAutoScaleDimensions.Width-dpi)<.1f && Math.Abs(form.CurrentAutoScaleDimensions.Height-dpi)<.1f,"自动缩放 DPI 必须与窗口实际 DPI 一致");
                Check(!form.Visible,"布局探针不得显示主窗");
                const System.Reflection.BindingFlags fields=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var chinese=(ComboBox)typeof(MainForm).GetField("chinese",fields).GetValue(form);
                var english=(ComboBox)typeof(MainForm).GetField("english",fields).GetValue(form);
                Check(chinese.DropDownStyle==ComboBoxStyle.DropDownList && english.DropDownStyle==ComboBoxStyle.DropDownList,"两个声音字段均为只选列表");
                Check(chinese.Items.Count==4 && english.Items.Count==6 && chinese.Text=="Ting-Ting" && english.Text=="Samantha","十种内置声音和默认选项");
                ComboBox ocrChoice=null;
                foreach(Control control in Descendants(form)) if(control.AccessibleName=="OCR 引擎") ocrChoice=control as ComboBox;
                Check(ocrChoice!=null && ocrChoice.Items.Count==3,"OCR 下拉列表必须包含三个选项");
                Check(ocrChoice.DropDownStyle==ComboBoxStyle.DropDownList,"OCR 仅允许选择受支持的引擎");
                Check(ocrChoice.Items[0].ToString()=="Windows OCR" && ocrChoice.Items[1].ToString()=="Tiny（推荐）" && ocrChoice.Items[2].ToString()=="Small","OCR 三个选项顺序与名称正确");
                Check(ocrChoice.SelectedIndex==1 && settings.ChineseSpeed==2f && settings.EnglishSpeed==1f,"首次启动推荐 Tiny，中文 2 倍、英文 1 倍");
                ocrChoice.SelectedIndex=2;
                Check(settings.OcrEngine=="small","切换选项立即同步到设置");
                Check(ocrChoice.Parent.ClientRectangle.Contains(ocrChoice.Bounds),"OCR 选项不得超出布局");
                CheckOcrSwitchCancellation(form,ocrChoice,settings);
                ComboBox copyChoice=null;
                foreach(Control control in Descendants(form)) if(control.AccessibleName=="CapsLock+C 复制组合键") copyChoice=control as ComboBox;
                Check(copyChoice!=null && copyChoice.DropDownStyle==ComboBoxStyle.DropDownList && copyChoice.Items.Count==2,"复制组合键仅提供两个受支持的选项");
                Check(copyChoice.SelectedIndex==0,"旧配置默认选择 Ctrl+Insert");
                Check(copyChoice.Parent.ClientRectangle.Contains(copyChoice.Bounds),"复制组合键选项不得超出布局");
                Check(ocrChoice.Left==copyChoice.Left && ocrChoice.Width==copyChoice.Width,"OCR 引擎和复制按键下拉框对齐并占满可用宽度");
                Check(form.FormBorderStyle==FormBorderStyle.None,"面板没有系统浅色外框");
                CheckFrameAfterActivation(form);
                copyChoice.SelectedIndex=1;
                Check(settings.CopyShortcut=="ctrl-c","选择 Ctrl+C 立即进入运行时设置");
                copyChoice.SelectedIndex=0;
                Check(settings.CopyShortcut=="ctrl-insert","可切回 Ctrl+Insert");
                settings.CopyShortcut="ctrl-c";
                settings.ChineseVoice="  tian-tian "; settings.EnglishVoice="未知声音";
                using(var restored=new MainForm(settings,signal)) {
                    var savedChinese=(ComboBox)typeof(MainForm).GetField("chinese",fields).GetValue(restored);
                    var savedEnglish=(ComboBox)typeof(MainForm).GetField("english",fields).GetValue(restored);
                    Check(savedChinese.Text=="Tian-Tian" && savedEnglish.Text=="Samantha","旧配置保留有效声音，未知声音回到对应默认项");
                    savedEnglish.SelectedItem="Kate";
                    typeof(MainForm).GetMethod("SyncSettings",fields).Invoke(restored,null);
                    Check(settings.ChineseVoice=="Tian-Tian" && settings.EnglishVoice=="Kate","下拉选择同步到朗读配置");
                    var field=typeof(MainForm).GetField("copyShortcut",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                    Check(((ComboBox)field.GetValue(restored)).SelectedIndex==1,"打开面板按保存的 Ctrl+C 配置回显");
                }
                settings.CopyShortcut="ctrl-insert";
                var tray=(NotifyIcon)typeof(MainForm).GetField("tray",fields).GetValue(form);
                var trayItems=tray.ContextMenuStrip.Items;
                Check(trayItems.Count==2 && trayItems[0].Text=="打开 VoiceOver++" && trayItems[1].Text=="退出","托盘菜单仅有打开和退出");
                Check(ocrChoice.ContextMenuStrip==null,"OCR 列表移除恢复全屏右键菜单");
                settings.OcrRegion=new OcrRegionSettings {X=20,Y=30,Width=400,Height=200,Layout="test"};
                using(var workflow=new OcrReadingWorkflow(delegate(Bitmap bitmap,CancellationToken token) {return "";},
                    delegate(Action action) {action();},delegate(string text) {},delegate(string text) {})) {
                    typeof(MainForm).GetField("ocr",fields).SetValue(form,workflow);
                    int ticket=workflow.Begin();
                    typeof(MainForm).GetMethod("SelectFullScreen",fields).Invoke(form,new object[]{ticket-1});
                    Check(settings.OcrRegion!=null,"过期框选不能改变固定区域");
                    typeof(MainForm).GetMethod("SelectFullScreen",fields).Invoke(form,new object[]{ticket});
                    Check(settings.OcrRegion==null,"当前框选选择全屏会清除固定区域");
                    typeof(MainForm).GetField("ocr",fields).SetValue(form,null);
                }
                Control actions=null;
                TextBoxBase preview=null;
                Button help=null;
                foreach(Control control in Descendants(form)) {
                    Check(!(control is Label && (control.Text=="范围" || control.Text=="全屏")),"面板不显示范围或全屏标签");
                    if(control.Name=="actions") actions=control;
                    var text=control as TextBoxBase;
                    if(text!=null && text.Multiline && text.ReadOnly) preview=text;
                    if(control is Button && control.Text=="按键帮助") help=(Button)control;
                    Check(!(control is Label && control.Text.Contains("CapsLock+S")),"主窗移除快捷键说明");
                }
                Check(form.Text.StartsWith("VoiceOver++") && help!=null,"品牌名称及按键帮助入口");
                Check(actions!=null && preview!=null,"保留操作区和朗读预览");
                var buttons=ButtonChildren(actions);
                Check(buttons.Count==3 && buttons[0].Text=="测试声音" && buttons[1].Text=="保存设置" && buttons[2].Text=="退出","底部仅显示指定的三个操作");
                for(int i=0;i<buttons.Count;i++) {
                    Check(actions.ClientRectangle.Contains(buttons[i].Bounds),"底部按钮完整可见："+buttons[i].Text);
                    for(int j=0;j<i;j++) Check(!buttons[i].Bounds.IntersectsWith(buttons[j].Bounds),"按钮没有重叠");
                }
                Check(preview.Width>=300*dpi/96.0 && preview.Height>=48*dpi/96.0,"可用的朗读预览区域");
                Check(form.ClientSize.Width<=600*dpi/96.0 && form.ClientSize.Height<=600*dpi/96.0,"控制面板缩小到 600 逻辑像素以内");
                Console.WriteLine("DPI={0} client={1} preview={2}",dpi,form.ClientSize,preview.ClientSize);
            }
            Console.WriteLine("UI 布局测试通过：{0} 项断言。未显示窗口或启动快捷键/语音。",assertions);
            return 0;
        } catch(Exception ex) {
            Console.Error.WriteLine("UI 布局测试失败："+ex);
            return 1;
        }
    }
    static void Check(bool condition,string message) {
        assertions++;
        if(!condition) throw new InvalidOperationException(message);
    }
    static void CheckFrameAfterActivation(MainForm form) {
        Rectangle bounds=form.Bounds;
        foreach(int active in new[]{0,1,0,1}) {
            SendMessage(form.Handle,0x86,(IntPtr)active,IntPtr.Zero); // WM_NCACTIVATE
            SendMessage(form.Handle,0x85,(IntPtr)1,IntPtr.Zero);      // WM_NCPAINT
        }
        const int nativeFrame=0xC00000|0x40000; // WS_CAPTION | WS_THICKFRAME
        Check((GetWindowStyle(form.Handle,-16)&nativeFrame)==0,"切换焦点后窗口仍使用无边框样式");
        Check(form.Bounds==bounds && form.Size==form.ClientSize,"激活和重绘没有给窗口四周添加边框");
        Point edge=form.PointToScreen(new Point(form.ClientSize.Width-1,form.ClientSize.Height-1));
        IntPtr position=(IntPtr)((edge.Y<<16)|(edge.X&0xffff));
        Check(SendMessage(form.Handle,0x84,IntPtr.Zero,position).ToInt32()==17,"无边框右下角保留缩放命中区域");
    }
    static void CheckOcrSwitchCancellation(MainForm form,ComboBox choice,Settings settings) {
        choice.SelectedIndex=1;
        using(var entered=new ManualResetEvent(false)) using(var release=new ManualResetEvent(false)) using(var posted=new ManualResetEvent(false)) {
            Action queued=null; int calls=0,delivered=0;
            using(var workflow=new OcrReadingWorkflow(delegate(Bitmap image,CancellationToken token) {
                int number=Interlocked.Increment(ref calls);
                if(number==1) {entered.Set(); release.WaitOne(); token.ThrowIfCancellationRequested();}
                return settings.OcrEngine;
            },delegate(Action action) {queued=action; posted.Set();},delegate(string result) {Check(result=="small","新结果使用切换后的 Small"); delivered++;},delegate {throw new Exception("过期识别不应报告错误");})) {
                var field=typeof(MainForm).GetField("ocr",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                field.SetValue(form,workflow);
                try {
                    workflow.Submit(workflow.Begin(),new Bitmap(20,20));
                    Check(entered.WaitOne(5000),"旧引擎任务已进入处理");
                    int oldTicket=workflow.Begin();
                    // A blocked active task and pending image both have to be canceled by the UI.
                    workflow.Submit(oldTicket,new Bitmap(20,20));
                    choice.SelectedIndex=2;
                    Check(!workflow.IsCurrent(oldTicket),"切换下拉框取消进行中和待处理的旧任务");
                    release.Set(); workflow.Submit(workflow.Begin(),new Bitmap(20,20));
                    Check(posted.WaitOne(5000),"切换后的请求仍能正常完成");
                    queued(); Check(delivered==1,"切换后仅交付一次新结果，不朗读旧截图");
                } finally {release.Set(); field.SetValue(form,null);}
            }
        }
    }
    static List<Button> ButtonChildren(Control parent) {
        var result=new List<Button>();
        foreach(Control child in parent.Controls) { var button=child as Button; if(button!=null) result.Add(button); }
        return result;
    }
    static IEnumerable<Control> Descendants(Control parent) {
        foreach(Control child in parent.Controls) {
            yield return child;
            foreach(Control descendant in Descendants(child)) yield return descendant;
        }
    }
    static void CreateHandles(Control control) {
        IntPtr unused=control.Handle;
        foreach(Control child in control.Controls) CreateHandles(child);
    }
    static void LayoutTree(Control control) {
        control.PerformLayout();
        foreach(Control child in control.Controls) LayoutTree(child);
        control.PerformLayout();
    }
}
}
