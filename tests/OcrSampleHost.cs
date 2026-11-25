using System;
using System.Drawing;
using System.Windows.Forms;
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]
internal static class OcrSampleHost {
    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using(var form=new Form {Text="OCR 粗体截图测试",ClientSize=new Size(800,320),StartPosition=FormStartPosition.CenterScreen,AutoScaleMode=AutoScaleMode.Dpi,AutoScaleDimensions=new SizeF(96,96)})
        using(var image=new Bitmap(640,140)) {
            using(var graphics=Graphics.FromImage(image)) using(var font=new Font("Microsoft YaHei",36,FontStyle.Bold|FontStyle.Italic)) {
                graphics.Clear(Color.White); graphics.DrawString("离线识别测试",font,Brushes.Black,24,36);
            }
            form.Controls.Add(new PictureBox {Dock=DockStyle.Fill,Image=image,SizeMode=PictureBoxSizeMode.CenterImage,BackColor=Color.White});
            Application.Run(form);
        }
    }
}
