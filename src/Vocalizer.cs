// SPDX-License-Identifier: GPL-2.0-only
// Vocalizer ABI and call ordering adapted from WorldVoice v5.2.1 VE driver.
// Upstream: https://github.com/tsengwoody/WorldVoice (Tseng Woody and contributors).
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
namespace ContinuousReader {
internal sealed class Vocalizer : IDisposable {
    [StructLayout(LayoutKind.Sequential)] internal struct Handle { public IntPtr Data; public uint Check; }
    [StructLayout(LayoutKind.Sequential)] struct Install {
        public ushort Version;
        public IntPtr Broker, IHeap, Heap, ICritSec, CSClass, IDataStream, IDataMapping, DataClass, ILog, Log;
    }
    [StructLayout(LayoutKind.Sequential)] struct Resources {
        public ushort Version, Count;
        public IntPtr Paths, HeapStart;
        public uint HeapBytes, HeapFlags;
        public IntPtr DatTable, LicenseToken;
        public int LicenseTokenLength, Licensor;
        public IntPtr SessionKey;
        public int SessionKeyLength;
        public IntPtr BinaryBroker, FileList;
        public uint Flags, Reserved;
    }
    [StructLayout(LayoutKind.Sequential)] struct InText { public int Format; public UIntPtr Length; public IntPtr Text; }
    [StructLayout(LayoutKind.Sequential)] struct Message { public uint Type; public int Value; public IntPtr Param; }
    [StructLayout(LayoutKind.Sequential)] struct Output { public uint Format; public UIntPtr PcmLength; public IntPtr Pcm; public UIntPtr MarkLength; public IntPtr Marks; }
    [StructLayout(LayoutKind.Sequential)] struct Device { public IntPtr User; public OutputCallback Callback; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint OutputCallback(Handle handle, IntPtr user, IntPtr message);
    [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr LoadLibrary(string name);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsInitialize(ref Install install, out Handle handle);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsOpen(Handle parent, IntPtr heap, IntPtr log, out Handle handle);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsSetParamList(Handle handle, IntPtr parameters, ushort count);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsSetOutDevice(Handle handle, ref Device device);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsProcessText2Speech(Handle handle, ref InText text);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsClose(Handle handle);
    [DllImport("ve.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint ve_ttsUnInitialize(Handle handle);
    [DllImport("nuan_platform.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint vplatform_GetInterfaces(ref Install install, ref Resources resources);
    [DllImport("nuan_platform.dll", CallingConvention=CallingConvention.Cdecl)] static extern uint vplatform_ReleaseInterfaces(ref Install install);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sonicCreateStream(int rate, int channels);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern void sonicDestroyStream(IntPtr stream);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern void sonicSetSpeed(IntPtr stream, float speed);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern int sonicWriteShortToStream(IntPtr stream, byte[] data, int samples);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern int sonicFlushStream(IntPtr stream);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern int sonicSamplesAvailable(IntPtr stream);
    [DllImport("sonic.dll", CallingConvention=CallingConvention.Cdecl)] static extern int sonicReadShortFromStream(IntPtr stream, byte[] output, int samples);
    readonly OutputCallback callback;
    Install install;
    Handle parent, voice;
    IntPtr paths, pathString, pcm;
    bool interfacesReady, initialized;
    readonly Dictionary<string, Handle> voices = new Dictionary<string, Handle>();
    MemoryStream audio;
    Func<bool> canceled;
    Exception callbackError;
    string currentVoice;
    internal Vocalizer(string resourcePath) {
        callback = OnOutput;
        try {
            string workspace = Path.Combine(resourcePath, "vocalizer");
            string libs = Path.Combine(workspace, "libs");
            foreach (string file in new [] { "msvcr110.dll", "ve.dll", "nuan_platform.dll" }) {
                string full = Path.Combine(libs, file);
                if (LoadLibrary(full) == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法加载语音库：" + full);
            }
            string sonic = Path.Combine(resourcePath, "sonic", "sonic.dll");
            if (LoadLibrary(sonic) == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法加载变速库：" + sonic);
            pathString = Marshal.StringToHGlobalUni(workspace);
            paths = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(paths, pathString);
            install.Version = 0x0520;
            Resources resources = new Resources { Version=0x0200, Count=1, Paths=paths };
            Check(vplatform_GetInterfaces(ref install, ref resources), "初始化语音资源"); interfacesReady = true;
            Check(ve_ttsInitialize(ref install, out parent), "初始化 Vocalizer"); initialized = true;
            pcm = Marshal.AllocHGlobal(16384);
            SelectVoice("Ting-Ting");
        } catch { Dispose(); throw; }
    }
    void SelectVoice(string name) {
        if (name == currentVoice) return;
        if (!voices.TryGetValue(name, out voice)) {
            Check(ve_ttsOpen(parent, install.Heap, install.Log, out voice), "打开声音 " + name);
            try {
            SetString(2, name);
            SetNumber(19, 0); SetNumber(20, 12); SetNumber(11, 1);
            SetNumber(13, 1); SetNumber(7, 1); SetNumber(12, 1); SetNumber(4, 22);
            Device device = new Device { Callback=callback };
            Check(ve_ttsSetOutDevice(voice, ref device), "设置音频输出");
            voices.Add(name, voice);
            } catch { ve_ttsClose(voice); currentVoice=null; throw; }
        }
        currentVoice=name;
    }
    static void Check(uint result, string operation) {
        if (result != 0) throw new InvalidOperationException(operation + "失败，错误码 0x" + result.ToString("X8"));
    }
    void SetNumber(uint id, int value) { SetParameter(id, BitConverter.GetBytes((ushort)value)); }
    void SetString(uint id, string value) {
        byte[] bytes=Encoding.UTF8.GetBytes(value + "\0");
        if(bytes.Length>128) throw new ArgumentException("声音名称过长。");
        SetParameter(id,bytes);
    }
    void SetParameter(uint id, byte[] value) {
        byte[] bytes = new byte[132]; Buffer.BlockCopy(BitConverter.GetBytes(id), 0, bytes, 0, 4); Buffer.BlockCopy(value, 0, bytes, 4, Math.Min(value.Length, 128));
        IntPtr parameter = Marshal.AllocHGlobal(bytes.Length);
        try { Marshal.Copy(bytes, 0, parameter, bytes.Length); Check(ve_ttsSetParamList(voice, parameter, 1), "设置语音参数 " + id); }
        finally { Marshal.FreeHGlobal(parameter); }
    }
    uint OnOutput(Handle handle, IntPtr user, IntPtr messagePointer) {
        try {
            if (canceled != null && canceled()) return 0x80000807;
            Message message = (Message)Marshal.PtrToStructure(messagePointer, typeof(Message));
            if (message.Type == 8) {
                Output output = (Output)Marshal.PtrToStructure(message.Param, typeof(Output));
                output.Pcm = pcm; output.PcmLength = (UIntPtr)16384; output.Marks=IntPtr.Zero; output.MarkLength=UIntPtr.Zero;
                Marshal.StructureToPtr(output, message.Param, false);
            } else if (message.Type == 16) {
                Output output = (Output)Marshal.PtrToStructure(message.Param, typeof(Output));
                int size = checked((int)output.PcmLength.ToUInt64());
                if (size > 16384) throw new InvalidDataException("语音引擎返回了无效音频长度。");
                if (size > 0) { byte[] bytes = new byte[size]; Marshal.Copy(output.Pcm, bytes, 0, size); audio.Write(bytes, 0, size); }
            }
            return 0;
        } catch (Exception e) { callbackError=e; return 0x80000807; }
    }
    internal byte[] Render(string text, string voiceName, float speed, int volume, Func<bool> isCanceled) {
        SelectVoice(voiceName);
        SetNumber(9, 100); SetNumber(8, volume); SetNumber(10, 100);
        canceled=isCanceled; callbackError=null;
        using (audio = new MemoryStream()) {
            IntPtr input = Marshal.StringToHGlobalUni(text);
            try {
                InText data = new InText { Text=input, Length=(UIntPtr)(text.Length * 2) };
                uint result=ve_ttsProcessText2Speech(voice, ref data);
                if (callbackError != null) throw new InvalidOperationException("语音回调失败", callbackError);
                if (isCanceled()) return new byte[0];
                Check(result, "合成语音");
                byte[] raw = audio.ToArray();
                // Successful synthesis of formatting-only text can legitimately be silent.
                // The caller distinguishes this from unpronounced letters/numbers and cancellation.
                if (raw.Length == 0) return raw;
                return ChangeSpeed(raw, speed);
            } finally { Marshal.FreeHGlobal(input); canceled=null; }
        }
    }
    static byte[] ChangeSpeed(byte[] raw, float speed) {
        if (Math.Abs(speed-1f) < .001f) return raw;
        IntPtr stream = sonicCreateStream(22050, 1);
        if (stream == IntPtr.Zero) throw new OutOfMemoryException("无法创建变速流。");
        try {
            sonicSetSpeed(stream, speed);
            if (sonicWriteShortToStream(stream, raw, raw.Length/2) == 0 || sonicFlushStream(stream) == 0) throw new InvalidOperationException("音频变速失败。");
            int count = sonicSamplesAvailable(stream);
            byte[] output = new byte[count*2];
            int read=sonicReadShortFromStream(stream, output, count);
            if (read != count) Array.Resize(ref output, read*2);
            return output;
        } finally { sonicDestroyStream(stream); }
    }
    public void Dispose() {
        foreach (Handle item in voices.Values) ve_ttsClose(item);
        voices.Clear();
        if (initialized) { ve_ttsUnInitialize(parent); initialized=false; }
        if (interfacesReady) { vplatform_ReleaseInterfaces(ref install); interfacesReady=false; }
        if (pcm != IntPtr.Zero) { Marshal.FreeHGlobal(pcm); pcm=IntPtr.Zero; }
        if (paths != IntPtr.Zero) { Marshal.FreeHGlobal(paths); paths=IntPtr.Zero; }
        if (pathString != IntPtr.Zero) { Marshal.FreeHGlobal(pathString); pathString=IntPtr.Zero; }
        GC.KeepAlive(callback);
    }
}
}
