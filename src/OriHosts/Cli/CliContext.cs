using System.Reflection;
using OriHosts.Config;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using Spectre.Console;

namespace OriHosts.Cli;

public static class ExitCodes
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Refused = 3;
    public const int StillStarting = 4;
}

/// <summary>A command that stops with a message and an exit code, not a stack trace.</summary>
public sealed class CliException : Exception
{
    public CliException(string message, int exitCode = ExitCodes.Failed) : base(message) => ExitCode = exitCode;

    public int ExitCode { get; }
}

/// <summary>What every command shares: the workspace (made on first use) and where to write.</summary>
public sealed class CliContext : IDisposable
{
    private readonly Func<HostWorkspace> _factory;
    private HostWorkspace? _workspace;
    private HostLifecycle? _lifecycle;

    public CliContext(Func<HostWorkspace> factory, IAnsiConsole console, TextWriter output, IAnsiConsole? errors = null)
    {
        _factory = factory;
        Console = console;
        Output = output;
        Errors = errors ?? console;
    }

    public HostWorkspace Workspace => _workspace ??= _factory();

    /// <summary>A workspace of its own for one piece of long-lived work (a dashboard request): the caller disposes it.</summary>
    public HostWorkspace NewWorkspace() => _factory();

    public HostLifecycle Lifecycle => _lifecycle ??= new HostLifecycle(Workspace, DetachedSpawner.Create(), Self());

    /// <summary>How to run this tool again: its own executable, or dotnet with its dll when run as 'dotnet orihosts'.</summary>
    internal static SelfCommand Self()
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("This process has no path.");
        return string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) ?
            new SelfCommand(path, [Assembly.GetEntryAssembly()!.Location]) :
            new SelfCommand(path, []);
    }

    /// <summary>Tables, colours and messages for a person.</summary>
    public IAnsiConsole Console { get; }

    /// <summary>Plain output for another program: JSON.</summary>
    public TextWriter Output { get; }

    /// <summary>The names to offer on Tab; nothing rather than an error when the config cannot be read.</summary>
    public IEnumerable<string> NamesForCompletion()
    {
        try {
            return Workspace.NamesWithoutScanning();
        }
        catch (ConfigException) {
            return [];
        }
    }

    /// <summary>Warnings and errors: the error stream, so that --json output piped to another program stays JSON.</summary>
    public IAnsiConsole Errors { get; }

    public void Warn(string message) => Errors.MarkupLineInterpolated($"[yellow]warning:[/] {message}");

    public void Error(string message) => Errors.MarkupLineInterpolated($"[red]error:[/] {message}");

    /// <summary>Runs a command body, turning the failures a person can act on into a message and an exit code.</summary>
    public async Task<int> RunAsync(Func<Task<int>> body)
    {
        try {
            return await body();
        }
        catch (CliException e) {
            Error(e.Message);
            return e.ExitCode;
        }
        catch (HostNotFoundException e) {
            Error(e.Message);
            return ExitCodes.Failed;
        }
        catch (UsageException e) {
            Error(e.Message);
            return ExitCodes.Usage;
        }
        catch (HostRefusedException e) {
            Error(e.Message);
            return ExitCodes.Refused;
        }
        catch (ConfigException e) {
            Error(e.Message);
            return ExitCodes.Usage;
        }
        catch (PlatformNotSupportedException e) {
            Error(e.Message);
            return ExitCodes.Failed;
        }
        catch (OperationCanceledException) {
            // Ctrl+C while waiting. Nothing is undone: a host that was starting keeps starting.
            Warn("Interrupted. Hosts that were started keep running; 'orihosts list' shows them.");
            return ExitCodes.Failed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            // A file that is locked, missing or not ours, or a program that would not start: say so, without a stack trace.
            Error(e.Message);
            return ExitCodes.Failed;
        }
    }

    public void Dispose() => _workspace?.Dispose();
}
