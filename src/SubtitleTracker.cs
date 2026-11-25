using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ContinuousReader {
// Pure state machine. Each Observe call represents a DIFFERENT captured frame;
// the caller owns capture timing, cancellation and the ordered speech queue.
// Only confirmed text is emitted. Already emitted text is never corrected by
// replaying a whole cue. Rolling captions are intentionally outside this scope.
internal sealed class SubtitleTracker {
    internal const int MaximumTextLength=8192;
    const long MaximumWait=800, QuietWait=400, ClearWait=600;
    string observed="",confirmed="",replacement="";
    int submitted,replacementFrames;
    long lastTime=-1,changedAt,pendingAt=-1,blankAt=-1,replacementAt,ambiguousAt=-1;
    readonly List<string> recent=new List<string>();
    readonly Func<string,int,int> wordBoundary;
    internal int Cue {get; private set;}
    string currentText="";
    internal string CurrentText {get {return currentText;}}
    internal SubtitleTracker():this(null) {}
    internal SubtitleTracker(Func<string,int,int> wordBoundary) {this.wordBoundary=wordBoundary;}

    // An interlude discards the old speech queue. Do not flush its unsubmitted
    // remainder as an obsolete cue when observation resumes on a new caption.
    internal void DiscardPending() {
        submitted=confirmed.Length;pendingAt=-1;
        replacement="";replacementFrames=0;ambiguousAt=-1;
        recent.Clear(); if(observed.Length!=0) Remember(observed);
    }

    internal void Reset() {
        Cue=0;
        observed=confirmed=replacement=currentText="";
        submitted=replacementFrames=0;
        lastTime=-1; changedAt=0; pendingAt=blankAt=-1; replacementAt=0;
        ambiguousAt=-1;recent.Clear();
    }

    internal List<string> Observe(string text,long nowMilliseconds,double bufferedSeconds) {
        var chunks=new List<string>();
        Observe(text,nowMilliseconds,bufferedSeconds,delegate(int cue,string chunk) {chunks.Add(chunk);});
        return chunks;
    }
    internal void Observe(string text,long nowMilliseconds,double bufferedSeconds,Action<int,string> emit) {
        if(nowMilliseconds<0) throw new ArgumentOutOfRangeException("nowMilliseconds");
        // A duplicate/stale result is not independent evidence of stability.
        if(nowMilliseconds<=lastTime) return;
        string next=Normalize(text);
        lastTime=nowMilliseconds;
        if(!HasSpeech(next)) next="";
        if(next.Length==0) {
            replacement=""; replacementFrames=0;
            if(blankAt<0) blankAt=nowMilliseconds;
            if(observed.Length!=0 && nowMilliseconds-blankAt>=ClearWait) {
                Flush(emit);
                observed=confirmed=currentText="";submitted=0;pendingAt=-1;
                ambiguousAt=-1;recent.Clear();
            } else EmitReady(nowMilliseconds,bufferedSeconds,emit);
            return;
        }
        blankAt=-1;
        if(observed.Length==0) {
            Cue++;
            observed=currentText=next;changedAt=nowMilliseconds;
            Remember(next);
            return;
        }
        string observedKey=ContentKey(observed),nextKey=ContentKey(next);
        bool prefixRetreat=observedKey.Length>nextKey.Length && observedKey.StartsWith(nextKey,StringComparison.Ordinal);
        if(prefixRetreat) {
            // Losing a suffix is not evidence of a new cue. Keep confirmed
            // text and its submitted offset, but discard a merely observed
            // tail: one false glyph must not poison later growth or keep an
            // otherwise settled English word waiting for that glyph forever.
            replacement="";replacementFrames=0;
            Remember(next);
            Confirm(StableCandidate(observed,next,nowMilliseconds),nowMilliseconds);
            observed=ContentKey(confirmed).Length>nextKey.Length?confirmed:next;
            currentText=observed;
            EmitReady(nowMilliseconds,bufferedSeconds,emit);
            return;
        }
        // A suffix seen in only one frame has not become part of the cue.
        // Its replacement can still extend the same confirmed prefix without
        // replaying that prefix; the new suffix needs its own second frame.
        string confirmedKey=ContentKey(confirmed);
        bool replacingUnconfirmedTail=confirmedKey.Length>0 &&
            observedKey.StartsWith(confirmedKey,StringComparison.Ordinal) &&
            nextKey.StartsWith(confirmedKey,StringComparison.Ordinal);
        if(SameCue(observed,next) || replacingUnconfirmedTail) {
            replacement=""; replacementFrames=0;
            Remember(next);
            string stable=StableCandidate(observed,next,nowMilliseconds);
            Confirm(stable,nowMilliseconds);
            // Temporary partial OCR must not erase a longer observed cue. It
            // also must not count as quiet evidence for the missing tail.
            int aligned;
            bool continued=nextKey.Length>observedKey.Length && nextKey.StartsWith(observedKey,StringComparison.Ordinal);
            if(!continued && AlignedPrefix(observedKey,nextKey,out aligned)) continued=nextKey.Length>aligned;
            if(continued) changedAt=nowMilliseconds;
            if(!observedKey.StartsWith(nextKey,StringComparison.Ordinal) || observedKey==nextKey)
                observed=next;
            currentText=observed;
            EmitReady(nowMilliseconds,bufferedSeconds,emit);
            return;
        }

        // Keep the old cue alive through a single corrupt frame. A replacement
        // is committed only after a compatible second observation of that cue.
        if(replacement.Length==0 || !SameCue(replacement,next)) {
            replacement=next;replacementFrames=1;replacementAt=nowMilliseconds;
            EmitReady(nowMilliseconds,bufferedSeconds,emit);
            return;
        }
        int length=CommonPrefix(ContentKey(replacement),nextKey);
        replacementFrames++;
        string newStable=next.Substring(0,RawBoundary(next,length));
        if(replacementFrames>=2 && HasSpeech(newStable)) {
            Flush(emit);
            Cue++;
            observed=currentText=next;confirmed="";submitted=0;pendingAt=-1;
            changedAt=replacement==next?replacementAt:nowMilliseconds;
            ambiguousAt=-1;recent.Clear();Remember(replacement);Remember(next);
            replacement="";replacementFrames=0;
            Confirm(newStable,nowMilliseconds);
            EmitReady(nowMilliseconds,bufferedSeconds,emit);
        } else replacement=next;
        return;
    }

    void Remember(string text) {
        recent.Add(text);
        if(recent.Count>6) recent.RemoveAt(0);
    }

    string StableCandidate(string before,string next,long now) {
        string oldKey=ContentKey(before),newKey=ContentKey(next);
        int prefix=CommonPrefix(oldKey,newKey),endpoint;
        string plain=next.Substring(0,RawBoundary(next,prefix));
        if(prefix==Math.Min(oldKey.Length,newKey.Length)) {ambiguousAt=-1;return plain;}
        if(!AlignedPrefix(oldKey,newKey,out endpoint)) return plain;
        string aligned=next.Substring(0,RawBoundary(next,endpoint));
        // A confirmed character can anchor alignment across a flickering OCR
        // character. Retain that known prefix and confirm the agreeing suffix.
        // This avoids blocking every later word behind one unstable glyph.
        if(ContentKey(confirmed).Length>prefix && SameCue(confirmed,aligned)) {
            int mapped=MapSubmitted(confirmed,aligned,confirmed.Length);
            ambiguousAt=-1;
            return confirmed+aligned.Substring(mapped);
        }
        if(ambiguousAt<0) ambiguousAt=now;
        if(now-ambiguousAt<MaximumWait) return plain;

        // No version of this small internal edit has stabilized. Vote only
        // among text actually observed around the same unchanged anchors.
        // A tie chooses the newest observed version after the bounded wait.
        int suffix=CommonSuffix(oldKey,newKey.Substring(0,endpoint),prefix);
        int newEnd=endpoint-suffix;
        string anchor=newKey.Substring(newEnd,Math.Min(3,suffix));
        var votes=new Dictionary<string,int>();
        string winner=newKey.Substring(prefix,newEnd-prefix);int best=0;
        foreach(string sample in recent) {
            string key=ContentKey(sample);
            if(key.Length<prefix || !key.StartsWith(newKey.Substring(0,prefix),StringComparison.Ordinal)) continue;
            for(int at=prefix;at<=Math.Min(prefix+2,key.Length-anchor.Length);at++) {
                if(string.CompareOrdinal(key,at,anchor,0,anchor.Length)!=0) continue;
                string value=key.Substring(prefix,at-prefix);int count;
                votes.TryGetValue(value,out count);votes[value]=count+1;
                break;
            }
        }
        // Iterate newest last so equally supported spellings do not stall.
        foreach(string sample in recent) {
            string key=ContentKey(sample);
            if(key.Length<prefix || !key.StartsWith(newKey.Substring(0,prefix),StringComparison.Ordinal)) continue;
            for(int at=prefix;at<=Math.Min(prefix+2,key.Length-anchor.Length);at++) {
                if(string.CompareOrdinal(key,at,anchor,0,anchor.Length)!=0) continue;
                string value=key.Substring(prefix,at-prefix);int count;
                if(votes.TryGetValue(value,out count) && count>=best) {best=count;winner=value;}
                break;
            }
        }
        ambiguousAt=-1;
        return next.Substring(0,RawStart(next,prefix))+winner+
            next.Substring(RawStart(next,newEnd),RawBoundary(next,endpoint)-RawStart(next,newEnd));
    }

    void Confirm(string stable,long now) {
        if(stable.Length==0 || confirmed.StartsWith(stable,StringComparison.Ordinal)) return;
        // OCR can lose a suffix and change punctuation in the same frame.
        // Raw StartsWith alone would then remap the submitted offset backward.
        string oldKey=ContentKey(confirmed),stableKey=ContentKey(stable);
        if(oldKey.Length>stableKey.Length && oldKey.StartsWith(stableKey,StringComparison.Ordinal)) return;
        if(confirmed.Length==0 || stable.StartsWith(confirmed,StringComparison.Ordinal)) {
            confirmed=stable;
        } else if(SameCue(confirmed,stable)) {
            submitted=MapSubmitted(confirmed,stable,submitted);
            confirmed=stable;
        } else return;
        if(submitted<confirmed.Length && pendingAt<0) pendingAt=now;
    }

    void EmitReady(long now,double bufferedSeconds,Action<int,string> emit) {
        bool quiet=now-changedAt>=QuietWait;
        while(submitted<confirmed.Length) {
            string pending=confirmed.Substring(submitted);
            int target=bufferedSeconds>=.8?16:12;
            int end=PhraseEnd(pending,target);
            if(end==0) {
                bool deadline=pendingAt>=0 && now-pendingAt>=MaximumWait;
                // A settled whole caption can release its final short phrase.
                if(quiet && CoversObservation()) end=pending.Length;
                else if(pending.Length>=target) end=WordBoundary(pending,SafeBoundary(pending,target,false));
                else if(deadline) end=WordBoundary(pending,SafeBoundary(pending,pending.Length,false));
            }
            if(end==0) break;
            Emit(end,emit);
            // Newly remaining text was already waiting, so do not restart the
            // oldest-text deadline merely because a preceding phrase was sent.
        }
        if(submitted>=confirmed.Length) pendingAt=-1;
    }

    int WordBoundary(string text,int safeEnd) {
        if(safeEnd<=0 || wordBoundary==null) return safeEnd;
        int suggested=wordBoundary(text,safeEnd);
        if(suggested<=0 || suggested>safeEnd) return safeEnd;
        int checkedEnd=SafeBoundary(text,suggested,false);
        return checkedEnd>0?checkedEnd:safeEnd;
    }

    bool CoversObservation() {
        string a=ContentKey(confirmed),b=ContentKey(observed);int endpoint;
        return a==b || (AlignedPrefix(a,b,out endpoint) && endpoint==b.Length);
    }

    void Emit(int length,Action<int,string> emit) {
        string fragment=confirmed.Substring(submitted,length).Trim();
        submitted+=length;
        if(HasSpeech(fragment)) emit(Cue,fragment);
    }

    void Flush(Action<int,string> emit) {
        if(submitted<confirmed.Length) Emit(confirmed.Length-submitted,emit);
        pendingAt=-1;
    }

    static int PhraseEnd(string text,int target) {
        // Punctuation is more useful than an arbitrary count. Bound a very
        // long clause so the first sound need not wait for its far-away end.
        int limit=Math.Min(text.Length,target+8);
        for(int i=0;i<limit;i++) {
            if("，,。！？!?；;：:".IndexOf(text[i])<0) continue;
            // Decimal numbers and times must remain one token.
            if((text[i]==',' || text[i]==':' || text[i]=='：') && i>0 && i+1<text.Length &&
                char.IsDigit(text[i-1]) && char.IsDigit(text[i+1])) continue;
            int end=i+1;
            while(end<text.Length && "。！？!?\"”’')）】]".IndexOf(text[end])>=0) end++;
            return end;
        }
        // ASCII periods are sentence punctuation only after a complete token.
        for(int i=0;i<limit;i++) if(text[i]=='.' &&
            (i+1==text.Length || char.IsWhiteSpace(text[i+1]))) {
            if(i>0 && IsAsciiWord(text[i-1])) continue;
            return i+1;
        }
        return 0;
    }

    static int SafeBoundary(string text,int desired,bool complete) {
        int at=Math.Min(desired,text.Length);
        if(at>0 && at<text.Length && char.IsHighSurrogate(text[at-1]) && char.IsLowSurrogate(text[at])) at--;
        // Avoid splitting Latin words, abbreviations and numbers. At the end
        // of a growing observation a Latin token still lacks a right boundary.
        while(at>0) {
            char left=text[at-1];
            bool growingToken=at==text.Length && !complete && IsAsciiWord(left);
            bool middleToken=at<text.Length && IsAsciiWord(left) && IsAsciiWord(text[at]);
            if(!growingToken && !middleToken) return at;
            at--;
        }
        return 0;
    }

    static bool IsAsciiWord(char c) {
        return c<128 && (char.IsLetterOrDigit(c) || "'._-/:+%".IndexOf(c)>=0);
    }

    static bool SameCue(string before,string after) {
        if(before==after || before.StartsWith(after,StringComparison.Ordinal) || after.StartsWith(before,StringComparison.Ordinal)) return true;
        string a=ContentKey(before),b=ContentKey(after);
        if(a.StartsWith(b,StringComparison.Ordinal) || b.StartsWith(a,StringComparison.Ordinal)) return true;
        int endpoint;
        return AlignedPrefix(a,b,out endpoint);
    }

    // Tolerate only small INTERNAL OCR edits with a substantial unchanged
    // suffix. A changed ending is a new cue, even when both cues start alike.
    // Number/negation changes are deliberately not folded into OCR noise.
    static bool AlignedPrefix(string before,string after,out int endpoint) {
        endpoint=0;
        if(before.Length<6) return false;
        int best=3;
        for(int size=Math.Max(1,before.Length-2);size<=Math.Min(after.Length,before.Length+2);size++) {
            string prefix=after.Substring(0,size);
            int common=CommonPrefix(before,prefix);
            int suffix=CommonSuffix(before,prefix,common);
            if(suffix<2) continue;
            int oldCount=before.Length-common-suffix,newCount=size-common-suffix;
            int edits=Math.Max(oldCount,newCount);
            if(edits==0 || edits>2 || edits>=best) continue;
            if(Sensitive(before,common,oldCount) || Sensitive(prefix,common,newCount)) continue;
            best=edits;endpoint=size;
        }
        return endpoint>0;
    }

    static bool Sensitive(string text,int start,int length) {
        for(int i=start;i<start+length;i++)
            if(char.IsDigit(text[i]) || "不没未无勿别非否".IndexOf(text[i])>=0 || NumericPunctuation(text,i)) return true;
        return false;
    }

    static int MapSubmitted(string before,string after,int position) {
        if(position==0) return 0;
        int keyPosition=ContentKey(before.Substring(0,position)).Length;
        string oldKey=ContentKey(before),newKey=ContentKey(after);
        int mapped=MapKeyPosition(oldKey,newKey,keyPosition);
        return RawBoundary(after,mapped);
    }

    static int MapKeyPosition(string before,string after,int position) {
        int endpoint;
        string aligned=after;
        if(AlignedPrefix(before,after,out endpoint)) aligned=after.Substring(0,endpoint);
        int prefix=CommonPrefix(before,aligned);
        if(position<=prefix) return position;
        int suffix=CommonSuffix(before,aligned,prefix);
        int oldEnd=before.Length-suffix,newEnd=aligned.Length-suffix;
        int mapped=position>=oldEnd?newEnd+(position-oldEnd):Math.Min(newEnd,prefix+(position-prefix));
        mapped=Math.Max(0,Math.Min(after.Length,mapped));
        if(mapped>0 && mapped<after.Length && char.IsHighSurrogate(after[mapped-1]) && char.IsLowSurrogate(after[mapped])) mapped++;
        return mapped;
    }

    // Content alignment ignores OCR punctuation variations while offsets stay
    // in the original text sent to TTS. Include adjacent punctuation at an
    // emitted boundary so a changed/missing period cannot replay the prefix.
    static int RawBoundary(string text,int keyLength) {
        if(keyLength<=0) return 0;
        int count=0,at=0;
        for(;at<text.Length;at++) if(IsContent(text,at) && ++count==keyLength) {at++;break;}
        while(at<text.Length && !IsContent(text,at)) at++;
        if(at>0 && at<text.Length && char.IsHighSurrogate(text[at-1]) && char.IsLowSurrogate(text[at])) at++;
        return at;
    }

    static int RawStart(string text,int keyIndex) {
        int count=0;
        for(int at=0;at<text.Length;at++) if(IsContent(text,at)) {
            if(count==keyIndex) return at;
            count++;
        }
        return text.Length;
    }

    static bool IsContent(string text,int at) {
        char c=text[at];
        return char.IsLetterOrDigit(c) || char.IsSurrogate(c) || NumericPunctuation(text,at) ||
            (c==' ' && at>0 && at+1<text.Length && IsAsciiWord(text[at-1]) && IsAsciiWord(text[at+1]));
    }

    static bool NumericPunctuation(string text,int at) {
        char c=text[at];
        bool left=at>0 && char.IsDigit(text[at-1]),right=at+1<text.Length && char.IsDigit(text[at+1]);
        if(".,，:：/".IndexOf(c)>=0) return left && right;
        if(c=='%' || c=='％') return left;
        return (c=='-' || c=='+' || c=='−') && right;
    }

    static int CommonPrefix(string a,string b) {
        int n=0,limit=Math.Min(a.Length,b.Length);
        while(n<limit && a[n]==b[n]) n++;
        if(n>0 && n<a.Length && char.IsHighSurrogate(a[n-1]) && char.IsLowSurrogate(a[n])) n--;
        return n;
    }
    static int CommonSuffix(string a,string b,int prefix) {
        int count=0;
        while(count<a.Length-prefix && count<b.Length-prefix && a[a.Length-count-1]==b[b.Length-count-1]) count++;
        if(count>0 && a.Length-count>0 && char.IsLowSurrogate(a[a.Length-count]) && char.IsHighSurrogate(a[a.Length-count-1])) count--;
        return count;
    }

    static string ContentKey(string text) {
        var value=new StringBuilder(text.Length);
        for(int i=0;i<text.Length;i++) {
            if(IsContent(text,i)) value.Append(text[i]);
        }
        return value.ToString();
    }

    static bool HasSpeech(string text) {
        for(int i=0;i<text.Length;i++) {
            UnicodeCategory category=CharUnicodeInfo.GetUnicodeCategory(text,i);
            if(char.IsLetter(text,i) || category==UnicodeCategory.DecimalDigitNumber ||
                category==UnicodeCategory.LetterNumber || category==UnicodeCategory.OtherNumber) return true;
            if(char.IsHighSurrogate(text[i]) && i+1<text.Length && char.IsLowSurrogate(text[i+1])) i++;
        }
        return false;
    }

    static string Normalize(string text) {
        if(string.IsNullOrEmpty(text)) return "";
        if(text.Length>MaximumTextLength) throw new InvalidOperationException("自动识别区域文字过多，请缩小到字幕或对话区域后重试。");
        var result=new StringBuilder(text.Length);bool whitespace=false;
        for(int i=0;i<text.Length;i++) {
            char c=text[i];
            if(c=='\0' || c=='\u200b' || c=='\u200c' || c=='\u200d' || c=='\ufeff') continue;
            if(char.IsWhiteSpace(c)) {whitespace=result.Length>0;continue;}
            if(char.IsHighSurrogate(c) && (i+1>=text.Length || !char.IsLowSurrogate(text[i+1]))) continue;
            if(char.IsLowSurrogate(c) && (i==0 || !char.IsHighSurrogate(text[i-1]))) continue;
            if(whitespace && result.Length>0 && IsAsciiWord(result[result.Length-1]) && IsAsciiWord(c)) result.Append(' ');
            result.Append(c);whitespace=false;
        }
        return result.ToString();
    }
}
}
