using System.Text.RegularExpressions;
using OriHosts.Discovery;
using OriHosts.Lifecycle;
using OriHosts.Platform;
using OriHosts.Tools;

namespace OriHosts.Housekeeping;

public sealed record BuildServer(string Kind, int Pid, long MemoryMb);

/// <summary>The MSBuild nodes and compiler and Razor servers that stay behind after a build.</summary>
public static partial class BuildServers
{
    public const string MsBuildNode = "MSBuild node";

    // The .NET SDK's nodes only (dotnet MSBuild.dll ... nodemode): Visual Studio's MSBuild.exe nodes belong to its own
    // builds, which this tool cannot see running.
    [GeneratedRegex(@"MSBuild\.dll.*nodeMode", RegexOptions.IgnoreCase)]
    private static partial Regex MsBuildNodeCommand();

    [GeneratedRegex(@"rzc\.dll|Razor.*server", RegexOptions.IgnoreCase)]
    private static partial Regex RazorCommand();

    [GeneratedRegex(@"\s(build|publish|test|pack|msbuild)(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BuildCommand();

    public static IReadOnlyList<BuildServer> Find(IReadOnlyDictionary<int, ProcessInfo> processes)
    {
        var servers = new List<BuildServer>();
        foreach (ProcessInfo process in processes.Values) {
            string command = process.RawCommandLine ?? "";
            string? kind = process.Name.StartsWith("VBCSCompiler", StringComparison.OrdinalIgnoreCase) ||
                command.Contains("VBCSCompiler.dll", StringComparison.OrdinalIgnoreCase) ? "compiler server" :
                MsBuildNodeCommand().IsMatch(command) ? MsBuildNode :
                RazorCommand().IsMatch(command) ? "Razor server" :
                null;
            if (kind is not null) {
                servers.Add(new BuildServer(kind, process.Pid, (long)Math.Round(process.WorkingSetBytes / 1048576.0)));
            }
        }

        return servers;
    }

    /// <summary>The pids of builds in progress: shutting the servers down would break them.</summary>
    public static IReadOnlyList<int> BuildsRunning(IReadOnlyDictionary<int, ProcessInfo> processes) =>
        [.. processes.Values
            .Where(p => DotNetAppIdentifier.IsDotnetMuxer(p) && BuildCommand().IsMatch(p.RawCommandLine ?? ""))
            .Select(p => p.Pid)];

    /// <summary>Asks the servers to shut down, then ends any MSBuild node that stayed.</summary>
    public static void Shutdown(ICommandRunner runner, IProcessInspector processes, IProcessKiller killer)
    {
        runner.Run(DotnetLocator.Find(), ["build-server", "shutdown"], timeout: TimeSpan.FromMinutes(1));
        foreach (BuildServer? node in Find(processes.Snapshot()).Where(s => s.Kind == MsBuildNode)) {
            killer.KillTree(node.Pid, TimeSpan.FromSeconds(5));
        }
    }
}
