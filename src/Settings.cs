using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace ContinuousReader {
[DataContract] internal sealed class OcrRegionSettings {
    [DataMember] public int X=0,Y=0,Width=0,Height=0;
    [DataMember] public string Layout=null;
    internal OcrRegionSettings Copy() {return (OcrRegionSettings)MemberwiseClone();}
}
[DataContract] internal sealed class Settings {
    [DataMember] public string ResourcePath="resources";
    [DataMember] public string ChineseVoice="Ting-Ting";
    [DataMember] public string EnglishVoice="Samantha";
    [DataMember] public float ChineseSpeed=2.0f;
    [DataMember] public float EnglishSpeed=1.0f;
    [DataMember] public int Volume=70;
    [DataMember] public bool AutoEnglish=true;
    [DataMember] public string OcrEngine="tiny";
    [DataMember] public string CopyShortcut="ctrl-insert";
    [DataMember] public OcrRegionSettings OcrRegion;
    internal static string NormalizeCopyShortcut(string value) {
        return string.Equals(value,"ctrl-c",StringComparison.OrdinalIgnoreCase)?"ctrl-c":"ctrl-insert";
    }
    internal static string NormalizeOcrEngine(string value) {
        return value=="tiny" || value=="small" ? value : "windows";
    }
    internal Settings Copy() { var copy=(Settings)MemberwiseClone(); copy.OcrRegion=OcrRegion==null?null:OcrRegion.Copy(); return copy; }
    internal static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"settings.json"); } }
    internal string ResolveResources() {return ResolveResources(AppDomain.CurrentDomain.BaseDirectory);}
    internal string ResolveResources(string baseDirectory) {
        if(string.IsNullOrWhiteSpace(ResourcePath) || Path.IsPathRooted(ResourcePath))
            throw new InvalidDataException("语音资源路径必须是软件目录内的相对路径。");
        string root=Path.GetFullPath(baseDirectory);
        if(!root.EndsWith(Path.DirectorySeparatorChar.ToString())) root+=Path.DirectorySeparatorChar;
        string resolved=Path.GetFullPath(Path.Combine(root,ResourcePath));
        if(!resolved.StartsWith(root,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("语音资源必须位于软件文件夹内部，请保留 resources 目录。");
        return resolved;
    }
    [OnDeserializing] void SetDefaults(StreamingContext context) {
        ResourcePath="resources"; ChineseVoice="Ting-Ting"; EnglishVoice="Samantha";
        ChineseSpeed=2.0f; EnglishSpeed=1.0f; Volume=70; AutoEnglish=true; OcrEngine="windows";
        OcrRegion=null; CopyShortcut="ctrl-insert";
    }
    internal static Settings Load() {
        Settings settings=new Settings();
        if(File.Exists(FilePath)) {
            using(FileStream file=File.OpenRead(FilePath)) settings=(Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(file);
            if(settings==null) throw new InvalidDataException("settings.json 格式无效。");
        }
        settings.ChineseSpeed=Math.Max(.5f,Math.Min(6f,settings.ChineseSpeed));
        settings.EnglishSpeed=Math.Max(.5f,Math.Min(6f,settings.EnglishSpeed));
        settings.Volume=Math.Max(0,Math.Min(100,settings.Volume));
        settings.OcrEngine=NormalizeOcrEngine(settings.OcrEngine);
        settings.CopyShortcut=NormalizeCopyShortcut(settings.CopyShortcut);
        if(string.IsNullOrWhiteSpace(settings.ChineseVoice)) settings.ChineseVoice="Ting-Ting";
        if(string.IsNullOrWhiteSpace(settings.EnglishVoice)) settings.EnglishVoice="Samantha";
        settings.ResolveResources();
        return settings;
    }
    internal void Save() {
        string temp=FilePath+".tmp";
        using(FileStream file=File.Create(temp)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(file,this);
        if(File.Exists(FilePath)) File.Replace(temp,FilePath,null); else File.Move(temp,FilePath);
    }
}
internal static class ReaderLog {
    static readonly object gate=new object();
    internal static void Write(string text) {
        try { lock(gate) {
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"reader.log");
            if(File.Exists(path) && new FileInfo(path).Length>512*1024) File.Copy(path,path+".previous",true);
            if(File.Exists(path) && new FileInfo(path).Length>512*1024) File.WriteAllText(path,"");
            File.AppendAllText(path,DateTimeOffset.Now.ToString("o")+" "+text+Environment.NewLine);
        } } catch { /* Logging must never block speech if the folder is read-only. */ }
    }
}
}
