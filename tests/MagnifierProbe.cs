using System;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class MagnifierProbe {
    [DllImport("Magnification.dll",SetLastError=true)] static extern bool MagInitialize();
    [DllImport("Magnification.dll",SetLastError=true)] static extern bool MagUninitialize();
    [DllImport("Magnification.dll",SetLastError=true)] static extern bool MagGetFullscreenTransform(out float level,out int x,out int y);
    [STAThread] static int Main(string[] args) {
        if(!MagInitialize()) { Console.WriteLine("INIT ERROR "+Marshal.GetLastWin32Error()); return 1; }
        try {
            float level; int x,y;
            if(!MagGetFullscreenTransform(out level,out x,out y)) { Console.WriteLine("GET ERROR "+Marshal.GetLastWin32Error()); return 2; }
            Console.WriteLine("STATE "+level.ToString(CultureInfo.InvariantCulture)+" "+x+" "+y+" bit="+(IntPtr.Size*8));
            return 0;
        } finally { MagUninitialize(); }
    }
}
