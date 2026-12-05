using System.Collections.Concurrent;
using System.Text;
using OriHosts.Io;
using OriHosts.Platform;

namespace OriHosts.Discovery;

/// <summary>Works out which .NET app a process runs, and what started it.</summary>
public sealed class DotNetAppIdentifier
{
    private readonly ConcurrentDictionary<string, bool> _hasRuntimeConfig = new(PathUtil.Comparer);
    private readonly Func<string, bool> _fileExists;

    public DotNetAppIdentifier(Func<string, bool>? fileExists = null) => _fileExists = fileExists ?? File.Exists;

    /// <summary>The options of dotnet itself, before the app or command, that take the next argument as their value.</summary>
    private static readonly HashSet<string> HostOptionsWithValue = new(
        [
            "--additionalprobingpath",
            "--additional-deps",
            "--depsfile",
            "--fx-version",
            "--roll-forward",
            "--roll-forward-on-no-candidate-fx",
            "--runtimeconfig",
        ],
        StringComparer.OrdinalIgnoreCase);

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
            // Only the dll dotnet itself was given: a dll named further on belongs to the command, such as the
            // hot reload agent dotnet watch hands to dotnet run with -e DOTNET_STARTUP_HOOKS=....
            string? dll = MuxerCommand(process);
            if (dll is null || !dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }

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

            if (LauncherKind(parent) is { } kind) {
                launcher = new Launcher(parent.Pid, kind);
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

    /// <summary>
    /// Launcher.DotnetWatch or Launcher.DotnetRun when a process is a dotnet watch (or the dotnet-watch.dll it starts)
    /// or a dotnet run; null for anything else, such as an app that was given 'run' as an argument of its own.
    /// </summary>
    public static string? LauncherKind(ProcessInfo process)
    {
        if (!IsDotnetMuxer(process) || MuxerCommand(process) is not { } command) {
            return null;
        }

        if (string.Equals(command, "watch", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(command), "dotnet-watch.dll", StringComparison.OrdinalIgnoreCase)) {
            return Launcher.DotnetWatch;
        }

        return string.Equals(command, "run", StringComparison.OrdinalIgnoreCase) ? Launcher.DotnetRun : null;
    }

    /// <summary>
    /// What a dotnet process was asked to do, as dotnet itself reads its command line: the first argument after the
    /// host's own options (with their values, such as --runtimeconfig x) and after exec. That is the dll of an app or
    /// an SDK command such as run, watch or build; the arguments of that command are not looked at. Null when there is
    /// none.
    /// </summary>
    private static string? MuxerCommand(ProcessInfo process)
    {
        List<string> arguments = Arguments(process);
        for (int i = 0; i < arguments.Count; i++) {
            string argument = arguments[i];
            if (argument.StartsWith('-')) {
                if (HostOptionsWithValue.Contains(argument)) {
                    i++;
                }
            }
            else if (!string.Equals(argument, "exec", StringComparison.OrdinalIgnoreCase)) {
                return argument;
            }
        }

        return null;
    }

    /// <summary>
    /// The arguments of a process, without its executable, split as Windows does: on white space outside double quotes,
    /// with the quotes taken away.
    /// </summary>
    private static List<string> Arguments(ProcessInfo process)
    {
        string line = (process.RawCommandLine ?? "").TrimStart();

        // The executable first: quoted, or as its path when that holds a space and was not quoted, or a single word.
        int start;
        if (line.StartsWith('"')) {
            int close = line.IndexOf('"', 1);
            start = close < 0 ? line.Length : close + 1;
        }
        else if (!string.IsNullOrEmpty(process.ExecutablePath) &&
            line.StartsWith(process.ExecutablePath, StringComparison.OrdinalIgnoreCase)) {
            start = process.ExecutablePath.Length;
        }
        else {
            int space = line.IndexOfAny([' ', '\t']);
            start = space < 0 ? line.Length : space;
        }

        var arguments = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool any = false;
        foreach (char c in line.AsSpan(start)) {
            if (c == '"') {
                quoted = !quoted;
                any = true;
            }
            else if (!quoted && char.IsWhiteSpace(c)) {
                if (any) {
                    arguments.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else {
                current.Append(c);
                any = true;
            }
        }

        if (any) {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
