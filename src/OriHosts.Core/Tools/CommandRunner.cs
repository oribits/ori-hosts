using System.ComponentModel;
using System.Diagnostics;

namespace OriHosts.Tools;

public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    public IReadOnlyList<string> Lines =>
        Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Runs the tools this one builds on: dotnet, git.</summary>
public interface ICommandRunner
{
    /// <summary>
    /// Runs a command to its end. Exit code -1 means it could not be started or did not finish in time. Cancelled, it
    /// ends the command and everything it started, and throws <see cref="OperationCanceledException"/>.
    /// </summary>
    CommandResult Run(
        string file,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default);

    /// <summary>
    /// Runs a command with this console as its own, so a person sees it work (a build). Returns its exit code; -1 when it
    /// could not start. Cancelled, it ends the command as <see cref="Run"/> does.
    /// </summary>
    int RunAttached(string file, IEnumerable<string> arguments, string? workingDirectory = null, CancellationToken cancellation = default);
}

public sealed class CommandRunner : ICommandRunner
{
    public int RunAttached(
        string file,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellation = default)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = workingDirectory ?? "" };
        foreach (string argument in arguments) {
            info.ArgumentList.Add(argument);
        }

        try {
            using var process = Process.Start(info);
            if (process is null) {
                return -1;
            }

            using (cancellation.Register(() => End(process))) {
                process.WaitForExit();
            }

            cancellation.ThrowIfCancellationRequested();
            return process.ExitCode;
        }
        catch (Win32Exception) {
            return -1;
        }
    }

    public CommandResult Run(
        string file,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default)
    {
        var info = new ProcessStartInfo(file) {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? "",
        };
        foreach (string argument in arguments) {
            info.ArgumentList.Add(argument);
        }

        try {
            using var process = Process.Start(info);
            if (process is null) {
                return new CommandResult(-1, "", $"{file} did not start.");
            }

            Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            bool finished;
            using (cancellation.Register(() => End(process))) {
                finished = process.WaitForExit(timeout ?? TimeSpan.FromMinutes(2));
            }

            cancellation.ThrowIfCancellationRequested();
            if (!finished) {
                End(process);
                return new CommandResult(-1, "", $"{file} did not finish in time.");
            }

            process.WaitForExit();
            return new CommandResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Win32Exception e) {
            return new CommandResult(-1, "", $"{file} could not be started: {e.Message}");
        }
    }

    /// <summary>
    /// Ends a command and everything it started; one that has ended already is left as it is. Runs in a cancellation
    /// callback too, so it never throws: what cannot be ended (a process of the tree that refuses, or is ending) is left.
    /// </summary>
    private static void End(Process process)
    {
        try {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) {
            // It ended by itself in the meantime, or it is ending; or a process under it could not be ended.
        }
    }
}
