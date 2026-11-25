using System;
using System.Runtime.CompilerServices;
using Windows.Data.Text;

namespace ContinuousReader {
// Uses Windows' existing Chinese word breaker; no model, Python or network.
internal static class SubtitleWordBoundary {
    [ThreadStatic] static WordsSegmenter words;
    [ThreadStatic] static bool unavailable;
    internal static int Find(string text,int desired) {
        if(string.IsNullOrEmpty(text) || desired<=0) return 0;
        desired=Math.Min(desired,text.Length);
        if(unavailable) return desired;
        try {return FindCore(text,desired);}
        catch(Exception) {unavailable=true;return desired;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int FindCore(string text,int desired) {
        if(words==null) words=new WordsSegmenter("zh-Hans");
        if(words.ResolvedLanguage=="und") return desired;
        foreach(WordSegment word in words.GetTokens(text)) {
            int start=(int)word.SourceTextSegment.StartPosition;
            int end=start+(int)word.SourceTextSegment.Length;
            if(start<desired && desired<end) return start;
        }
        return desired;
    }
}
}
