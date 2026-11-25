using System;
using System.Drawing;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
internal static class TestHost {
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [STAThread] static void Main(string[] args) {
        bool ocr=args.Length>0 && args[0]=="--ocr";
        if(ocr) SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        Form form=new Form {Text=ocr?"持续朗读 OCR 清晰文本测试":"持续朗读验收测试文本",Width=ocr?1600:900,Height=ocr?950:600,StartPosition=FormStartPosition.CenterScreen};
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=3,ColumnCount=1};
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45)); layout.RowStyles.Add(new RowStyle(SizeType.Percent,100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        layout.Controls.Add(new Label {Text="测试专用文本：在下方选中全文，按 CapsLock+C。底部输入框用于测试朗读期间打字。",AutoSize=true},0,0);
        var text=new TextBox {Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,Font=new Font("Microsoft YaHei UI",ocr?28:12),AccessibleName="选区测试文本"};
        StringBuilder content=new StringBuilder();
        for(int i=1;i<=35;i++) content.Append("第"+i+"段。这是持续朗读的桌面验收测试。选中文字以后只需要按一次快捷键，就能复制并开始朗读。接下来我们会点击鼠标、输入文字，并且切换窗口。朗读应当继续，只有明确按下停止快捷键才会停止。\r\n");
        content.Append("Hello, this is Samantha. The reading continues while you work in another window.\r\n表情符号😀和数学𝑥也应该安全处理。");
        text.Text=ocr?"屏幕框选朗读测试。松开鼠标后，自动开始朗读。\r\nHello Windows. This is an offline OCR reading test.\r\n识别文字之后，可以继续点击鼠标和切换窗口。\r\n这一段用于检查暂停与停止。":content.ToString(); layout.Controls.Add(text,0,1);
        var bottom=new Panel {Dock=DockStyle.Fill};
        var input=new TextBox {Dock=DockStyle.Top,AccessibleName="朗读期间输入测试"}; bottom.Controls.Add(input);
        var capsStatus=new Label {Dock=DockStyle.Bottom,AutoSize=true,Text="CapsLock 状态待更新"}; bottom.Controls.Add(capsStatus);
        var capsTimer=new Timer {Interval=100};
        capsTimer.Tick+=delegate {capsStatus.Text="Windows CapsLock："+(Control.IsKeyLocked(Keys.CapsLock)?"开":"关");};
        capsTimer.Start(); form.FormClosed+=delegate {capsTimer.Dispose();};
        layout.RowStyles[2].Height=70; layout.Controls.Add(bottom,0,2);
        form.Controls.Add(layout); form.Shown+=delegate {text.Focus();}; Application.Run(form);
    }
}
