using System.CommandLine;
using System.Reflection;
using System.Text;
using OriHosts.Launch;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The command line: builds the commands, routes the arguments, runs one.</summary>
public static class CliApp
{
    /// <summary>
    /// How long a command has after Ctrl+C to end by itself, writing what it writes (a JSON document) before it goes:
    /// time for a stop that is under way to end the processes it is ending. A command that takes longer is left to the
    /// end of the process.
    /// </summary>
    private static readonly TimeSpan Interruption = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The exit codes System.CommandLine gives when a command did not end within that time: Ctrl+C, SIGTERM. Only with
    /// the command still at work (<see cref="CliContext.StillRunning"/>): a command may end with one of them itself.
    /// </summary>
    private static readonly int[] ForcedEnds = [130, 143];

    /// <summary>
    /// Runs the command line. A caller that passes <paramref name="console"/> gets warnings and errors there too, unless
    /// it passes <paramref name="errors"/> for them.
    /// </summary>
    public static async Task<int> RunAsync(
        string[] args,
        Func<HostWorkspace>? factory = null,
        IAnsiConsole? console = null,
        TextWriter? output = null,
        IDetachedSpawner? spawner = null,
        IAnsiConsole? errors = null)
    {
        if (console is null) {
            Console.OutputEncoding = Encoding.UTF8;
            if (Console.IsOutputRedirected) {
                // Written to a file or another program: never break a path or a message to fit a screen that is not there.
                AnsiConsole.Profile.Width = 1000;
            }
        }

        // In a real run warnings and errors go to the error stream.
        if (console is null) {
            errors = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
            if (Console.IsErrorRedirected) {
                errors.Profile.Width = 1000;
            }
        }

        using var context = new CliContext(
            factory ?? (() => HostWorkspace.Create()),
            console ?? AnsiConsole.Console,
            output ?? Console.Out,
            errors,
            spawner);

        RootCommand root = Build(context);
        int routed = await context.RunAsync(() => Task.FromResult(Route(args, root, context, out args)));
        if (routed != ExitCodes.Ok) {
            return routed;
        }

        // A command line that does not parse is a usage error (2), whatever the parser's own exit code is.
        // The supervisor outlives the Ctrl+C it sends its host, for as long as stop.graceSec says: the parser's limit on
        // a cancelled command must not end it first.
        ParseResult parsed = root.Parse(args);
        bool supervisor = args.Length > 0 && args[0] == Lifecycle.HostLifecycle.SupervisorCommandName;
        int code = await parsed.InvokeAsync(new InvocationConfiguration { ProcessTerminationTimeout = supervisor ? null : Interruption });
        if (parsed.Errors.Count > 0) {
            return ExitCodes.Usage;
        }

        if (!supervisor && ForcedEnds.Contains(code) && context.StillRunning) {
            // Ctrl+C, and the command did not end within the time it has: it goes with the process. A command in JSON
            // mode still leaves its one document, unless it wrote it already. A command that ended with 130 or 143 of
            // its own (a tool's exit code passed on) is no interruption.
            return context.Interrupted();
        }

        return code;
    }

    /// <summary>This tool's version as published, without the commit it was built from.</summary>
    internal static string Version() =>
        typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ??
        "0.0.0";

    public static RootCommand Build(CliContext context)
    {
        var root = new RootCommand("Find, start, stop and inspect the .NET hosts running on this machine.");
        ReadCommands.AddTo(root, context);
        LifecycleCommands.AddTo(root, context);
        LogsCommand.AddTo(root, context);
        WaitCommands.AddTo(root, context);
        HousekeepingCommands.AddTo(root, context);
        RepoCommands.AddTo(root, context);
        DashboardCommands.AddTo(root, context);
        EfCommands.AddTo(root, context);
        AgentCommands.AddTo(root, context);

        // Every argument called "name" takes a host or project name, and "targets" (up, down, build) hosts or groups.
        foreach (Argument? argument in root.Subcommands.SelectMany(c => c.Arguments).Where(a => a.Name is "name" or "targets")) {
            if (argument.Name == "name") {
                // Offer the known names on Tab; "targets" does that itself, with a help name of its own.
                argument.CompletionSources.Add(_ => context.NamesForCompletion());
                argument.HelpName = "name";   // or help would list every name in place of the word
            }

            // A mistyped option must not be taken for a host's name and answered with "no host matches".
            argument.Validators.Add(result => {
                if (result.Tokens.FirstOrDefault(t => t.Value.StartsWith("--", StringComparison.Ordinal)) is { } token) {
                    result.AddError($"Unrecognized option '{token.Value}'.");
                }
            });
        }

        var help = new Command("help", "Show the commands.");
        help.SetAction(_ => root.Parse(["--help"]).Invoke());
        root.Subcommands.Add(help);
        return root;
    }

    /// <summary>
    /// No arguments means list. A first word that is no command but is a host's name means info for that host.
    /// </summary>
    private static int Route(string[] args, RootCommand root, CliContext context, out string[] routed)
    {
        routed = args;
        if (args.Length == 0) {
            routed = ["list"];
            return ExitCodes.Ok;
        }

        string first = args[0];
        if (first.StartsWith('-') || root.Subcommands.Any(c => c.Name == first || c.Aliases.Contains(first))) {
            return ExitCodes.Ok;
        }

        HostWorkspace workspace = context.Workspace;
        bool isHost = workspace.KnownNames().Contains(first, StringComparer.OrdinalIgnoreCase) ||
            workspace.FindEntries(first).Count > 0 ||
            workspace.SelectRunning(workspace.Discovery.Discover(workspace.TakeSnapshot(), all: true), first).Count > 0;
        if (isHost) {
            routed = ["info", .. args];
        }

        return ExitCodes.Ok;
    }
}
