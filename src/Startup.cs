using System.Security.Principal;

namespace ContinuousReader {
internal static class Startup {
    internal const string MutexName="Local\\ContinuousReaderV1";
    internal const string ShowSignalName="Local\\ContinuousReaderShowV11";
    internal static bool IsElevated {
        get {using(var identity=WindowsIdentity.GetCurrent()) return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}
    }
}
}
