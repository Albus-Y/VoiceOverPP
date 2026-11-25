using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ContinuousReader {
internal sealed class StatusLabel : Label {
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName="朗读状态："+Text; }
}
internal sealed partial class MainForm : Form {
    readonly Settings settings;
    readonly object autoGate=new object();
    readonly Func<OcrRegionSettings,AutoCaptureSource> autoCaptureFactory;
    readonly Func<OcrRegionSettings,System.Threading.CancellationToken,Bitmap> captureRegion;
    readonly Action<string> showSubtitleNotice;
    bool subtitleNoticeOpen;
    readonly Label status=new StatusLabel { Dock=DockStyle.Fill, AutoSize=false, AutoEllipsis=true, Text="正在初始化语音引擎…" };
    readonly ProgressBar progress=new ReadingProgress { Dock=DockStyle.Fill, Maximum=100, AccessibleName="段落进度" };
    readonly RichTextBox preview=new RichTextBox { Multiline=true, ReadOnly=true, DetectUrls=false, ScrollBars=RichTextBoxScrollBars.Vertical, Dock=DockStyle.Fill, AccessibleName="本次朗读内容" };
    readonly NumericUpDown chineseSpeed=Number(.5m,6m,.01m), englishSpeed=Number(.5m,6m,.01m), volume=Number(0,100,1);
    readonly ComboBox chinese=new PanelCombo(), english=new PanelCombo();
    readonly ComboBox ocrEngine=new PanelCombo {AccessibleName="OCR 引擎"};
    readonly ComboBox copyShortcut=new PanelCombo {AccessibleName="CapsLock+C 复制组合键"};
    readonly CheckBox autoEnglish=new CheckBox { Text="英文自动使用英文声音",AutoSize=true };
    readonly Timer instanceTimer=new Timer {Interval=500};
    readonly NotifyIcon tray=new NotifyIcon { Text="VoiceOver++",Icon=SystemIcons.Information,Visible=false };
    KeyboardHook hook;
    SelectionCapture capture;
    SpeechService speech;
    OcrReadingWorkflow ocr;
    OcrService ocrService;
    AutoOcrWorkflow autoOcr;
    readonly SubtitleTracker subtitles=new SubtitleTracker(SubtitleWordBoundary.Find);
    OcrRegionSettings autoRegion;
    volatile bool autoMode,autoPaused,autoSpeechPaused;
    volatile bool autoSelectionRestore;
    volatile bool desktopSuspended;
    volatile int autoSpeechId;
    volatile bool manualInterlude,interludeResume;
    int manualSpeechId;
    RegionCaptureForm region;
    bool ocrBusy,manualSelectionPending;
    bool exiting, ready, failed;
    internal MainForm(Settings settings,System.Threading.EventWaitHandle showSignal):this(settings,showSignal,null) {}
    internal MainForm(Settings settings,System.Threading.EventWaitHandle showSignal,Func<OcrRegionSettings,AutoCaptureSource> autoCaptureFactory,
        Func<OcrRegionSettings,System.Threading.CancellationToken,Bitmap> captureRegion=null,Action<string> showSubtitleNotice=null) {
        this.captureRegion=captureRegion??OcrRegion.Capture;
        this.showSubtitleNotice=showSubtitleNotice??delegate(string message) {
            MessageBox.Show(message,"VoiceOver++",MessageBoxButtons.OK,MessageBoxIcon.Information);
        };
        this.autoCaptureFactory=autoCaptureFactory??delegate(OcrRegionSettings saved) {
            var source=new ContinuousRegionCapture(saved);
            return new AutoCaptureSource(source.Capture,source.Dispose);
        };
        SuspendLayout();
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        this.settings=settings;
        BuildPanel();
        copyShortcut.Items.AddRange(new object[]{"Ctrl+Insert（默认）","Ctrl+C"});
        copyShortcut.SelectedIndex=Settings.NormalizeCopyShortcut(settings.CopyShortcut)=="ctrl-c"?1:0;
        copyShortcut.AccessibleDescription="CapsLock+C 发送的复制组合键；选择后立即生效，保存设置后下次启动沿用。";
        copyShortcut.SelectedIndexChanged+=delegate {
            settings.CopyShortcut=copyShortcut.SelectedIndex==1?"ctrl-c":"ctrl-insert";
            status.Text="复制组合键已切换为 "+copyShortcut.Text+"，下次 CapsLock+C 生效；保存设置可记住选择。";
        };
        ocrEngine.Items.AddRange(new object[]{"Windows OCR","Tiny（推荐）","Small"});
        string engine=Settings.NormalizeOcrEngine(settings.OcrEngine);
        ocrEngine.SelectedIndex=engine=="tiny"?1:engine=="small"?2:0;
        ocrEngine.SelectedIndexChanged+=delegate {
            if(autoMode) PauseAuto();
            CancelOcr();
            settings.OcrEngine=SelectedOcrEngine;
            if(ocrService!=null) ocrService.Select(settings.OcrEngine);
            status.Text="OCR 已切换为 "+ocrEngine.Text+(autoMode?"；自动模式已暂停，CapsLock+Q 退出后重新开始。":"，下次识别生效；点击保存设置可记住选择。");
        };
        LoadVoices(chinese,settings.ChineseVoice,"Ting-Ting","Tian-Tian","Yu-Shu","Li-Mu");
        LoadVoices(english,settings.EnglishVoice,"Samantha","Susan","Tom","Ava","Daniel","Kate");
        chinese.AccessibleName="中文声音"; english.AccessibleName="英文声音";
        chineseSpeed.AccessibleName="中文倍速"; englishSpeed.AccessibleName="英文倍速"; volume.AccessibleName="音量";
        chineseSpeed.Value=(decimal)settings.ChineseSpeed; englishSpeed.Value=(decimal)settings.EnglishSpeed; volume.Value=settings.Volume;
        autoEnglish.Checked=settings.AutoEnglish;
        var menu=new ContextMenuStrip();
        menu.Items.Add("打开 VoiceOver++",null,delegate { ShowWindow(); });
        menu.Items.Add("退出",null,delegate { exiting=true; Close(); });
        tray.ContextMenuStrip=menu;
        tray.MouseClick+=delegate(object sender,MouseEventArgs e) {
            if(e.Button==MouseButtons.Left) ShowWindow();
        };
        instanceTimer.Tick+=delegate { if(showSignal.WaitOne(0)) ShowWindow(); };
        ResumeLayout(false);
        PerformLayout();
    }
    static void LoadVoices(ComboBox list,string saved,params string[] voices) {
        list.Items.AddRange(voices);
        int index=list.FindStringExact((saved??"").Trim());
        list.SelectedIndex=Math.Max(0,index);
    }
    static NumericUpDown Number(decimal min,decimal max,decimal step) { return new PanelNumber {Minimum=min,Maximum=max,Increment=step,DecimalPlaces=step<1?2:0,Dock=DockStyle.Fill}; }
    void ShowWindow() {
        Show();
        if(WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
        Activate();
    }
    protected override void OnShown(EventArgs e) {
        base.OnShown(e);
        tray.Visible=true;
        try {
            capture=new SelectionCapture(ReadCopied,CopyFailed,delegate {return hook!=null && hook.ChordHeld;},RepeatLast);
            hook=new KeyboardHook(Handle);
            speech=new SpeechService(settings.ResolveResources(),Report,ReaderLog.Write,
                reportWarning:delegate(int id,string text,int percent) {ReportStatus(id,text,percent,true);});
            ocrService=new OcrService(); ocrService.Select(SelectedOcrEngine);
            ocr=new OcrReadingWorkflow(ocrService.Recognize,PostOcr,ReadRecognized,delegate(string text) {
                ManualOcrError(text);
            });
            autoOcr=new AutoOcrWorkflow(ocrService.Recognize,PostOcr,ObserveSubtitle,AutoOcrError,ReaderLog.Write,200);
            SystemEvents.SessionSwitch+=OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged+=OnDisplaySettingsChanged;
            instanceTimer.Start(); ReaderLog.Write("app-start version="+typeof(MainForm).Assembly.GetName().Version.ToString(3)+" ocr="+SelectedOcrEngine+" "+UiDpi.Describe(this)+" "+InputDiagnostics.Self+" input="+hook.DiagnosticText);
        } catch(Exception ex) { failed=true; NotifyFailure("启动失败："+ex.Message); }
    }
    protected override void WndProc(ref Message m) {
        if(HandleFrame(ref m)) return;
        if(m.Msg==Native.InputDiagnosticMessage) {
            int kindId=m.WParam.ToInt32();
            string kind=kindId==4?"hook-reregistered":kindId==3?"input-focus":kindId==2?"input-caps source=raw-input":"input-caps source=hook";
            ReaderLog.Write(kind+" "+InputDiagnostics.Describe(m.LParam)+((kindId==1 || kindId==2) && hook!=null?" "+hook.TimingDiagnostic:""));
            return;
        }
        if(m.Msg==Native.CommandMessage) {
            try {
                int raw=m.WParam.ToInt32(),command=raw&255;
                ReaderLog.Write("shortcut command="+command+" source="+((raw&0x200)!=0?"raw-input":(raw&0x100)!=0?"injected":"hook")+" "+InputDiagnostics.Describe(m.LParam));
                if(command==1) {
                    if(!ready || failed) { NotifyFailure(failed?"语音不可用，请查看 reader.log 并重新启动。":"语音仍在初始化，请稍后重试。"); return; }
                    bool hadRegion=region!=null;
                    CancelOcr();
                    status.Text="正在复制选中的文本…"; capture.Begin(hadRegion?Native.GetForegroundWindow():m.LParam,settings.CopyShortcut);
                } else if(command==2) StopReading(); else if(command==3) TogglePause();
                else if(command==4 || command==5) {
                    if(command==5 && autoMode && !manualInterlude) {
                        if(!autoPaused && speech.SkipStreamCue(autoSpeechId,subtitles.Cue)) status.Text="已跳过当前字幕，等待播放下一条字幕。";
                    } else if(speech!=null && speech.Move(command==4?-1:1)) {
                        if(manualInterlude) manualSpeechId=speech.CurrentId;
                        status.Text=command==4?"跳到上一句…":"跳到下一句…";
                    } else ReaderLog.Write("seek-ignored command="+command);
                } else if(command==6) BeginRegionCapture();
                else if(command==7) ReadOcrRegion();
                else if(command==8) BeginRegionCapture(true);
                else if(command==9) BeginAutoRegionCapture();
                else if(command==10) ToggleAutoMode();
            } catch(Exception ex) { NotifyFailure(ex.Message); ReaderLog.Write("command-error "+ex); }
            return;
        }
        base.WndProc(ref m);
    }
    void ReadCopied(string text) {
        SuspendAutoForManual();
        try { StartReading(text,false); }
        catch { FinishManualInterlude(); throw; }
    }
    void CopyFailed(string message) {
        if(manualSpeechId==0) FinishManualInterlude();
        NotifyFailure(message);
    }
    void StartReading(string text,bool recognized) {
        if(text.Length>500000) { FinishManualInterlude(); NotifyFailure("一次最多朗读 50 万字符，请分段选择。"); return; }
        bool interlude=manualInterlude;
        if(!interlude) StopAuto();
        SyncSettings(); preview.Text=text; progress.Value=0;
        int id=speech.Read(text,settings);
        if(interlude) manualSpeechId=id;
        status.Text=(recognized?"已识别 ":"已复制 ")+text.Length+" 个字符，正在准备朗读…";
        ReaderLog.Write((recognized?"ocr-success":"capture-success")+" chars="+text.Length);
    }
    void PostOcr(Action action) {
        if(IsDisposed || Disposing || !IsHandleCreated) return;
        BeginInvoke((Action)delegate { if(!IsDisposed && !Disposing && !exiting) action(); });
    }
    void CancelOcr() {
        manualSelectionPending=false;
        if(ocr!=null) ocr.Cancel();
        ocrBusy=false;
        RegionCaptureForm old=region; region=null;
        if(old!=null && !old.IsDisposed) old.Cancel();
    }
    void BeginRegionCapture() {BeginRegionCapture(false);}
    void BeginRegionCapture(bool setRegion) {
        if(!ready || failed || ocr==null) { NotifyFailure("语音尚未就绪，请稍后再框选。"); return; }
        int ticket=PrepareRegionCapture(setRegion);
        try {
            using(ScreenDpi.Enter()) {
            Action<Bitmap> readSelection=delegate(Bitmap image) {
                SubmitManualSelection(ticket,image);
            };
            region=setRegion?new RegionCaptureForm(null,delegate(OcrRegionSettings selection) {
                if(!ocr.IsCurrent(ticket)) return;
                region=null; ocrBusy=false;
                if(selection==null) {status.Text="已取消设定，原识别区域保持不变。"; return;}
                settings.OcrRegion=selection;
                status.Text="区域已设定。按 CapsLock+A 识别并朗读；保存设置可在重启后保留。";
                ReaderLog.Write("ocr-region-set x="+selection.X+" y="+selection.Y+" width="+selection.Width+" height="+selection.Height);
            },false,delegate {SelectFullScreen(ticket);}):new RegionCaptureForm(readSelection);
            region.Show();
            }
        } catch(Exception ex) {
            CancelOcr(); ReaderLog.Write("ocr-selection-error "+ex.GetType().Name+" "+ex.Message);
            if(manualSpeechId==0) FinishManualInterlude();
            NotifyFailure("无法框选屏幕："+ex.Message);
        }
    }
    int PrepareRegionCapture(bool setRegion) {
        if(setRegion) StopAuto();
        CancelOcr();
        if(capture!=null) capture.Cancel();
        int ticket=ocr.Begin(); ocrBusy=true; manualSelectionPending=!setRegion;
        status.Text=setRegion?"拖动设定识别区域，松开后按 CapsLock+A 朗读；Esc / 右键取消。":"拖动框选文字，松开鼠标即朗读；Esc / 右键取消。";
        return ticket;
    }
    void SubmitManualSelection(int ticket,Bitmap image) {
        if(!ocr.IsCurrent(ticket)) {if(image!=null) image.Dispose(); return;}
        region=null; manualSelectionPending=false;
        if(image==null) {
            ocrBusy=false; status.Text="已取消框选";
            if(manualSpeechId==0) FinishManualInterlude();
            ReaderLog.Write("ocr-selection-canceled"); return;
        }
        SuspendAutoForManual();
        status.Text="正在使用 "+ocrEngine.Text+" 识别框选区域…";
        ReaderLog.Write("ocr-selected width="+image.Width+" height="+image.Height);
        ocr.Submit(ticket,image);
    }
    void ManualOcrError(string text) {
        ocrBusy=false; FinishManualInterlude(); NotifyFailure("识别失败："+text);
    }
    void SuspendAutoForManual() {
        lock(autoGate) {
            if(!autoMode) return;
            if(!manualInterlude) interludeResume=!autoPaused;
            if(autoOcr!=null) autoOcr.Stop();
            manualInterlude=true; autoPaused=true; manualSpeechId=0;
            // Read replaces the speech session. Keep the region/tracker, not
            // an unusable stream or its obsolete queued audio.
            speech.Stop(); subtitles.DiscardPending();
        }
    }
    void FinishManualInterlude() {
        lock(autoGate) {
            if(!manualInterlude) return;
            bool resume=interludeResume && autoMode && !desktopSuspended && !exiting;
            manualInterlude=false; interludeResume=false; manualSpeechId=0;
            if(!resume) return;
            SyncSettings(); autoSpeechId=speech.BeginStream(settings);
            autoPaused=false; preview.Text=subtitles.CurrentText;
            speech.PauseStream(autoSpeechId,autoSpeechPaused);
            StartAutoObservation();
            status.Text="插读结束，已返回原字幕区域；从当前画面继续识别。";
            ReaderLog.Write("auto-interlude-resume speech="+autoSpeechId);
        }
    }
    void CancelManualInterlude() {
        // Also used on the system event thread, before queued UI completions.
        if(!manualInterlude) return;
        manualInterlude=false; interludeResume=false; manualSpeechId=0;
        if(speech!=null) speech.Stop();
    }
    void SelectFullScreen(int ticket) {
        if(!ocr.IsCurrent(ticket)) return;
        region=null; ocrBusy=false; settings.OcrRegion=null;
        status.Text="已选择全屏，按 CapsLock+A 识别并朗读；保存设置可记住此更改。";
    }
    void ReadOcrRegion() {
        if(!ready || failed || ocr==null) {NotifyFailure("语音尚未就绪，请稍后再识别。"); return;}
        CancelOcr(); if(capture!=null) capture.Cancel();
        SuspendAutoForManual();
        OcrRegionSettings saved=settings.OcrRegion==null?null:settings.OcrRegion.Copy();
        int ticket=ocr.Begin(); ocrBusy=true;
        status.Text="正在使用 "+ocrEngine.Text+" 识别"+(saved==null?"全屏":"已设区域")+"…";
        ocr.SubmitCapture(ticket,delegate(System.Threading.CancellationToken token) {return captureRegion(saved,token);});
    }
    void ReadRecognized(string text) {
        ocrBusy=false;
        if(string.IsNullOrWhiteSpace(text)) {
            FinishManualInterlude();
            status.Text="所选区域未识别到文字，请重新框选。";
            ReaderLog.Write("ocr-empty"); return;
        }
        try { StartReading(text,true); }
        catch(Exception ex) { FinishManualInterlude(); NotifyFailure("朗读识别结果失败："+ex.Message); }
    }
    void BeginAutoRegionCapture() {
        if(!ready || failed || autoOcr==null) {NotifyFailure("语音尚未就绪，请稍后再框选。"); return;}
        lock(autoGate) CancelManualInterlude();
        bool restoreRunning=(region!=null && autoSelectionRestore) || (autoMode && !autoPaused);
        CancelOcr(); if(capture!=null) capture.Cancel();
        autoSelectionRestore=restoreRunning;
        if(restoreRunning) PauseAutoCore(true);
        int ticket=ocr.Begin(); ocrBusy=true;
        status.Text="框选字幕区域，松开后按 CapsLock+Q 开始；Esc / 右键取消并保留原状态。";
        try {
            using(ScreenDpi.Enter()) {
                region=new RegionCaptureForm(null,delegate(OcrRegionSettings selection) {
                    if(!ocr.IsCurrent(ticket)) return;
                    region=null; ocrBusy=false; autoSelectionRestore=false;
                    if(selection==null) {
                        if(restoreRunning && autoMode && autoPaused) ResumeAuto();
                        else status.Text="已取消自动区域框选，原状态保持不变。";
                        return;
                    }
                    SetAutoRegion(selection);
                },true);
                region.Show();
            }
        } catch(Exception ex) {
            autoSelectionRestore=false;
            CancelOcr();
            if(restoreRunning && autoMode && autoPaused) ResumeAuto();
            ReaderLog.Write("auto-selection-error "+ex.GetType().Name);
            NotifyFailure("无法框选自动识别区域："+ex.Message);
        }
    }
    void SetAutoRegion(OcrRegionSettings selection) {
        lock(autoGate) {
        if(selection==null) return;
        if(desktopSuspended) {status.Text="桌面已锁定或断开，请解锁后重新框选。"; return;}
        StopAuto();
        autoRegion=selection.Copy();
        status.Text="字幕区域已设定，按 CapsLock+Q 开始朗读。";
        }
    }
    void StartAuto() {
        lock(autoGate) {
        if(desktopSuspended) {status.Text="桌面仍已锁定或断开，请在解锁后开始字幕朗读。"; return;}
        CancelOcr(); if(capture!=null) capture.Cancel();
        SyncSettings(); subtitles.Reset();
        autoSpeechId=speech.BeginStream(settings);
        autoMode=true; autoPaused=false; autoSpeechPaused=false;
        StartAutoObservation();
        preview.Clear(); progress.Value=0;
        status.Text="自动识别中 · 新文字将按顺序追加朗读；CapsLock+空格 暂停语音，CapsLock+Q 退出。";
        ReaderLog.Write("auto-start area="+autoRegion.X+","+autoRegion.Y+","+autoRegion.Width+","+autoRegion.Height+" speech="+autoSpeechId);
        }
    }
    void StartAutoObservation() {
        OcrRegionSettings saved=autoRegion.Copy();
        autoOcr.Start(delegate {return autoCaptureFactory(saved);});
    }
    void ObserveSubtitle(int ticket,string text,long sampled) {
        if(!autoMode || autoPaused || manualSelectionPending || !autoOcr.IsCurrent(ticket)) return;
        try {
            subtitles.Observe(text,sampled,speech.StreamBufferedSeconds(autoSpeechId),delegate(int cue,string chunk) {
                if(!speech.AppendStream(autoSpeechId,chunk,cue)) throw new InvalidOperationException("自动朗读会话已结束，请恢复自动识别。");
                ReaderLog.Write("auto-append speech="+autoSpeechId+" chars="+chunk.Length);
            });
            if(preview.Text!=subtitles.CurrentText) preview.Text=subtitles.CurrentText;
        } catch(Exception ex) {AutoOcrError(ticket,ex.Message);}
    }
    void AutoOcrError(int ticket,string message) {
        if(!autoMode || autoOcr==null || !autoOcr.IsCurrent(ticket)) return;
        PauseAuto(); NotifyFailure("自动识别已暂停："+message+" 可按 CapsLock+Q 退出后重新开始，或 CapsLock+Shift+Q 重新框选。");
    }
    void PauseAuto() {PauseAutoCore(false);}
    void PauseAutoCore(bool keepStream) {
        lock(autoGate) {
        bool interlude=manualInterlude;
        CancelManualInterlude();
        if(interlude) CancelOcr();
        if(!autoMode || autoPaused) return;
        autoPaused=true;
        if(autoOcr!=null) autoOcr.Stop();
        if(speech!=null && speech.CurrentId==autoSpeechId) {
            if(keepStream) speech.PauseStream(autoSpeechId,true);
            else speech.Stop();
        }

        status.Text="自动识别和声音已暂停 · CapsLock+Q 退出，再按可重新开始。";
        ReaderLog.Write("auto-pause speech="+autoSpeechId);
        }
    }
    void ResumeAuto() {
        lock(autoGate) {
        if(!autoMode || !autoPaused || autoRegion==null) return;
        if(desktopSuspended) {status.Text="桌面仍已锁定或断开，自动识别保持暂停。"; return;}
        SyncSettings();
        if(!speech.PauseStream(autoSpeechId,autoSpeechPaused)) {
            status.Text="自动语音会话已结束，保持暂停；CapsLock+Q 退出后重新开始。";
            return;
        }
        autoPaused=false; StartAutoObservation();
        status.Text=autoSpeechPaused?"字幕继续识别，语音保持暂停；CapsLock+空格 继续。":"自动识别继续，原区域和朗读进度保持不变。";
        ReaderLog.Write("auto-resume speech="+autoSpeechId);
        }
    }
    void ToggleAutoMode() {
        if(autoMode) {
            StopReading(); status.Text="已退出字幕识别。"; return;
        }
        if(region!=null) return;
        if(autoRegion==null) {
            status.Text="未选择字幕范围，请先按 CapsLock+Shift+Q 框选字幕区域。";
            if(subtitleNoticeOpen) return;
            subtitleNoticeOpen=true;
            try {showSubtitleNotice(status.Text);}
            finally {subtitleNoticeOpen=false;}
            return;
        }
        if(ready && !failed) StartAuto();
    }

    void StopAuto() {
        lock(autoGate) {
        bool owned=autoMode;
        CancelManualInterlude();
        autoMode=false; autoPaused=false; autoSpeechPaused=false; autoSelectionRestore=false; subtitles.Reset();
        if(autoOcr!=null) autoOcr.Stop();
        if(owned && speech!=null && speech.CurrentId==autoSpeechId) speech.Stop();
        autoSpeechId=0;
        if(owned) ReaderLog.Write("auto-stop");
        }
    }
    void SuspendAutoForDesktop(string reason) {
        lock(autoGate) {
        if(!autoMode) return;
        CancelManualInterlude();
        autoSelectionRestore=false;
        int id=autoSpeechId;
        // Invalidate before queued UI callbacks run, including on lock/disconnect.
        if(autoOcr!=null) autoOcr.Stop();
        if(speech!=null) speech.PauseStream(id,true);
        try {PostOcr(delegate {
            if(autoMode && autoSpeechId==id) {PauseAuto(); status.Text=reason;}
        });} catch(InvalidOperationException) { }
        }
    }
    void OnSessionSwitch(object sender,SessionSwitchEventArgs e) {
        bool suspended=e.Reason==SessionSwitchReason.SessionLock || e.Reason==SessionSwitchReason.RemoteDisconnect || e.Reason==SessionSwitchReason.ConsoleDisconnect;
        bool resumed=e.Reason==SessionSwitchReason.SessionUnlock || e.Reason==SessionSwitchReason.RemoteConnect || e.Reason==SessionSwitchReason.ConsoleConnect;
        if(!suspended && !resumed) return;
        lock(autoGate) desktopSuspended=suspended;
        if(hook!=null) hook.SuspendInput(suspended);
        ReaderLog.Write("input-session reason="+e.Reason);
        if(!suspended) return;
        SuspendAutoForDesktop("屏幕已锁定或断开，自动识别和声音已暂停；解锁后按 CapsLock+Q 退出，再按重新开始。");
        // Invalidate before posting: a result already in the UI queue must not start after a lock.
        int ticket=ocr==null?-1:ocr.CancelPending();
        try { PostOcr(delegate { if(ocrBusy && ocr!=null && ocr.IsCurrent(ticket)) { CancelOcr(); status.Text="屏幕已锁定或断开，已取消框选识字。"; } }); }
        catch(InvalidOperationException) { }
    }
    void OnDisplaySettingsChanged(object sender,EventArgs e) {
        SuspendAutoForDesktop("显示器设置已改变，自动识别已暂停；请按 CapsLock+Shift+Q 重新框选。");
        int ticket=ocr==null?-1:ocr.CancelPending();
        try { PostOcr(delegate { if(ocrBusy && ocr!=null && ocr.IsCurrent(ticket)) { CancelOcr(); status.Text="显示器设置已改变，请重新框选。"; } }); }
        catch(InvalidOperationException) { }
    }
    void RepeatLast() {
        if(!ready || failed || speech==null) return;
        try {
            string text=speech.LastReadText;
            if(string.IsNullOrEmpty(text)) {
                if(manualSpeechId==0) FinishManualInterlude();
                status.Text="还没有朗读记录，请先选中文字后按 CapsLock+C。";
                ReaderLog.Write("replay-empty"); return;
            }
            ReadCopied(text);
            status.Text="未复制到新文字，正在从头重读上一次内容…";
            ReaderLog.Write("replay-last id="+speech.CurrentId+" chars="+text.Length);
        } catch(Exception ex) {ReaderLog.Write("replay-error "+ex); CopyFailed("重读失败："+ex.Message);}
    }
    void SyncSettings() {
        settings.ChineseVoice=chinese.Text.Trim(); settings.EnglishVoice=english.Text.Trim();
        settings.ChineseSpeed=(float)chineseSpeed.Value; settings.EnglishSpeed=(float)englishSpeed.Value;
        settings.Volume=(int)volume.Value; settings.AutoEnglish=autoEnglish.Checked;
        settings.OcrEngine=SelectedOcrEngine;
        settings.CopyShortcut=copyShortcut.SelectedIndex==1?"ctrl-c":"ctrl-insert";
    }
    string SelectedOcrEngine {get {return ocrEngine.SelectedIndex==1?"tiny":ocrEngine.SelectedIndex==2?"small":"windows";}}
    void SaveSettings() {
        try { SyncSettings(); settings.Save(); if(speech==null || !speech.Active) status.Text="设置已保存，下次朗读生效。"; }
        catch(Exception ex) { NotifyFailure("保存设置失败："+ex.Message); }
    }
    void StopReading() {
        StopAuto();
        CancelOcr();
        if(capture!=null) capture.Cancel();
        if(speech!=null) speech.Stop();
        status.Text="已停止"; progress.Value=0;
    }
    void TogglePause() {
        if(autoMode && !manualInterlude) {
            if(autoPaused) {status.Text="字幕识别已挂起，按 CapsLock+Q 退出后可重新开始。";return;}
            bool paused=!autoSpeechPaused;
            if(speech!=null && speech.PauseStream(autoSpeechId,paused)) {
                autoSpeechPaused=paused;
                status.Text=paused?"语音已暂停，字幕继续识别；CapsLock+空格 从暂停处继续。":"字幕语音继续，按顺序朗读暂停期间识别到的内容。";
            }
            return;
        }
        if(speech==null || !speech.Active) return;
        speech.TogglePause();
        status.Text=speech.Paused?"已暂停 · CapsLock+空格 继续":"正在朗读";
    }
    void Report(int id,string text,int percent) {
        ReportStatus(id,text,percent,false);
    }
    void ReportStatus(int id,string text,int percent,bool warning) {
        if(IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke((Action)delegate {
            if(IsDisposed || Disposing) return;
            if(id==0) { ready=true; if(speech!=null && speech.Active) return; }
            else if(id==-1) { failed=true; ready=false; }
            else if(speech==null || id!=speech.CurrentId) return;
            if(manualInterlude && id==manualSpeechId && (percent==100 || percent<0)) {
                if(percent<0) {
                    PauseAuto(); status.Text="插读失败，自动识别保持暂停："+text;
                } else {
                    FinishManualInterlude();
                    if(warning) ShowWarning(text);
                }
                return;
            }
            if(autoMode && id==autoSpeechId) {
                if(percent<0) {PauseAuto(); NotifyFailure("自动朗读已暂停："+text); return;}
                if(autoPaused || autoSpeechPaused) return;
            }
            if(ocrBusy && percent>=0) return;
            status.Text=text;
            if(percent>=0) progress.Value=Math.Min(100,percent);
            if(speech!=null && speech.Paused && !warning) status.Text="已暂停 · CapsLock+空格 继续";
            if(percent<0) NotifyFailure(text);
            else if(warning) ShowWarning(text);
        }); } catch(InvalidOperationException) { }
    }
    void NotifyFailure(string text) {
        status.Text=text;
        ShowWarning(text);
    }
    void ShowWarning(string text) {
        ReaderLog.Write("notice "+text);
        tray.ShowBalloonTip(5000,"VoiceOver++",text,ToolTipIcon.Warning);
    }
    protected override void OnFormClosing(FormClosingEventArgs e) {
        if(!exiting && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; Hide(); return; }
        SystemEvents.SessionSwitch-=OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged-=OnDisplaySettingsChanged;
        StopAuto(); if(autoOcr!=null) autoOcr.Dispose();
        CancelOcr(); if(ocr!=null) ocr.Dispose();
        if(ocrService!=null) ocrService.Dispose();
        if(hook!=null) hook.Dispose(); if(capture!=null) capture.Dispose();
        instanceTimer.Stop(); instanceTimer.Dispose();
        if(speech!=null) speech.Dispose();
        tray.Visible=false; tray.Dispose();
        base.OnFormClosing(e);
    }
}
}
