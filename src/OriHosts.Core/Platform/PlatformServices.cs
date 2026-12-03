using OriHosts.Platform.Windows;

namespace OriHosts.Platform;

/// <summary>Picks the inspectors for the system the tool runs on.</summary>
public static class PlatformServices
{
    public static IProcessInspector ProcessInspector() =>
        OperatingSystem.IsWindows() ?
            new WindowsProcessInspector() :
            throw NotYet();

    public static IPortInspector PortInspector() =>
        OperatingSystem.IsWindows() ?
            new WindowsPortInspector() :
            throw NotYet();

    private static PlatformNotSupportedException NotYet() =>
        new("orihosts can inspect processes on Windows only for now; Linux and macOS are planned.");
}
