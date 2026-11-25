using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ContinuousReader;

internal static class DesktopCaptureTests {
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    static int checks;
    static void Check(bool condition,string name) {if(!condition)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static void Reject(Rectangle bounds) {try {DesktopCapture.Validate(bounds);}catch(InvalidOperationException){checks++;return;}throw new Exception("未拒绝非法截图尺寸");}
    static Rectangle[] Markers(Size size) {
        return new[]{new Rectangle(30,30,120,120),new Rectangle(size.Width-150,30,120,120),new Rectangle(30,size.Height-150,120,120),new Rectangle(size.Width-150,size.Height-150,120,120)};
    }
    [STAThread] static int Main(string[] args) {
        bool interactive=(args.Length==1 && args[0]=="--stay") || string.Equals(AppDomain.CurrentDomain.FriendlyName,"DesktopCaptureHost.exe",StringComparison.OrdinalIgnoreCase);
        SetProcessDpiAwarenessContext(new IntPtr(-4));Application.EnableVisualStyles();
        Rectangle desktop=SystemInformation.VirtualScreen;int outcome=0;
        var form=new Form {Text="持续朗读 · 放大镜全桌面测试",FormBorderStyle=FormBorderStyle.None,Bounds=desktop,TopMost=true,KeyPreview=true};
        Color[] colors={Color.Red,Color.Lime,Color.Blue,Color.Magenta};
        form.Paint+=delegate(object sender,PaintEventArgs e) {
            e.Graphics.Clear(Color.White);Rectangle[] areas=Markers(form.ClientSize);
            for(int i=0;i<areas.Length;i++)using(var brush=new SolidBrush(colors[i]))e.Graphics.FillRectangle(brush,areas[i]);
            using(var font=new Font("Microsoft YaHei UI",34)) {
                e.Graphics.DrawString("屏幕左上：今天阳光很好。",font,Brushes.Black,180,170);
                e.Graphics.DrawString("屏幕右下：完整桌面都可以框选。",font,Brushes.Black,Math.Max(180,form.Width-1400),form.Height-450);
                e.Graphics.DrawString("CapsLock+S 框选；Esc 关闭本测试窗口。",font,Brushes.Black,180,form.Height/2);
            }
        };
        form.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Escape)form.Close();};
        var timer=new Timer {Interval=800};
        timer.Tick+=delegate {
            timer.Stop();
            try {
                Reject(Rectangle.Empty);Reject(new Rectangle(0,0,100000,100000));
                DesktopCapture.Validate(new Rectangle(-3840,-2160,7680,2160));checks++;
                var monitors=DesktopCapture.Monitors(desktop);Check(monitors.Count>0,"枚举当前物理显示器");
                long firstMemory=0;
                for(int repeat=0;repeat<8;repeat++) {
                    string backend;
                    using(Bitmap image=DesktopCapture.Capture(desktop,out backend)) {
                        Check(backend=="windows-graphics-capture","使用放大前桌面捕获路径 #"+repeat);
                        Check(image.Size==desktop.Size,"截图保持完整桌面的物理尺寸 #"+repeat);
                        Rectangle[] areas=Markers(image.Size);
                        for(int i=0;i<areas.Length;i++)Check(image.GetPixel(areas[i].X+50,areas[i].Y+50).ToArgb()==colors[i].ToArgb(),"四角标记像素保持原坐标与颜色 #"+repeat+"/"+i);
                        using(Bitmap crop=image.Clone(areas[3],System.Drawing.Imaging.PixelFormat.Format32bppRgb))Check(crop.GetPixel(50,50).ToArgb()==Color.Magenta.ToArgb(),"屏幕右下选区裁剪完整 #"+repeat);
                    }
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                    long memory=Process.GetCurrentProcess().PrivateMemorySize64;
                    if(repeat==0)firstMemory=memory;
                    if(repeat==7)Check(memory-firstMemory<100L*1024*1024,"反复截图后未持续积累整屏位图或纹理");
                }
                Console.WriteLine("通过 "+checks+" 项桌面捕获断言。只有本测试窗口图案在内存中接受验证。");
            } catch(Exception ex){outcome=1;Console.Error.WriteLine(ex);}
            finally{form.Close();}
        };
        form.Shown+=delegate {if(!interactive)timer.Start();};Application.Run(form);timer.Dispose();form.Dispose();return outcome;
    }
}
