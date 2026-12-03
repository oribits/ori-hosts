using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using OriHosts.Io;
using OriHosts.Platform;

namespace OriHosts.Discovery;

/// <summary>Works out which .NET app a process runs, and what started it.</summary>
public sealed partial class DotNetAppIdentifier
{
    private readonly ConcurrentDictionary<string, bool> _hasRuntimeConfig = new(PathUtil.Comparer);
    private readonly Func<string, bool> _fileExists;

    public DotNetAppIdentifier(Func<string, bool>? fileExists = null) => _fileExists = fileExists ?? File.Exists;

    [GeneratedRegex("""
        "([^"]+\.dll)"|(\S+\.dll)
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex DllArgument();

    [GeneratedRegex(@"dotnet-watch\.dll|\swatch(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex WatchCommand();

    [GeneratedRegex(@"\srun(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex RunCommand();

    public static bool IsDotnetMuxer(ProcessInfo process) =>
        string.Equals(Path.GetFileNameWithoutExtension(process.Name), "dotnet", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The app a process runs: the dll a dotnet process was given, or an executable with its runtimeconfig beside it.
    /// Null for anything else, and for the SDK's own tools (MSBuild, watch, the compiler server).
    /// </summary>
    public string? AppPath(ProcessInfo process)
    {
        string? exe = process.ExecutablePath;
        if (string.IsNullOrEmpty(exe)) {
            return null;
        }

        if (IsDotnetMuxer(process)) {
            Match match = DllArgument().Match(process.RawCommandLine ?? "");
            if (!match.Success) {
                return null;
            }

            string dll = match.Groups[1].Value + match.Groups[2].Value;
            return PathUtil.IsUnder(dll, Path.GetDirectoryName(exe)!) ? null : dll;
        }

        bool isApp = _hasRuntimeConfig.GetOrAdd(exe, path => _fileExists(Path.ChangeExtension(path, ".runtimeconfig.json")));
        return isApp ? exe : null;
    }

    /// <summary>
    /// The outermost dotnet run or dotnet watch above a process: stopping it stops the app and keeps watch from
    /// starting it again. When there is none, the name of the parent process.
    /// </summary>
    public static Launcher FindLauncher(ProcessInfo process, IReadOnlyDictionary<int, ProcessInfo> table)
    {
        Launcher? launcher = null;
        ProcessInfo current = process;
        for (int depth = 0; depth < 4; depth++) {
            // A parent that started after its child is a different process that reused the pid.
            if (!table.TryGetValue(current.ParentPid, out ProcessInfo? parent) ||
                !IsDotnetMuxer(parent) ||
                parent.Started > current.Started) {
                break;
            }

            string command = parent.RawCommandLine ?? "";
            if (WatchCommand().IsMatch(command)) {
                launcher = new Launcher(parent.Pid, Launcher.DotnetWatch);
            }
            else if (RunCommand().IsMatch(command)) {
                launcher = new Launcher(parent.Pid, Launcher.DotnetRun);
            }

            current = parent;
        }

        if (launcher is not null) {
            return launcher;
        }

        return table.TryGetValue(process.ParentPid, out ProcessInfo? direct) && !(direct.Started > process.Started) ?
            new Launcher(null, Path.GetFileNameWithoutExtension(direct.Name)) :
            new Launcher(null, "-");
    }

    /// <summary>True when a process is a dotnet run or dotnet watch.</summary>
    public static string? LauncherKind(ProcessInfo process)
    {
        if (!IsDotnetMuxer(process)) {
            return null;
        }

        string command = process.RawCommandLine ?? "";
        return WatchCommand().IsMatch(command) ? Launcher.DotnetWatch : RunCommand().IsMatch(command) ? Launcher.DotnetRun : null;
    }
}
