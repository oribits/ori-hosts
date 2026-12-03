using System.CommandLine;
using System.Text;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The command line: builds the commands, routes the arguments, runs one.</summary>
public static class CliApp
{
    public static async Task<int> RunAsync(
        string[] args,
        Func<HostWorkspace>? factory = null,
        IAnsiConsole? console = null,
        TextWriter? output = null)
    {
        if (console is null) {
            Console.OutputEncoding = Encoding.UTF8;
            if (Console.IsOutputRedirected) {
                // Written to a file or another program: never break a path or a message to fit a screen that is not there.
                AnsiConsole.Profile.Width = 1000;
            }
        }

        using var context = new CliContext(
            factory ?? (() => HostWorkspace.Create()),
            console ?? AnsiConsole.Console,
            output ?? Console.Out);

        RootCommand root = Build(context);
        int routed = await context.RunAsync(() => Task.FromResult(Route(LegacyArgs.Normalize(args), root, context, out args)));
        return routed != ExitCodes.Ok ? routed : await root.Parse(args).InvokeAsync();
    }

    public static RootCommand Build(CliContext context)
    {
        var root = new RootCommand("Find, start, stop and inspect the .NET hosts running on this machine.");
        ReadCommands.AddTo(root, context);
        LifecycleCommands.AddTo(root, context);
        HousekeepingCommands.AddTo(root, context);
        SetupCommands.AddTo(root, context);
        RepoCommands.AddTo(root, context);
        DashboardCommands.AddTo(root, context);
        EfCommands.AddTo(root, context);

        // Every argument called "name" takes a host or project name: offer the known ones on Tab.
        foreach (Argument? argument in root.Subcommands.SelectMany(c => c.Arguments).Where(a => a.Name == "name")) {
            argument.CompletionSources.Add(_ => context.NamesForCompletion());
            argument.HelpName = "name";   // or help would list every name in place of the word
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
