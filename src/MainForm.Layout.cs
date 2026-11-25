using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ContinuousReader {
internal sealed partial class MainForm {
    static readonly Color Canvas=Color.FromArgb(24,24,30), Surface=Color.FromArgb(36,36,44);
    static readonly Color Field=Color.FromArgb(47,46,56), Rule=Color.FromArgb(69,67,80);
    static readonly Color Ink=Color.FromArgb(245,243,250), Muted=Color.FromArgb(196,191,208);
    static readonly Color Accent=Color.FromArgb(201,185,248);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window,int msg,IntPtr wParam,IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct MinMaxInfo {public Point Reserved,MaxSize,MaxPosition,MinTrack,MaxTrack;}

    const int LeftEdge=10, RightEdge=11, TopEdge=12, TopLeft=13, TopRight=14,
        BottomEdge=15, BottomLeft=16, BottomRight=17;
    int resizeEdge;
    Point resizeStart;
    Rectangle resizeBounds;

    protected override CreateParams CreateParams {
        get {
            var cp=base.CreateParams;
            // A native sizing frame can reappear when Windows reactivates the panel.
            // Use the client margin as the resize grip and keep shell window commands.
            cp.Style|=unchecked((int)0x80000000)|0x20000|0x10000|0x80000; // WS_POPUP, MIN/MAXBOX, SYSMENU
            cp.ExStyle&=~0x100; // WS_EX_WINDOWEDGE
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        int dark=1;
        if(DwmSetWindowAttribute(Handle,20,ref dark,4)!=0) DwmSetWindowAttribute(Handle,19,ref dark,4);
        int noBorder=-2;
        DwmSetWindowAttribute(Handle,34,ref noBorder,4);
    }
    bool HandleFrame(ref Message m) {
        if(m.Msg==0x83) {m.Result=IntPtr.Zero; return true;} // WM_NCCALCSIZE: the whole window is client area.
        if(m.Msg==0x85) {m.Result=IntPtr.Zero; return true;} // WM_NCPAINT: the panel paints its own edges.
        if(m.Msg==0x86) { // WM_NCACTIVATE: update activation without repainting a system frame.
            m.LParam=new IntPtr(-1); base.WndProc(ref m); return true;
        }
        if(m.Msg==0x24) { // WM_GETMINMAXINFO
            base.WndProc(ref m);
            var screen=Screen.FromHandle(m.HWnd);
            var limits=(MinMaxInfo)Marshal.PtrToStructure(m.LParam,typeof(MinMaxInfo));
            limits.MaxPosition=new Point(screen.WorkingArea.X-screen.Bounds.X,screen.WorkingArea.Y-screen.Bounds.Y);
            limits.MaxSize=new Point(screen.WorkingArea.Width,screen.WorkingArea.Height);
            Marshal.StructureToPtr(limits,m.LParam,false); return true;
        }
        if(m.Msg==0xA1 && WindowState==FormWindowState.Normal) { // WM_NCLBUTTONDOWN
            int hit=m.WParam.ToInt32();
            if(hit>=LeftEdge && hit<=BottomRight) {
                resizeStart=MessagePoint(m.LParam); resizeBounds=Bounds; resizeEdge=hit;
                Capture=true; m.Result=IntPtr.Zero; return true;
            }
        }
        if(m.Msg!=0x84 || WindowState!=FormWindowState.Normal) return false; // WM_NCHITTEST
        Point p=PointToClient(MessagePoint(m.LParam));
        int edge=Padding.Left;
        bool left=p.X<edge,right=p.X>=ClientSize.Width-edge,top=p.Y<edge,bottom=p.Y>=ClientSize.Height-edge;
        int edgeHit=top?(left?TopLeft:right?TopRight:TopEdge):bottom?(left?BottomLeft:right?BottomRight:BottomEdge):left?LeftEdge:right?RightEdge:0;
        if(edgeHit==0) return false;
        m.Result=(IntPtr)edgeHit; return true;
    }
    static Point MessagePoint(IntPtr value) {
        int xy=value.ToInt32();
        return new Point((short)xy,(short)(xy>>16));
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if(resizeEdge==0) return;
        Point pointer=PointToScreen(e.Location);
        int dx=pointer.X-resizeStart.X,dy=pointer.Y-resizeStart.Y;
        int left=resizeBounds.Left,right=resizeBounds.Right,top=resizeBounds.Top,bottom=resizeBounds.Bottom;
        if(resizeEdge==LeftEdge || resizeEdge==TopLeft || resizeEdge==BottomLeft) left=Math.Min(left+dx,right-MinimumSize.Width);
        if(resizeEdge==RightEdge || resizeEdge==TopRight || resizeEdge==BottomRight) right=Math.Max(right+dx,left+MinimumSize.Width);
        if(resizeEdge==TopEdge || resizeEdge==TopLeft || resizeEdge==TopRight) top=Math.Min(top+dy,bottom-MinimumSize.Height);
        if(resizeEdge==BottomEdge || resizeEdge==BottomLeft || resizeEdge==BottomRight) bottom=Math.Max(bottom+dy,top+MinimumSize.Height);
        Bounds=Rectangle.FromLTRB(left,top,right,bottom);
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        if(e.Button==MouseButtons.Left && resizeEdge!=0) Capture=false;
        base.OnMouseUp(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e) {
        if(!Capture) resizeEdge=0;
        base.OnMouseCaptureChanged(e);
    }
    void DragHeader(object sender,MouseEventArgs e) {
        if(e.Button!=MouseButtons.Left) return;
        if(e.Clicks==2) {ToggleMaximized();return;}
        ReleaseCapture(); SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);
    }
    void ToggleMaximized() {
        WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
    }
    Button WindowButton(string name,string glyph,Action action) {
        var button=new Button {AccessibleName=name,Text=glyph,Font=new Font("Segoe MDL2 Assets",10),
            FlatStyle=FlatStyle.Flat,ForeColor=Muted,BackColor=Canvas,UseVisualStyleBackColor=false,
            Size=new Size(28,30),Anchor=AnchorStyles.Right,Margin=Padding.Empty};
        button.FlatAppearance.BorderSize=0; button.FlatAppearance.MouseOverBackColor=Field;
        button.Click+=delegate {action();}; return button;
    }
    void BuildPanel() {
        Text="VoiceOver++ · 控制面板"+(Startup.IsElevated?" · 管理员":"");
        Font=new Font("Microsoft YaHei UI",10); ForeColor=Ink; BackColor=Canvas;
        FormBorderStyle=FormBorderStyle.None; Padding=new Padding(6);
        ClientSize=new Size(568,558); MinimumSize=new Size(520,555);
        StartPosition=FormStartPosition.CenterScreen;
        Icon=Icon.ExtractAssociatedIcon(typeof(MainForm).Assembly.Location)??SystemIcons.Application;
        tray.Icon=Icon;

        var page=Table(1);
        page.Padding=new Padding(16,6,16,10);
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(int height in new[]{55,32,112,35,78,34,27,4})
            page.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        page.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute,49));
        page.RowCount=page.RowStyles.Count;
        Controls.Add(page);

        var header=Table(6);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,46));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<4;i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var mark=new VoiceMark {Width=32,Height=32,Anchor=AnchorStyles.Left,Margin=Padding.Empty};
        header.Controls.Add(mark,0,0);
        var brand=LabelFor("VoiceOver++",Ink);
        brand.Font=new Font("Segoe UI",20,FontStyle.Bold);
        header.Controls.Add(brand,1,0);
        var help=PanelButton("按键帮助",OpenHelp,false); help.Margin=new Padding(0,0,10,0);
        header.Controls.Add(help,2,0);
        header.Controls.Add(WindowButton("最小化","\uE921",delegate {WindowState=FormWindowState.Minimized;}),3,0);
        var maximize=WindowButton("最大化","\uE922",ToggleMaximized);
        header.Controls.Add(maximize,4,0);
        Resize+=delegate {
            bool full=WindowState==FormWindowState.Maximized;
            maximize.Text=full?"\uE923":"\uE922"; maximize.AccessibleName=full?"还原":"最大化";
        };
        header.Controls.Add(WindowButton("关闭并收起到托盘","\uE8BB",Close),5,0);
        header.MouseDown+=DragHeader; brand.MouseDown+=DragHeader; mark.MouseDown+=DragHeader;
        page.Controls.Add(header,0,0);

        page.Controls.Add(Heading("语音设置"),0,1);
        var voice=SettingsGrid(3);
        AddSetting(voice,0,0,"中文声音",chinese); AddSetting(voice,2,0,"倍速",chineseSpeed);
        AddSetting(voice,0,1,"英文声音",english); AddSetting(voice,2,1,"倍速",englishSpeed);
        autoEnglish.Anchor=AnchorStyles.Left; autoEnglish.Margin=Padding.Empty;
        voice.Controls.Add(autoEnglish,1,2); AddSetting(voice,2,2,"音量",volume);
        page.Controls.Add(voice,0,2);

        page.Controls.Add(Heading("识别与复制"),0,3);
        var recognition=SettingsGrid(2);
        AddSetting(recognition,0,0,"OCR 引擎",ocrEngine); recognition.SetColumnSpan(ocrEngine,3);
        AddSetting(recognition,0,1,"复制按键",copyShortcut); recognition.SetColumnSpan(copyShortcut,3);
        page.Controls.Add(recognition,0,4);

        page.Controls.Add(Heading("朗读内容"),0,5);
        status.ForeColor=Muted; status.TextAlign=ContentAlignment.MiddleLeft; status.Margin=Padding.Empty;
        page.Controls.Add(status,0,6); progress.Margin=Padding.Empty; page.Controls.Add(progress,0,7);
        var inset=new Panel {Dock=DockStyle.Fill,BackColor=Surface,Padding=new Padding(12,8,9,8),Margin=Padding.Empty};
        preview.BackColor=Surface; preview.ForeColor=Ink; preview.BorderStyle=BorderStyle.None;
        inset.Controls.Add(preview); page.Controls.Add(inset,0,8);

        var actions=Table(4);
        actions.Name="actions";
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.Padding=new Padding(0,12,0,0);
        actions.Controls.Add(PanelButton("测试声音",TestVoice,false),0,0);
        var save=PanelButton("保存设置",SaveSettings,true); save.Margin=new Padding(0,0,8,0);
        actions.Controls.Add(save,2,0);
        actions.Controls.Add(PanelButton("退出",delegate {exiting=true; Close();},false),3,0);
        page.Controls.Add(actions,0,9);
    }
    static TableLayoutPanel Table(int columns) {
        return new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=columns,Margin=Padding.Empty};
    }
    static TableLayoutPanel SettingsGrid(int rows) {
        var grid=Table(4); grid.RowCount=rows; grid.BackColor=Surface; grid.Padding=new Padding(12,4,12,4);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,71));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,56));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,88));
        for(int i=0;i<rows;i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent,100f/rows));
        return grid;
    }
    static Label LabelFor(string text,Color color) {
        return new Label {Text=text,AutoSize=true,Anchor=AnchorStyles.Left,Margin=Padding.Empty,ForeColor=color};
    }
    Label Heading(string text) {
        Label label=LabelFor(text,Ink);
        label.Font=new Font(Font,FontStyle.Bold); label.Margin=new Padding(0,4,0,0);
        return label;
    }
    static void AddSetting(TableLayoutPanel grid,int column,int row,string name,Control input) {
        var label=LabelFor(name,Muted);
        if(column==2) label.Margin=new Padding(12,0,0,0);
        grid.Controls.Add(label,column,row);
        input.Dock=DockStyle.None; input.Anchor=AnchorStyles.Left|AnchorStyles.Right;
        input.Margin=Padding.Empty; input.ForeColor=Ink; input.BackColor=Field;
        var combo=input as ComboBox;
        if(combo!=null) combo.FlatStyle=FlatStyle.Flat;
        var number=input as NumericUpDown;
        if(number!=null) number.BorderStyle=BorderStyle.FixedSingle;
        grid.Controls.Add(input,column+1,row);
    }
    static Button PanelButton(string text,Action action,bool primary) {
        var b=new PanelAction {Text=text,FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,
            BackColor=primary?Accent:Surface,ForeColor=primary?Canvas:Ink,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=Padding.Empty,
            Padding=new Padding(12,2,12,2),Anchor=AnchorStyles.Left,Cursor=Cursors.Hand};
        b.FlatAppearance.BorderSize=1; b.FlatAppearance.BorderColor=primary?Accent:Rule;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(218,207,255):Field;
        b.Click+=delegate {action();};
        return b;
    }
    void TestVoice() {
        if(!ready || failed) return;
        StopAuto(); CancelOcr(); if(capture!=null) capture.Cancel();
        ReadCopied("当你为错过太阳而哭泣的时候，你也要再错过群星了。\r\nIf you shed tears when you miss the sun, you also miss the stars.");
    }
    void OpenHelp() {
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"help","shortcuts.html");
        if(!File.Exists(path)) {NotifyFailure("找不到按键帮助，请将 help 文件夹与程序放在一起。");return;}
        try { Process.Start(new ProcessStartInfo(path) {UseShellExecute=true}); }
        catch(Win32Exception) { NotifyFailure("无法打开默认浏览器。可以直接用浏览器打开 help 文件夹中的 shortcuts.html。"); }
    }
    static void Chevron(Graphics g,Rectangle bounds,bool up,Color color) {
        float x=bounds.Left+bounds.Width/2f,y=bounds.Top+bounds.Height/2f;
        float r=Math.Max(2,Math.Min(bounds.Width,bounds.Height)*.17f);
        float h=up?-r/2:r/2;
        using(var pen=new Pen(color,Math.Max(1,r*.32f))) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.DrawLines(pen,new[]{new PointF(x-r,y-h),new PointF(x,y+h),new PointF(x+r,y-h)});
        }
    }
    sealed class PanelCombo : ComboBox {
        internal PanelCombo() {
            DropDownStyle=ComboBoxStyle.DropDownList;
            DrawMode=DrawMode.OwnerDrawFixed;
        }
        protected override void OnDrawItem(DrawItemEventArgs e) {
            if(e.Index<0) return;
            bool selected=(e.State&DrawItemState.Selected)!=0 && (e.State&DrawItemState.ComboBoxEdit)==0;
            using(var bg=new SolidBrush(selected?Accent:Field)) e.Graphics.FillRectangle(bg,e.Bounds);
            TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,e.Bounds,selected?Canvas:Ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.NoPrefix);
        }
        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            ItemHeight=Font.Height+4;
        }
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            if(m.Msg!=0xF && m.Msg!=0x317 && m.Msg!=0x318) return; // WM_PAINT / WM_PRINT / WM_PRINTCLIENT
            using(Graphics g=m.Msg==0xF || m.WParam==IntPtr.Zero?CreateGraphics():Graphics.FromHdc(m.WParam)) {
                Rectangle area=ClientRectangle;
                int arrowWidth=Math.Min(area.Width,area.Height);
                var arrow=new Rectangle(area.Right-arrowWidth,0,arrowWidth,area.Height);
                using(var fill=new SolidBrush(Field)) g.FillRectangle(fill,area);
                TextRenderer.DrawText(g,Text,Font,new Rectangle(3,0,Math.Max(1,area.Width-arrowWidth-3),area.Height),
                    Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                Chevron(g,arrow,false,Muted);
                ControlPaint.DrawBorder(g,area,Focused?Accent:Rule,ButtonBorderStyle.Solid);
            }
        }
    }
    sealed class PanelNumber : NumericUpDown {
        internal PanelNumber() {
            foreach(Control child in Controls) if(!(child is TextBoxBase)) child.Paint+=PaintArrows;
        }
        static void PaintArrows(object sender,PaintEventArgs e) {
            Rectangle r=((Control)sender).ClientRectangle;
            e.Graphics.Clear(Field);
            var half=new Rectangle(r.X,r.Y,r.Width,r.Height/2);
            Chevron(e.Graphics,half,true,Muted); half.Y+=half.Height; Chevron(e.Graphics,half,false,Muted);
        }
    }
    sealed class PanelAction : Button {
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            Color fill=BackColor;
            if(ClientRectangle.Contains(PointToClient(Cursor.Position)))
                fill=Capture && MouseButtons==MouseButtons.Left?ControlPaint.Dark(BackColor,.08f):FlatAppearance.MouseOverBackColor;
            g.Clear(Parent.BackColor); g.SmoothingMode=SmoothingMode.AntiAlias;
            float diameter=Math.Min(Height/3f,12*g.DpiX/96f),w=Width-2,h=Height-2;
            using(var path=new GraphicsPath())
            using(var brush=new SolidBrush(fill))
            using(var pen=new Pen(Focused && ShowFocusCues?Ink:FlatAppearance.BorderColor,Focused && ShowFocusCues?2:1)) {
                path.AddArc(1,1,diameter,diameter,180,90); path.AddArc(w-diameter,1,diameter,diameter,270,90);
                path.AddArc(w-diameter,h-diameter,diameter,diameter,0,90); path.AddArc(1,h-diameter,diameter,diameter,90,90);
                path.CloseFigure(); g.FillPath(brush,path); g.DrawPath(pen,path);
            }
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
    }
    sealed class VoiceMark : Control {
        static readonly int[] Heights={6,13,21,14,7};
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
            float scale=Math.Min(Width,Height)/32f;
            g.ScaleTransform(scale,scale);
            using(var pen=new Pen(Accent,2.8f)) {
                pen.StartCap=pen.EndCap=LineCap.Round;
                for(int i=0;i<Heights.Length;i++) {
                    float x=3+i*6.2f,extent=Heights[i]/2f;
                    g.DrawLine(pen,x,16-extent,x,16+extent);
                }
            }
        }
    }
    sealed class ReadingProgress : ProgressBar {
        internal ReadingProgress() {SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);}
        protected override void OnPaint(PaintEventArgs e) {
            e.Graphics.Clear(Rule);
            using(var fill=new SolidBrush(Accent)) e.Graphics.FillRectangle(fill,0,0,ClientSize.Width*Value/Maximum,ClientSize.Height);
        }
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            if(m.Msg==0x402) Invalidate(); // PBM_SETPOS
        }
    }
}
}
