using System.CommandLine;
using System.Globalization;
using System.Reflection;
using OriHosts.Config;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Security;
using Spectre.Console;

namespace OriHosts.Cli;

public static class ExitCodes
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Refused = 3;
    public const int StillStarting = 4;

    /// <summary>What each exit code means, in one sentence: the table the guide 'orihosts agent' prints.</summary>
    public static IReadOnlyList<(int Code, string Meaning)> Meanings { get; } = [
        (Ok, "Done. Also when there was nothing to do, such as stopping a host that is not running."),
        (Failed, "Failed: did not start or stop, a build failed, a name matched nothing, doctor found a problem."),
        (Usage, "Usage or config error: a command line that does not parse, a name that fits several hosts."),
        (Refused, "Refused: a protected host, a port already taken, a guard said no, a file or section kept."),
        (StillStarting, "Still starting when the wait ended. The host keeps going."),
    ];
}

/// <summary>The bounds of the numbers options take, so that a mistyped one is a usage error and not a crash.</summary>
internal static class OptionLimits
{
    /// <summary>The most seconds a wait or a follow takes: a day.</summary>
    public const int MaxSeconds = 86_400;

    /// <summary>The most lines a log is read back for.</summary>
    public const int MaxLines = 1_000_000;

    /// <summary>
    /// Makes a number given outside <paramref name="min"/> to <paramref name="max"/> a usage error (exit code 2), said
    /// before the command runs, as a command line that does not parse is. A value that is no number at all is left to
    /// the parser, which says so itself.
    /// </summary>
    public static void Within(this Option option, int min, int max, string what)
    {
        option.Validators.Add(result => {
            if (result.Tokens.LastOrDefault()?.Value is { } typed &&
                long.TryParse(typed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) &&
                (value < min || value > max)) {
                result.AddError($"{option.Name} wants {what} from {min} to {max}, not {typed}.");
            }
        });
    }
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
    private readonly IDetachedSpawner? _spawner;
    private HostWorkspace? _workspace;
    private HostLifecycle? _lifecycle;

    public CliContext(
        Func<HostWorkspace> factory,
        IAnsiConsole console,
        TextWriter output,
        IAnsiConsole? errors = null,
        IDetachedSpawner? spawner = null)
    {
        _factory = factory;
        _spawner = spawner;
        Console = console;
        Output = output;
        Errors = errors ?? console;
    }

    public HostWorkspace Workspace => _workspace ??= _factory();

    /// <summary>A workspace of its own for one piece of long-lived work (a dashboard request): the caller disposes it.</summary>
    public HostWorkspace NewWorkspace() => _factory();

    /// <summary>Starts and stops hosts; a test passes a spawner of its own, so nothing really starts.</summary>
    public HostLifecycle Lifecycle => _lifecycle ??= new HostLifecycle(Workspace, _spawner ?? DetachedSpawner.Create(), Self());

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

    /// <summary>The command writes one JSON document to <see cref="Output"/> and nothing else there.</summary>
    public bool JsonMode { get; set; }

    /// <summary>
    /// Where to say what is happening ("Starting shop..."): the normal console, or the error stream in JSON mode so
    /// that the standard output holds the document alone.
    /// </summary>
    public IAnsiConsole Progress => JsonMode ? Errors : Console;

    /// <summary>
    /// What kind of failure <see cref="RunAsync"/> last turned into an exit code: not-found, usage, config, refused,
    /// failed or interrupted; null when none.
    /// </summary>
    public string? LastFailureKind { get; private set; }

    /// <summary>
    /// What an action command has done so far, host by host, for its JSON document; a failure that ends the command
    /// early reports these too.
    /// </summary>
    public List<HostActionJson> Results { get; } = [];

    private int _documentWritten;

    /// <summary>Keeps a result for the command's report, and gives it back.</summary>
    public HostActionJson Record(HostActionJson result)
    {
        lock (Results) {
            Results.Add(result);
        }

        return result;
    }

    /// <summary>
    /// In JSON mode, writes the action document to <see cref="Output"/>: the results so far, and the failure that ended
    /// the command, if one did. Only the first call writes, so the standard output never holds two documents, even when
    /// a command interrupted with Ctrl+C is still at work as the process ends (<see cref="Interrupted"/>).
    /// </summary>
    public void WriteDocument(int exitCode, ActionErrorJson? error = null)
    {
        if (!JsonMode || Interlocked.Exchange(ref _documentWritten, 1) == 1) {
            return;
        }

        HostActionJson[] results;
        lock (Results) {
            results = [.. Results];
        }

        JsonOutput.Write(Output, new ActionReportJson(exitCode, results, error));
    }

    /// <summary>
    /// Ends a command that Ctrl+C interrupted and that did not end by itself in the time it had: says so, as an
    /// interruption it noticed itself would be said, and gives the exit code.
    /// </summary>
    public int Interrupted() => Fail(InterruptedMessage, ExitCodes.Failed, "interrupted");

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

    private const string InterruptedMessage = "Interrupted. Hosts that were started keep running; 'orihosts list' shows them.";

    /// <summary>Runs a command body, turning the failures a person can act on into a message and an exit code.</summary>
    public async Task<int> RunAsync(Func<Task<int>> body)
    {
        LastFailureKind = null;
        Interlocked.Increment(ref _running);
        try {
            return await body();
        }
        catch (CliException e) {
            return Fail(e.Message, e.ExitCode, KindOf(e.ExitCode));
        }
        catch (HostNotFoundException e) {
            return Fail(e.Message, ExitCodes.Failed, "not-found");
        }
        catch (UsageException e) {
            return Fail(e.Message, ExitCodes.Usage, "usage");
        }
        catch (HostRefusedException e) {
            return Fail(e.Message, ExitCodes.Refused, "refused");
        }
        catch (ConfigException e) {
            return Fail(e.Message, ExitCodes.Usage, "config");
        }
        catch (PlatformNotSupportedException e) {
            return Fail(e.Message, ExitCodes.Failed, "failed");
        }
        catch (OperationCanceledException) {
            // Ctrl+C while waiting. Nothing is undone: a host that was starting keeps starting.
            return Fail(InterruptedMessage, ExitCodes.Failed, "interrupted");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            // A file that is locked, missing or not ours, or a program that would not start: say so, without a stack trace.
            return Fail(e.Message, ExitCodes.Failed, "failed");
        }
        finally {
            Interlocked.Decrement(ref _running);
        }
    }

    /// <summary>
    /// True while a command body is at work: once the command line's invocation has returned, only when
    /// System.CommandLine stopped waiting for it (Ctrl+C, and it did not end in the time it had).
    /// </summary>
    public bool StillRunning => Volatile.Read(ref _running) > 0;

    private int _running;

    /// <summary>
    /// Reports a failure a person can act on and gives its exit code. The kind (not-found, usage, config, refused,
    /// failed, interrupted) is kept for a command's JSON document, which says it too; an interruption is a warning,
    /// not an error.
    /// </summary>
    private int Fail(string message, int code, string kind)
    {
        LastFailureKind = kind;
        if (kind == "interrupted") {
            Warn(message);
        }
        else {
            Error(message);
        }

        WriteDocument(code, new ActionErrorJson(kind, Redactor.Redact(message).Value));
        return code;
    }

    /// <summary>The kind of failure a <see cref="CliException"/>'s exit code stands for.</summary>
    private static string KindOf(int exitCode) => exitCode switch {
        ExitCodes.Usage => "usage",
        ExitCodes.Refused => "refused",
        _ => "failed",
    };

    public void Dispose() => _workspace?.Dispose();
}
