using System.CommandLine;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Groups;
using OriHosts.Io;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Platform;
using OriHosts.State;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The wait command: until hosts that are already started answer, or their build fails, or time runs out.</summary>
public static class WaitCommands
{
    // How long a run whose supervisor was just started may take to show up as a host, before it counts as not running.
    private static readonly TimeSpan Arriving = TimeSpan.FromSeconds(10);

    public static void AddTo(RootCommand root, CliContext context)
    {
        var targets = new Argument<string[]>("targets") {
            Description = "Hosts or groups from this repository's orihosts.json (default: every host of it that is started), " +
                "or one host by any name.",
            Arity = ArgumentArity.ZeroOrMore,
            HelpName = "host|group",
        };
        targets.CompletionSources.Add(_ => context.NamesForCompletion());
        var timeout = new Option<int?>("--timeout") {
            Description = "Seconds to wait for each host (default: start.timeoutSec in the config).",
        };
        timeout.Within(0, OptionLimits.MaxSeconds, "a number of seconds");
        Option<bool> healthy = LifecycleCommands.HealthyOption();
        var json = new Option<bool>("--json") { Description = "Write JSON for another program to read." };
        var command = new Command(
            "wait",
            "Wait until hosts that are already started answer: for a start with --no-wait, or after a change under watch.")
        {
            targets, timeout, healthy, json,
        };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(json);
            return context.RunAsync(async () => {
                int limit = parse.GetValue(timeout) ?? context.Workspace.Config.Start.TimeoutSec;
                var options = new WaitOptions(TimeSpan.FromSeconds(limit), parse.GetValue(healthy));
                string[] wanted = parse.GetValue(targets) ?? [];
                foreach ((string name, Func<Task<IReadOnlyList<RunningHost>>> find) in Targets(context, wanted, cancellation)) {
                    IReadOnlyList<RunningHost> hosts = await find();
                    if (hosts.Count == 0) {
                        string message = $"{name} is not running: nothing to wait for. 'orihosts start {name}' starts it.";
                        context.Error(message);
                        context.Record(new HostActionJson(name, ActionNames.Wait, ActionOutcomes.NotRunning, Message: message));
                        continue;
                    }

                    foreach (RunningHost host in hosts) {
                        await WaitForAsync(context, host, options, limit, cancellation);
                    }
                }

                return LifecycleCommands.Report(context);
            });
        });
        root.Subcommands.Add(command);
    }

    /// <summary>
    /// What the words mean, in order, each with how to find its running hosts. Inside a repository with an
    /// orihosts.json: its hosts and groups, and no words means every host of it that is started. Otherwise one host by
    /// any name.
    /// </summary>
    private static IEnumerable<(string Name, Func<Task<IReadOnlyList<RunningHost>>> Find)> Targets(
        CliContext context,
        string[] wanted,
        CancellationToken cancellation)
    {
        HostWorkspace workspace = context.Workspace;
        RepoView? repo = workspace.CurrentRepo;
        bool repoWords = repo?.Config is { } config && (wanted.Length != 1 || GroupPlanner.Knows(config, wanted[0]));
        if (wanted.Length == 1 && !repoWords) {
            string name = wanted[0];
            return [(name, () => FindAsync(context, h => workspace.SelectOneRunning(h, name), name, cancellation))];
        }

        if (repo is null || (wanted.Length > 1 && !repoWords)) {
            throw repo switch {
                null => new CliException(
                    $"No {RepoConfig.FileName} at or above this folder, so there is no set of hosts to wait for. Name one host.",
                    ExitCodes.Usage),
                _ => new CliException($"Several names, and not all are hosts or groups in {repo.File}.", ExitCodes.Usage),
            };
        }

        if (repo.Config is null) {
            throw new ConfigException(string.Join(" ", repo.Problems));
        }

        IReadOnlyList<CatalogEntry> hosts = workspace.HostsOf(repo);
        var entries = GroupPlanner.Named(repo.Config, wanted)
            .Select(key => hosts.FirstOrDefault(e => e.Settings!.Key == key) ??
                throw new ConfigException($"{repo.File}: host '{key}' has no project."))
            .ToList();
        if (wanted.Length > 0) {
            return entries.Select(e => (e.Name, Find(e)));
        }

        // No words: the hosts of this file that are started. None started at all is said for each.
        IReadOnlyList<RunningHost> running = workspace.Discovery.Discover(workspace.TakeSnapshot());
        var started = entries.Where(e => running.Any(h => IsOf(h, e)) || IsArriving(workspace, e.Name)).ToList();
        foreach (CatalogEntry left in entries.Except(started).Where(_ => started.Count > 0)) {
            context.Progress.MarkupLineInterpolated($"[grey]{left.Settings!.Key} is not started; not waiting for it.[/]");
        }

        return (started.Count > 0 ? started : entries).Select(e => (e.Name, Find(e)));

        Func<Task<IReadOnlyList<RunningHost>>> Find(CatalogEntry entry) =>
            () => FindAsync(context, all => [.. all.Where(h => IsOf(h, entry))], entry.Name, cancellation);
    }

    /// <summary>Whether a running host is this project of a repository file, wherever it was started from.</summary>
    private static bool IsOf(RunningHost host, CatalogEntry entry) =>
        host.Kind is HostKind.Dev or HostKind.Worktree or HostKind.Protected &&
        host.Entry is not null &&
        PathUtil.SamePath(host.Entry.ProjectFile, entry.ProjectFile);

    /// <summary>
    /// The running hosts the selector picks. A run whose supervisor was just started (start --no-wait a moment ago)
    /// has its record or its plan file before it is a host: then it is looked for again for a few seconds.
    /// </summary>
    private static async Task<IReadOnlyList<RunningHost>> FindAsync(
        CliContext context,
        Func<IReadOnlyList<RunningHost>, IReadOnlyList<RunningHost>> select,
        string name,
        CancellationToken cancellation)
    {
        HostWorkspace workspace = context.Workspace;
        DateTime until = DateTime.UtcNow + Arriving;
        while (true) {
            IReadOnlyList<RunningHost> found =
                select(await workspace.RunningAsync(health: false, cancellation: cancellation));
            var names = found.Select(h => h.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count > 1) {
                throw new CliException(
                    $"'{name}' matches several hosts: {string.Join(", ", names)}. Be more specific.",
                    ExitCodes.Usage);
            }

            if (found.Count > 0 || DateTime.UtcNow > until || !IsArriving(workspace, name)) {
                return found;
            }

            await Task.Delay(300, cancellation);
        }
    }

    /// <summary>
    /// True when a run the name means is on its way and not a host yet: its plan file waits for its supervisor, or its
    /// record says it goes on (<see cref="RunLiveness"/>). The name is read as for a running host, as stop and logs read
    /// it: a short name of this repository's file, the whole name, its start or a part of it; and a run goes by the name
    /// it was started under and by the catalog's name for its project.
    /// </summary>
    private static bool IsArriving(HostWorkspace workspace, string name)
    {
        IReadOnlyDictionary<int, ProcessInfo> processes = workspace.Processes.Snapshot();
        IEnumerable<(string Name, string? Project)> runs = workspace.States.All()
            .Where(s => RunLiveness.Runs(s, workspace.Killer.IsRunning, processes))
            .Select(s => (s.Name, s.Project))
            .Concat(LaunchPlanFile.Waiting(workspace.Paths.StateDir).Select(p => (p.Name, p.Project)));
        IEnumerable<string> names = runs.SelectMany(run => workspace.Entries
            .Where(e => run.Project is not null && PathUtil.SamePath(e.ProjectFile, run.Project))
            .Select(e => e.Name)
            .Prepend(run.Name));
        return workspace.SelectNames(names, name).Count > 0;
    }

    /// <summary>Waits for one running host and keeps the result: ready, unhealthy, build-failed, timed-out or failed.</summary>
    private static async Task WaitForAsync(
        CliContext context,
        RunningHost host,
        WaitOptions options,
        int limit,
        CancellationToken cancellation)
    {
        HostWorkspace workspace = context.Workspace;
        RunState? record = host.Run;
        CatalogEntry? entry = host.Entry;
        string? profileName = host.Profile ?? record?.Profile;
        LaunchProfile? profile = profileName is null ?
            null :
            entry?.Profiles.FirstOrDefault(p => string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase));
        bool expectsPort = entry?.Settings?.ProcessHealth != true && (host.Ports.Count > 0 || profile?.Urls.Count > 0);
        var target = new WaitTarget(
            host.Name,
            entry?.ProjectDir ?? Path.GetDirectoryName(host.App) ?? host.App,
            entry?.ProjectFile,
            Since: null,
            host.SupervisorPid,
            expectsPort);
        string captured = new LogLocator(workspace.Paths.LogDir).Captured(host.Name, record).Log;
        string? log = record is not null || File.Exists(captured) ? captured : null;

        IAnsiConsole console = context.Progress;
        console.MarkupInterpolated($"Waiting for {host.Name} (pid {host.Pid})");
        StartupResult result = await context.Lifecycle.WaitAsync(
            target,
            options,
            (phase, changed) => console.Markup(changed ? $"  [grey]{phase}…[/]" : "[grey].[/]"),
            cancellation);
        console.WriteLine();
        LifecycleCommands.Settle(context, host.Name, ActionNames.Wait, log, profileName, result, limit);
    }
}
