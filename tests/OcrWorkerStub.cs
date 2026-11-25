using System;
using System.IO;
using System.Text;
using System.Threading;
// Fault injection only: compiled into an isolated test folder, never distributed.
internal static class OcrWorkerStub {
    static void Main() {
        string mode=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mode.txt"));
        var input=new BinaryReader(Console.OpenStandardInput());
        input.ReadInt32(); int size=input.ReadInt32(); input.ReadBytes(size);
        if(mode=="hang") {Thread.Sleep(Timeout.Infinite); return;}
        if(mode=="crash") return;
        var output=new BinaryWriter(Console.OpenStandardOutput());
        output.Write(0);
        output.Write(mode=="oversize"?int.MaxValue:10);
        if(mode=="truncated") output.Write(new byte[]{1,2});
        output.Flush();
    }
}
