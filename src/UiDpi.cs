using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ContinuousReader {
internal static class UiDpi {
    [DllImport("user32")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr window);
    internal static string Describe(Form form) {
        try {
            return "dpi="+GetDpiForWindow(form.Handle)+" awareness="+GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(form.Handle))+" client="+form.ClientSize+" design="+form.AutoScaleDimensions;
        } catch(EntryPointNotFoundException) { return "dpi=legacy"; }
    }
}
}
