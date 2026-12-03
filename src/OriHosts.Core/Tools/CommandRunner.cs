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
    /// <summary>Runs a command to its end. Exit code -1 means it could not be started or did not finish in time.</summary>
    CommandResult Run(string file, IEnumerable<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null);

    /// <summary>
    /// Runs a command with this console as its own, so a person sees it work (a build). Returns its exit code; -1 when it
    /// could not start.
    /// </summary>
    int RunAttached(string file, IEnumerable<string> arguments, string? workingDirectory = null);
}

public sealed class CommandRunner : ICommandRunner
{
    public int RunAttached(string file, IEnumerable<string> arguments, string? workingDirectory = null)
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

            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception) {
            return -1;
        }
    }

    public CommandResult Run(string file, IEnumerable<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null)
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

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout ?? TimeSpan.FromMinutes(2))) {
                process.Kill(entireProcessTree: true);
                return new CommandResult(-1, "", $"{file} did not finish in time.");
            }

            process.WaitForExit();
            return new CommandResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Win32Exception e) {
            return new CommandResult(-1, "", $"{file} could not be started: {e.Message}");
        }
    }
}
