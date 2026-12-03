using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using OriHosts.Platform.Windows;

namespace OriHosts.Launch;

/// <summary>Starts a process that shares nothing with the caller: no console, no handles, and it outlives the terminal.</summary>
public interface IDetachedSpawner
{
    /// <summary>Returns the new process's pid.</summary>
    int Spawn(string file, IReadOnlyList<string> arguments, string workingDirectory, bool userEnvironment);
}

public static class DetachedSpawner
{
    public static IDetachedSpawner Create() =>
        OperatingSystem.IsWindows() ?
            new WindowsDetachedSpawner() :
            throw new PlatformNotSupportedException("orihosts can start hosts on Windows only for now; Linux and macOS are planned.");
}

/// <summary>Builds a Windows command line that the C runtime splits back into the same arguments.</summary>
public static class WindowsCommandLine
{
    public static string Build(string file, IEnumerable<string> arguments) =>
        string.Join(' ', new[] { file }.Concat(arguments).Select(Quote));

    public static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"')) {
            return argument;
        }

        var text = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in argument) {
            if (c == '\\') {
                backslashes++;
                continue;
            }

            // Backslashes count only before a quote: there they are doubled, and the quote itself escaped.
            text.Append('\\', c == '"' ? (backslashes * 2) + 1 : backslashes);
            backslashes = 0;
            text.Append(c);
        }

        text.Append('\\', backslashes * 2).Append('"');
        return text.ToString();
    }
}

[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsDetachedSpawner : IDetachedSpawner
{
    public int Spawn(string file, IReadOnlyList<string> arguments, string workingDirectory, bool userEnvironment)
    {
        // The signed-in user's environment, as a new terminal would get it: the same host whoever starts it.
        nint environment = 0;
        if (userEnvironment &&
            NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                NativeMethods.TokenQuery | NativeMethods.TokenDuplicate,
                out nint token)) {
            try {
                if (!NativeMethods.CreateEnvironmentBlock(out environment, token, false)) {
                    environment = 0;
                }
            }
            finally {
                NativeMethods.CloseHandle(token);
            }
        }

        try {
            // Its own hidden console, so a Ctrl+C sent there reaches the host and nobody else.
            uint flags = NativeMethods.CreateNoWindow | NativeMethods.CreateUnicodeEnvironment;
            string commandLine = WindowsCommandLine.Build(file, arguments);

            // Outside the caller's job first, so closing the terminal does not take the host with it.
            uint breakaway = flags | NativeMethods.CreateBreakawayFromJob;
            if (TryCreate(commandLine, workingDirectory, breakaway, environment, out int pid, out int error) ||
                (error == NativeMethods.ErrorAccessDenied &&
                    TryCreate(commandLine, workingDirectory, flags, environment, out pid, out error))) {
                return pid;
            }

            throw new Win32Exception(error, $"Could not start {file}: {new Win32Exception(error).Message}");
        }
        finally {
            if (environment != 0) {
                NativeMethods.DestroyEnvironmentBlock(environment);
            }
        }
    }

    private static bool TryCreate(string commandLine, string workingDirectory, uint flags, nint environment, out int pid, out int error)
    {
        var startup = new NativeMethods.StartupInfo { Size = (uint)sizeof(NativeMethods.StartupInfo) };
        var created = default(NativeMethods.ProcessInformation);
        char[] buffer = (commandLine + '\0').ToCharArray();   // CreateProcess may write to it
        bool ok;
        fixed (char* p = buffer) {
            ok = NativeMethods.CreateProcess(null, p, 0, 0, false, flags, environment, workingDirectory, &startup, &created);
        }

        error = ok ? 0 : Marshal.GetLastPInvokeError();
        pid = ok ? (int)created.ProcessId : 0;
        if (ok) {
            NativeMethods.CloseHandle(created.Thread);
            NativeMethods.CloseHandle(created.Process);
        }

        return ok;
    }
}
