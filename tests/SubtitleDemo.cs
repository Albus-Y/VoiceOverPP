using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class SubtitleDemo : Form {
    readonly Label subtitle=new Label {Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,BackColor=Color.FromArgb(25,30,38),ForeColor=Color.White,Font=new Font("Microsoft YaHei UI",22,FontStyle.Bold),Text="请框选这片字幕区域。"};
    readonly Timer timer=new Timer {Interval=100};
    string target=""; int position;
    internal SubtitleDemo() {
        Text="自动字幕验证 · 测试窗口";ClientSize=new Size(1080,270);StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        var controls=new FlowLayoutPanel {Dock=DockStyle.Bottom,Height=64,BackColor=Color.White};
        Add(controls,"逐字演示",delegate {target="今天我们要前往港口，寻找失踪的同伴。";position=0;subtitle.Text="";timer.Start();});
        Add(controls,"下一段",delegate {timer.Stop();subtitle.Text="小心！前方有新的敌人。";});
        Add(controls,"长句",delegate {timer.Stop();subtitle.Text="这是一段用于暂停测试的字幕。按 CapsLock 加空格暂停语音时，字幕继续识别。恢复后按顺序朗读积累的内容。";});
        Add(controls,"清空",delegate {timer.Stop();subtitle.Text="";});
        Add(controls,"关闭测试窗口",delegate {Close();});
        Controls.Add(subtitle);Controls.Add(controls);
        timer.Tick+=delegate {if(position<target.Length) subtitle.Text=target.Substring(0,++position);else timer.Stop();};
        FormClosed+=delegate {timer.Dispose();subtitle.Font.Dispose();};
    }
    static void Add(Control row,string text,Action action) {var b=new Button {Text=text,AutoSize=true,Height=42};b.Click+=delegate {action();};row.Controls.Add(b);}
    [STAThread] static void Main() {Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.Run(new SubtitleDemo());}
}
