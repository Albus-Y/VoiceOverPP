using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ContinuousReader {
internal sealed class Piece { internal string Text,Voice,FallbackVoice; internal float Speed; internal int Sentence,Cue; }
internal sealed class ReadingPlan {
    internal readonly List<Piece> Pieces=new List<Piece>();
    internal readonly List<int> SentenceStarts=new List<int>();
}
internal static class TextPlan {
    enum Script { Chinese, Latin, Other }
    // Inclusive Unicode Latin letter ranges, excluding Greek and Cyrillic phonetic letters.
    static readonly int[] latinLetters={
        0x41,0x5A, 0x61,0x7A, 0xAA,0xAA, 0xBA,0xBA, 0xC0,0xD6, 0xD8,0xF6, 0xF8,0x2B8, 0x2E0,0x2E4,
        0x1D00,0x1D25, 0x1D2C,0x1D5C, 0x1D62,0x1D65, 0x1D6B,0x1D77, 0x1D79,0x1DBE, 0x1E00,0x1EFF,
        0x2071,0x2071, 0x207F,0x207F, 0x2090,0x209C, 0x212A,0x212B, 0x2132,0x2132, 0x214E,0x214E, 0x2183,0x2184,
        0x2C60,0x2C7F, 0xA722,0xA787, 0xA78B,0xA7CD, 0xA7D0,0xA7D1, 0xA7D3,0xA7D3, 0xA7D5,0xA7DC, 0xA7F2,0xA7FF,
        0xAB30,0xAB5A, 0xAB5C,0xAB64, 0xAB66,0xAB69, 0xFB00,0xFB06, 0xFF21,0xFF3A, 0xFF41,0xFF5A,
        0x10780,0x10785, 0x10787,0x107B0, 0x107B2,0x107BA, 0x1DF00,0x1DF1E, 0x1DF25,0x1DF2A
    };
    const string LatinPunctuation=".,!?;:'\"()-/+_%@#&=";
    static bool IsLatinLetter(int codePoint) {
        for(int i=0;i<latinLetters.Length && codePoint>=latinLetters[i];i+=2)
            if(codePoint<=latinLetters[i+1]) return true;
        return false;
    }
    static bool IsHan(int codePoint) {
        return codePoint==0x3005 || codePoint==0x303B || codePoint==0x16FE3 ||
            (codePoint>=0x3400 && codePoint<=0x4DBF) || (codePoint>=0x4E00 && codePoint<=0x9FFF) ||
            (codePoint>=0xF900 && codePoint<=0xFAFF) || (codePoint>=0x20000 && codePoint<=0x2EE5F) ||
            (codePoint>=0x2F800 && codePoint<=0x2FA1F) || (codePoint>=0x30000 && codePoint<=0x323AF);
    }
    static bool IsSurrogatePair(string text,int index) {
        return char.IsHighSurrogate(text[index]) && index+1<text.Length && char.IsLowSurrogate(text[index+1]);
    }
    internal static bool HasLettersOrNumbers(string text) {
        for(int i=0;i<text.Length;i++) {
            // String overload handles supplementary Unicode letters as complete code points.
            UnicodeCategory category=CharUnicodeInfo.GetUnicodeCategory(text,i);
            if(char.IsLetter(text,i) || category==UnicodeCategory.DecimalDigitNumber ||
                category==UnicodeCategory.LetterNumber || category==UnicodeCategory.OtherNumber) return true;
            if(IsSurrogatePair(text,i)) {
                int codePoint=char.ConvertToUtf32(text,i);
                if(IsLatinLetter(codePoint) || IsHan(codePoint)) return true;
                i++;
            } else if(IsLatinLetter(text[i]) || IsHan(text[i])) return true;
        }
        return false;
    }
    static readonly Regex abbreviation=new Regex(@"(?i)(?:\b(?:Mr|Mrs|Ms|Dr|Prof|Sr|Jr|St|vs|etc)|\b(?:[A-Za-z]\.)*[A-Za-z])\.$",RegexOptions.Compiled);
    internal static List<Piece> Create(string text, Settings settings) {
        return CreatePlan(text,settings).Pieces;
    }
    internal static ReadingPlan CreatePlan(string text,Settings settings) {
        var plan=new ReadingPlan();
        foreach(string sentence in Sentences(text)) {
            List<Piece> pieces=Voices(sentence,settings);
            if(pieces.Count==0) continue;
            int number=plan.SentenceStarts.Count;
            plan.SentenceStarts.Add(plan.Pieces.Count);
            foreach(Piece piece in pieces) {piece.Sentence=number; plan.Pieces.Add(piece);}
        }
        return plan;
    }
    // Navigation boundaries are formed BEFORE language switching and audio chunking.
    internal static List<string> Sentences(string text) {
        var result=new List<string>(); var buffer=new StringBuilder();
        for(int i=0;i<text.Length;i++) {
            char c=text[i]; if(c=='\0') continue;
            buffer.Append(c);
            bool boundary="。！？!?\n；;".IndexOf(c)>=0;
            if(c=='.' && (i+1==text.Length || char.IsWhiteSpace(text[i+1]) || "\"”’')）】]".IndexOf(text[i+1])>=0))
                boundary=!abbreviation.IsMatch(buffer.ToString());
            // An exceptionally long sentence uses natural clause boundaries;
            // unpunctuated text has the same bounded fallback as audio chunks.
            bool pair=IsSurrogatePair(text,i);
            if(buffer.Length>=100 && ("，,、".IndexOf(c)>=0 || char.IsWhiteSpace(c))) boundary=true;
            if(buffer.Length>=240 && !pair) boundary=true;
            if(boundary) {
                while(i+1<text.Length && "。！？!?\"”’')）】]".IndexOf(text[i+1])>=0) buffer.Append(text[++i]);
                string sentence=buffer.ToString(); buffer.Length=0;
                if(!string.IsNullOrWhiteSpace(sentence)) result.Add(sentence);
            }
        }
        if(!string.IsNullOrWhiteSpace(buffer.ToString())) result.Add(buffer.ToString());
        return result;
    }
    static List<Piece> Voices(string text,Settings settings) {
        var pieces=new List<Piece>();
        int start=0;
        Script current=Script.Chinese;
        for(int i=0;i<text.Length;) {
            bool pair=IsSurrogatePair(text,i);
            int codePoint=pair?char.ConvertToUtf32(text,i):text[i];
            Script next=ScriptAt(text,i,codePoint,current,settings.AutoEnglish);
            if(next!=current) {
                if(i>start) Add(pieces,text.Substring(start,i-start),current,settings);
                current=next; start=i;
            }
            i+=pair?2:1;
        }
        if(start<text.Length) Add(pieces,text.Substring(start),current,settings);
        return pieces;
    }
    static Script ScriptAt(string text,int index,int codePoint,Script current,bool autoEnglish) {
        if(IsHan(codePoint)) return Script.Chinese;
        if(IsLatinLetter(codePoint)) return autoEnglish?Script.Latin:Script.Chinese;
        char c=text[index];
        if(current==Script.Latin && (char.IsWhiteSpace(c) || (c>='0' && c<='9') || LatinPunctuation.IndexOf(c)>=0))
            return Script.Latin;
        UnicodeCategory category=CharUnicodeInfo.GetUnicodeCategory(text,index);
        if(category==UnicodeCategory.NonSpacingMark || category==UnicodeCategory.SpacingCombiningMark || category==UnicodeCategory.EnclosingMark)
            return current;
        // Isolate other scripts so a failed fragment cannot take adjacent readable text with it.
        return char.IsLetter(text,index)?Script.Other:Script.Chinese;
    }
    static void Add(List<Piece> result,string text,Script script,Settings settings) {
        string voice=settings.ChineseVoice, fallback=null;
        float speed=settings.ChineseSpeed;
        if(script==Script.Latin) {
            voice=settings.EnglishVoice; speed=settings.EnglishSpeed;
            fallback=voice=="Samantha"?"Daniel":"Samantha";
        } else if(script==Script.Chinese) fallback=voice=="Ting-Ting"?"Tian-Tian":"Ting-Ting";
        StringBuilder buffer=new StringBuilder();
        for(int i=0;i<text.Length;i++) {
            char c=text[i];
            if(c=='\0') continue;
            buffer.Append(c);
            bool pair=IsSurrogatePair(text,i);
            bool boundary="。！？!?\n；;".IndexOf(c)>=0 || (c=='.' && (i+1==text.Length || char.IsWhiteSpace(text[i+1])));
            if(!pair && (boundary || buffer.Length>=180)) Flush(result,buffer,voice,speed,fallback);
        }
        Flush(result,buffer,voice,speed,fallback);
    }
    static void Flush(List<Piece> result,StringBuilder buffer,string voice,float speed,string fallback) {
        string text=buffer.ToString(); buffer.Length=0;
        if(!string.IsNullOrWhiteSpace(text)) result.Add(new Piece {Text=text,Voice=voice,Speed=speed,FallbackVoice=fallback});
    }
}
internal sealed class SpeechService : IDisposable {
    sealed class Session {
        internal string Text; internal Settings Settings; internal ReadingPlan Plan;
        internal int Sentence; internal bool Started,Remembered;
        internal readonly HashSet<int> UnspokenChunks=new HashSet<int>();
        internal StreamState Stream;
    }
    sealed class StreamAudio { internal Piece Piece; internal byte[] Pcm; internal string Voice; }
    sealed class StreamState {
        internal readonly Queue<Piece> Text=new Queue<Piece>();
        internal readonly Queue<StreamAudio> Audio=new Queue<StreamAudio>();
        internal readonly Queue<int> Cues=new Queue<int>();
        internal int LastQueuedCue,Characters,Unspoken;
        internal volatile int SkippedCue;
        internal long PcmBytes;
        internal double TextSeconds,QueuedSeconds,PlayingSeconds;
        internal bool Paused;
        internal volatile bool Ended;
        internal Exception Failure;
    }
    const int MaximumStreamCharacters=500000;
    const int MaximumStreamPcmBytes=8*1024*1024;
    sealed class Request { internal int Id, StartSentence; internal Session Session; }
    readonly object gate=new object();
    readonly AutoResetEvent wake=new AutoResetEvent(false);
    readonly Thread worker;
    readonly string resources;
    readonly Action<int,string,int> report,reportWarning;
    readonly Action<string> log;
    readonly Func<AudioOutput> createOutput;
    readonly Func<string,string,float,int,Func<bool>,byte[]> renderOverride;
    Request pending;
    Session current;
    string lastReadText;
    AudioOutput output;
    volatile bool closing;
    int generation;
    volatile bool active;
    internal bool Active { get { return active; } }
    internal bool Paused { get { lock(gate) return current!=null && current.Stream!=null ? current.Stream.Paused : output!=null && output.Paused; } }
    internal int CurrentId { get { return Volatile.Read(ref generation); } }
    internal int CurrentSentence { get { lock(gate) return current==null || current.Stream!=null?-1:current.Sentence; } }
    internal string LastReadText { get { lock(gate) return lastReadText; } }
    // The injected renderer lets queue/cancellation tests run without loading native voices or playing sound.
    internal SpeechService(string resources,Action<int,string,int> report,Action<string> log,Func<AudioOutput> createOutput=null,
        Func<string,string,float,int,Func<bool>,byte[]> renderOverride=null,Action<int,string,int> reportWarning=null) {
        this.resources=resources; this.report=report; this.log=log;
        this.createOutput=createOutput??delegate {return new AudioOutput(new WaveOutApi(),log);};
        this.renderOverride=renderOverride; this.reportWarning=reportWarning??report;
        worker=new Thread(Run) { IsBackground=true, Name="独立语音与音频线程" }; worker.Start();
    }
    internal int Read(string text,Settings settings) {
        lock(gate) {
            int id=Interlocked.Increment(ref generation);
            current=new Session {Text=text,Settings=settings.Copy()};
            pending=new Request {Id=id,Session=current}; active=true;
            if(output!=null) output.Stop();
            Monitor.PulseAll(gate); wake.Set(); return id;
        }
    }
    internal int BeginStream(Settings settings) {
        lock(gate) {
            int id=Interlocked.Increment(ref generation);
            current=new Session {Settings=settings.Copy(),Stream=new StreamState()};
            pending=new Request {Id=id,Session=current}; active=true;
            if(output!=null) output.Stop();
            Monitor.PulseAll(gate); wake.Set();
            log("stream-begin id="+id); return id;
        }
    }
    internal bool AppendStream(int id,string text,int cue=1) {
        if(string.IsNullOrWhiteSpace(text)) return false;
        Settings snapshot;
        lock(gate) {
            if(!IsStream(id)) return false;
            snapshot=current.Settings;
        }
        if(text.Length>MaximumStreamCharacters) throw new InvalidOperationException("自动朗读待播内容超过 50 万字符，请按 CapsLock+Q 退出后重新开始。");
        List<Piece> pieces=TextPlan.Create(text,snapshot);
        int characters=0; foreach(Piece piece in pieces) characters+=piece.Text.Length;
        lock(gate) {
            if(!IsStream(id)) return false;
            StreamState stream=current.Stream;
            if(cue<=stream.SkippedCue || pieces.Count==0) return true;
            if(characters>MaximumStreamCharacters-stream.Characters)
                throw new InvalidOperationException("自动朗读待播内容超过 50 万字符，请按 CapsLock+Q 退出后重新开始。");
            if(cue!=stream.LastQueuedCue) {stream.Cues.Enqueue(cue); stream.LastQueuedCue=cue;}
            foreach(Piece piece in pieces) {piece.Cue=cue; stream.Text.Enqueue(piece); stream.TextSeconds+=EstimateSeconds(piece);}
            stream.Characters+=characters;
            Monitor.PulseAll(gate);
            log("stream-append id="+id+" chars="+characters+" pending="+stream.Characters);
            return true;
        }
    }
    // Caller owns gate. A stale OCR result can never append to the next reading session.
    bool IsStream(int id) {
        return !closing && active && id==generation && current!=null && current.Stream!=null && !current.Stream.Ended;
    }
    internal bool SkipStreamCue(int id,int observedCue) {
        lock(gate) {
            if(!IsStream(id) || current.Stream.Paused) return false;
            StreamState stream=current.Stream;
            int cue=stream.Cues.Count>0?stream.Cues.Dequeue():observedCue;
            if(cue<=stream.SkippedCue) return false;
            stream.SkippedCue=cue;
            while(stream.Text.Count>0 && stream.Text.Peek().Cue<=cue) {
                Piece piece=stream.Text.Dequeue();
                stream.Characters-=piece.Text.Length;
                stream.TextSeconds=Math.Max(0,stream.TextSeconds-EstimateSeconds(piece));
            }
            while(stream.Audio.Count>0 && stream.Audio.Peek().Piece.Cue<=cue) {
                byte[] pcm=stream.Audio.Dequeue().Pcm;
                stream.PcmBytes-=pcm.Length;
                stream.QueuedSeconds=Math.Max(0,stream.QueuedSeconds-pcm.Length/44100.0);
            }
            if(output!=null) output.Stop();
            Monitor.PulseAll(gate);
            return true;
        }
    }
    internal bool PauseStream(int id,bool paused) {
        lock(gate) {
            if(!IsStream(id)) return false;
            current.Stream.Paused=paused;
            if(output!=null) output.Pause(paused);
            Monitor.PulseAll(gate);
            log(paused?"stream-pause":"stream-resume"); return true;
        }
    }
    internal double StreamBufferedSeconds(int id) {
        lock(gate) {
            if(!IsStream(id)) return 0;
            StreamState stream=current.Stream;
            // Entire current PCM is counted conservatively; pending text uses the selected voice speed.
            return stream.QueuedSeconds+stream.PlayingSeconds+Math.Max(0,stream.TextSeconds);
        }
    }
    static double EstimateSeconds(Piece piece) {
        return piece.Text.Length/(6.0*Math.Max(.5,piece.Speed));
    }
    internal int Repeat(Settings settings,out string text) {
        lock(gate) {
            text=lastReadText;
            // Always create a fresh session at sentence zero, even after pause,
            // stop, completion, or sentence navigation. Never read the clipboard.
            return string.IsNullOrEmpty(text)?0:Read(text,settings);
        }
    }
    internal void Stop() {
        lock(gate) { Interlocked.Increment(ref generation); pending=null; current=null; active=false; if(output!=null) output.Stop(); Monitor.PulseAll(gate); }
        log("stop");
    }
    internal void TogglePause() {
        lock(gate) {
            if(current!=null && current.Stream!=null) {PauseStream(generation,!current.Stream.Paused); return;}
            if(!active || output==null) return; output.Pause(!output.Paused); log(output.Paused ? "pause":"resume");
        }
    }
    internal bool Move(int direction) {
        lock(gate) {
            // A paused, stopped, finished, or not-yet-started reading never queues a seek.
            if(direction==0 || !active || output==null || output.Paused || current==null || current.Stream!=null || !current.Started || current.Plan==null)
                return false;
            int from=current.Sentence;
            int target=Math.Max(0,Math.Min(current.Plan.SentenceStarts.Count-1,from+(direction<0?-1:1)));
            if(target==from) return false;
            int id=Interlocked.Increment(ref generation);
            // Commit immediately, so quick repeated presses accumulate from the last target.
            current.Sentence=target;
            pending=new Request {Id=id,Session=current,StartSentence=target};
            output.Stop(); wake.Set();
            log("seek id="+id+" from="+from+" sentence="+target);
            return true;
        }
    }
    void Run() {
        Vocalizer engine=null;
        try {
            if(renderOverride==null) engine=new Vocalizer(resources);
            Func<string,string,float,int,Func<bool>,byte[]> render=renderOverride;
            if(render==null) render=engine.Render;
            lock(gate) {
                output=createOutput();
                if(current!=null && current.Stream!=null && current.Stream.Paused) output.Pause(true);
            }
            report(0,"已就绪",0); log("engine-ready");
            while(!closing) {
                wake.WaitOne(); if(closing) break;
                Request request;
                lock(gate) { request=pending; pending=null; }
                if(request==null) continue;
                Func<bool> canceled=delegate {return closing || request.Id!=CurrentId;};
                try {
                    Session session=request.Session;
                    if(session.Stream!=null) { RunStream(request,render); continue; }
                    ReadingPlan plan=session.Plan??TextPlan.CreatePlan(session.Text,session.Settings);
                    lock(gate) {if(canceled()) continue; session.Plan=plan;}
                    List<Piece> pieces=plan.Pieces;
                    int first=plan.SentenceStarts.Count==0?0:plan.SentenceStarts[request.StartSentence];
                    log("job-start id="+request.Id+" chars="+session.Text.Length+" chunks="+pieces.Count+" sentences="+plan.SentenceStarts.Count+" start="+request.StartSentence);
                    int played=0, silent=0;
                    for(int index=first;index<pieces.Count;index++) {
                        if(canceled()) break;
                        Piece piece=pieces[index];
                        report(request.Id,"正在合成 · "+piece.Voice,index*100/Math.Max(1,pieces.Count));
                        log("render-start id="+request.Id+" chunk="+index+" sentence="+piece.Sentence+" voice="+piece.Voice+" chars="+piece.Text.Length);
                        string voice;
                        byte[] pcm=RenderPiece(request,piece,render,canceled,out voice);
                        if(canceled()) break;
                        if(pcm.Length==0) {
                            bool unspoken=TextPlan.HasLettersOrNumbers(piece.Text);
                            if(unspoken) {
                                lock(gate) {if(canceled()) break; session.UnspokenChunks.Add(index);}
                            } else silent++;
                            log((unspoken?"unspoken-fragment":"silent-fragment")+" id="+request.Id+" chunk="+index+" sentence="+piece.Sentence+" voice="+voice+" chars="+piece.Text.Length);
                            continue;
                        }
                        lock(gate) {
                            if(canceled()) break;
                            session.Sentence=piece.Sentence; session.Started=true; session.UnspokenChunks.Remove(index);
                        }
                        report(request.Id,"正在朗读 · "+voice+" · 第 "+(piece.Sentence+1)+" / "+plan.SentenceStarts.Count+" 句",index*100/Math.Max(1,pieces.Count));
                        log("audio-start id="+request.Id+" chunk="+index+" sentence="+piece.Sentence+" bytes="+pcm.Length);
                        output.Play(pcm,canceled,delegate {
                            lock(gate) {
                                if(canceled() || session.Remembered) return;
                                lastReadText=session.Text; session.Remembered=true;
                                log("history-save id="+request.Id+" chars="+session.Text.Length);
                            }
                        });
                        if(!canceled()) {played++; log("audio-done id="+request.Id+" chunk="+(index+1));}
                    }
                    lock(gate) {
                        if(!canceled()) {
                            active=false;
                            string status=session.Started?"朗读完成":"没有可发音的内容";
                            int unspoken=session.UnspokenChunks.Count;
                            if(unspoken==0) report(request.Id,status,100);
                            else {
                                int firstUnspoken=pieces.Count;
                                foreach(int index in session.UnspokenChunks) firstUnspoken=Math.Min(firstUnspoken,index);
                                string position=(unspoken==1?"第 ":"首处在第 ")+(pieces[firstUnspoken].Sentence+1)+" 句";
                                reportWarning(request.Id,status+"，有 "+unspoken+" 处未能朗读（"+position+"）",100);
                            }
                            log("job-complete id="+request.Id+" played="+played+" silent="+silent+" unspoken="+unspoken);
                        }
                    }
                } catch(Exception ex) {
                    lock(gate) if(!canceled()) { active=false; report(request.Id,"朗读失败："+ex.Message,-1); log("job-error "+ex); }
                }
            }
        } catch(Exception ex) { active=false; report(-1,"语音初始化失败："+ex.Message,-1); log("engine-error "+ex); }
        finally {
            lock(gate) { if(output!=null) { output.Dispose(); output=null; } }
            if(engine!=null) engine.Dispose();
        }
    }
    byte[] RenderPiece(Request request,Piece piece,Func<string,string,float,int,Func<bool>,byte[]> render,Func<bool> canceled,out string voice) {
        voice=piece.Voice;
        int volume=request.Session.Settings.Volume;
        byte[] pcm=render(piece.Text,voice,piece.Speed,volume,canceled);
        if(pcm!=null && pcm.Length==0 && piece.FallbackVoice!=null && !canceled() && TextPlan.HasLettersOrNumbers(piece.Text)) {
            voice=piece.FallbackVoice;
            log("render-fallback id="+request.Id+" voice="+voice+" chars="+piece.Text.Length);
            pcm=render(piece.Text,voice,piece.Speed,volume,canceled);
        }
        if(pcm==null && !canceled()) throw new InvalidDataException("语音引擎没有返回音频结果。");
        return pcm;
    }
    void RunStream(Request request,Func<string,string,float,int,Func<bool>,byte[]> render) {
        StreamState stream=request.Session.Stream;
        // Never lock gate inside this callback: AudioOutput invokes it while holding its own lock.
        Func<bool> canceled=delegate {return closing || request.Id!=CurrentId || stream.Ended;};
        var player=new Thread(delegate() { PlayStream(request,canceled); }) {IsBackground=true,Name="自动朗读音频队列"};
        player.Start();
        try {
            while(!canceled()) {
                Piece piece;
                lock(gate) {
                    while(!canceled() && stream.Failure==null &&
                        (stream.Paused || stream.Text.Count==0 || stream.Audio.Count>=2 || stream.QueuedSeconds>=1.5))
                        Monitor.Wait(gate,100);
                    if(stream.Failure!=null) throw stream.Failure;
                    if(canceled()) break;
                    piece=stream.Text.Dequeue();
                }
                log("stream-render id="+request.Id+" chars="+piece.Text.Length+" voice="+piece.Voice);
                Func<bool> skipPiece=delegate {return canceled() || piece.Cue<=stream.SkippedCue;};
                string voice=piece.Voice;
                byte[] pcm=skipPiece()?null:RenderPiece(request,piece,render,skipPiece,out voice);
                if(canceled()) break;
                if(pcm!=null && pcm.Length>MaximumStreamPcmBytes)
                    throw new InvalidDataException("自动朗读单个片段的音频过长，请缩小识别区域后重试。");
                lock(gate) {
                    while(!skipPiece() && stream.Failure==null && stream.PcmBytes+pcm.Length>MaximumStreamPcmBytes)
                        Monitor.Wait(gate,100);
                    if(stream.Failure!=null) throw stream.Failure;
                    if(canceled()) break;
                    stream.Characters-=piece.Text.Length;
                    stream.TextSeconds=Math.Max(0,stream.TextSeconds-EstimateSeconds(piece));
                    if(!skipPiece()) {
                        if(pcm.Length>0) {
                            stream.Audio.Enqueue(new StreamAudio {Piece=piece,Pcm=pcm,Voice=voice});
                            stream.PcmBytes+=pcm.Length; stream.QueuedSeconds+=pcm.Length/44100.0;
                        } else if(TextPlan.HasLettersOrNumbers(piece.Text)) {
                            stream.Unspoken++;
                            log("stream-unspoken-fragment id="+request.Id+" cue="+piece.Cue+" voice="+voice+" chars="+piece.Text.Length);
                        }
                    }
                    Monitor.PulseAll(gate);
                }
            }
        } finally {
            lock(gate) {
                stream.Ended=true; stream.Text.Clear(); stream.Audio.Clear();
                stream.Characters=0; stream.TextSeconds=0; stream.QueuedSeconds=0;
                if(request.Id==CurrentId && output!=null) output.Stop();
                Monitor.PulseAll(gate);
            }
            // A later manual Read cannot use the same device until the old player has relinquished it.
            player.Join();
        }
    }
    void PlayStream(Request request,Func<bool> canceled) {
        StreamState stream=request.Session.Stream;
        int lastIdleUnspoken=-1;
        try {
            while(!canceled()) {
                StreamAudio audio;
                lock(gate) {
                    while(!canceled() && (stream.Paused || stream.Audio.Count==0)) {
                        if(!stream.Paused && lastIdleUnspoken!=stream.Unspoken) {
                            string status="自动识别中，等待新文字…";
                            if(stream.Unspoken>0) status+=" · 有 "+stream.Unspoken+" 处未能朗读";
                            report(request.Id,status,0); lastIdleUnspoken=stream.Unspoken;
                        }
                        Monitor.Wait(gate,100);
                    }
                    if(canceled()) break;
                    audio=stream.Audio.Dequeue();
                    stream.QueuedSeconds=Math.Max(0,stream.QueuedSeconds-audio.Pcm.Length/44100.0);
                    if(audio.Piece.Cue<=stream.SkippedCue) {
                        stream.PcmBytes-=audio.Pcm.Length; Monitor.PulseAll(gate); continue;
                    }
                    while(stream.Cues.Count>0 && stream.Cues.Peek()<audio.Piece.Cue) stream.Cues.Dequeue();
                    stream.PlayingSeconds=audio.Pcm.Length/44100.0;
                    lastIdleUnspoken=-1; Monitor.PulseAll(gate);
                }
                try {
                    report(request.Id,"自动朗读 · "+audio.Voice,0);
                    log("stream-audio-start id="+request.Id+" bytes="+audio.Pcm.Length);
                    output.Play(audio.Pcm,delegate {return canceled() || audio.Piece.Cue<=stream.SkippedCue;});
                    if(!canceled()) log("stream-audio-done id="+request.Id);
                } finally {
                    lock(gate) {
                        stream.PlayingSeconds=0; stream.PcmBytes-=audio.Pcm.Length;
                        Monitor.PulseAll(gate);
                    }
                }
            }
        } catch(Exception error) {
            lock(gate) { stream.Failure=error; Monitor.PulseAll(gate); }
        }
    }
    public void Dispose() {
        closing=true; Stop(); wake.Set();
        if(worker.Join(3000)) wake.Dispose();
    }
}
}
