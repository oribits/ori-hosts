using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Housekeeping;
using OriHosts.Monitoring;
using OriHosts.Platform;
using OriHosts.State;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The commands that look after the machine: doctor, tidy, clean, watch, completion.</summary>
public static class HousekeepingCommands
{
    public const string CompleteCommandName = "__complete";

    private static readonly Option<bool> DryRun = new("--dry-run") { Description = "Say what would happen and change nothing." };

    public static void AddTo(RootCommand root, CliContext context)
    {
        root.Subcommands.Add(Doctor(context));
        root.Subcommands.Add(Tidy(context));
        root.Subcommands.Add(Clean(context));
        root.Subcommands.Add(Watch(context));
        root.Subcommands.Add(Completion(context));
        root.Subcommands.Add(Complete(root, context));
    }

    private static Command Doctor(CliContext context)
    {
        var json = new Option<bool>("--json") { Description = "Write JSON for another program to read." };
        var command = new Command("doctor", "Check the machine's hosts, ports and tooling.") { json };
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            IReadOnlyList<Finding> findings = DoctorRunner.Run(await context.Workspace.ExamineAsync(cancellation));
            if (parse.GetValue(json)) {
                context.Output.WriteLine(JsonSerializer.Serialize(findings, OutputJsonContext.Default.IReadOnlyListFinding));
            }
            else {
                foreach (IGrouping<Section, Finding> section in findings.GroupBy(f => f.Section)) {
                    context.Console.WriteLine();
                    context.Console.MarkupLine($"[bold]{section.Key}[/]");
                    foreach (Finding? finding in section) {
                        string mark = finding.Severity switch {
                            Severity.Ok => "[green]✔[/]",
                            Severity.Warning => "[yellow]⚠[/]",
                            _ => "[red]✖[/]",
                        };
                        context.Console.MarkupLine($"  {mark} {Markup.Escape(finding.Message)}");
                    }
                }

                context.Console.WriteLine();
            }

            return findings.Any(f => f.Severity == Severity.Problem) ? ExitCodes.Failed : ExitCodes.Ok;
        }));
        return command;
    }

    private static Command Tidy(CliContext context)
    {
        var force = new Option<bool>("--force") { Description = "Shut the build servers down even while a build runs." };
        var command = new Command("tidy", "Shut down build servers and remove records of hosts that are gone.") { force, DryRun };
        command.SetAction((parse, _) => context.RunAsync(() => {
            bool dryRun = parse.GetValue(DryRun);
            HostWorkspace workspace = context.Workspace;
            IReadOnlyDictionary<int, ProcessInfo> processes = workspace.Processes.Snapshot();
            int stale = workspace.States.All().Count(s => !RunLiveness.Runs(s, workspace.Killer.IsRunning, processes));
            if (stale > 0) {
                string verb = dryRun ? "Would remove" : "Removed";
                int removed = dryRun ? stale : context.Lifecycle.Prune();
                string records = Count(removed, "record", "records");
                context.Console.MarkupLineInterpolated($"{verb} {records} of hosts that are no longer running.");
            }

            return Task.FromResult(ShutDownBuildServers(context, parse.GetValue(force), dryRun));
        }));
        return command;
    }

    private static int ShutDownBuildServers(CliContext context, bool force, bool dryRun)
    {
        HostWorkspace workspace = context.Workspace;
        IReadOnlyDictionary<int, ProcessInfo> processes = workspace.Processes.Snapshot();
        IReadOnlyList<BuildServer> servers = BuildServers.Find(processes);
        if (servers.Count == 0) {
            context.Console.MarkupLine("No build server is running.");
            return ExitCodes.Ok;
        }

        IReadOnlyList<int> building = BuildServers.BuildsRunning(processes);
        if (building.Count > 0 && !force) {
            context.Warn(
                $"A build is running (pid {string.Join(", ", building)}); shutting the servers down would break it. " +
                "Add --force to do it anyway.");
            return ExitCodes.Refused;
        }

        long mb = servers.Sum(s => s.MemoryMb);
        string named = Count(servers.Count, "build server", "build servers");
        if (dryRun) {
            context.Console.MarkupLineInterpolated($"Would shut down {named}, about {mb} MB.");
            return ExitCodes.Ok;
        }

        BuildServers.Shutdown(workspace.Runner, workspace.Processes, workspace.Killer);
        context.Console.MarkupLineInterpolated($"[green]Shut down {named}, about {mb} MB.[/]");
        return ExitCodes.Ok;
    }

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    private static Command Clean(CliContext context)
    {
        var path = new Argument<string?>("path") {
            Description = "The folder to clean (default: the current one).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var shutdown = new Option<bool>("--shutdown-build-servers") {
            Description = "Shut the build servers down first: they can hold files in bin and obj.",
        };
        var force = new Option<bool>("--force") { Description = "Also clean protected folders." };
        var command = new Command(
            "clean",
            "Delete the bin and obj folders of the .NET projects under a folder.") { path, shutdown, force, DryRun };
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            bool dryRun = parse.GetValue(DryRun);
            HostWorkspace workspace = context.Workspace;
            IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(all: true, health: false, cancellation: cancellation);
            CleanPlan plan = BuildOutputCleaner.Plan(
                parse.GetValue(path) ?? Environment.CurrentDirectory,
                workspace.Config,
                hosts,
                parse.GetValue(force));
            if (parse.GetValue(shutdown)) {
                ShutDownBuildServers(context, force: false, dryRun);
            }

            context.Console.MarkupLineInterpolated($"[aqua]Cleaning bin and obj folders of .NET projects under {plan.Root}[/]");
            foreach (KeptFolder kept in plan.Kept) {
                context.Warn($"Kept {kept.Path}: {kept.HostName} (pid {kept.Pid}) runs from it.");
            }

            long freed = 0;
            int deleted = 0;
            int failed = 0;
            foreach (CleanTarget target in plan.Targets) {
                double mb = target.Bytes / 1048576.0;
                if (dryRun) {
                    context.Console.MarkupLineInterpolated($"[olive]Would delete {target.Path}  ({mb:N1} MB)[/]");
                }
                else if (BuildOutputCleaner.Delete(target) is { } error) {
                    context.Warn($"Failed to delete {target.Path}: {error}");
                    failed++;
                }
                else {
                    context.Console.MarkupLineInterpolated($"[olive]Deleted {target.Path}  ({mb:N1} MB)[/]");
                    freed += target.Bytes;
                    deleted++;
                }
            }

            double total = (dryRun ? plan.TotalBytes : freed) / 1048576.0;
            string keptNote = plan.Kept.Count > 0 ? $" Kept {plan.Kept.Count} in use." : "";
            string failedNote = failed > 0 ? $" {failed} failed (a build server may hold them: 'orihosts tidy')." : "";
            string verb = dryRun ? "Would delete" : "Deleted";
            int count = dryRun ? plan.Targets.Count : deleted;
            context.Console.MarkupLineInterpolated($"[green]{verb} {count} folders, {total:N1} MB.{keptNote}{failedNote}[/]");
            return failed > 0 ? ExitCodes.Failed : ExitCodes.Ok;
        }));
        return command;
    }

    private static Command Watch(CliContext context)
    {
        var seconds = new Option<int>("--seconds") { Description = "Seconds between looks.", DefaultValueFactory = _ => 3 };
        var all = new Option<bool>("--all") { Description = "Also every other .NET app that listens on a port." };
        var command = new Command(
            "watch",
            "A live table of the running hosts, with what started and stopped. q or Ctrl+C quits.") { seconds, all };
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            int every = Math.Max(1, parse.GetValue(seconds));
            var differ = new SnapshotDiffer();
            var events = new List<string>();
            bool interactive = !Console.IsOutputRedirected;
            while (!cancellation.IsCancellationRequested) {
                DateTime now = DateTime.Now;
                IReadOnlyList<RunningHost> hosts =
                    await context.Workspace.RunningAsync(all: parse.GetValue(all), cancellation: cancellation);
                events.AddRange(differ.Next(hosts, now).Select(Describe));

                if (interactive) {
                    context.Console.Clear();
                }

                context.Console.MarkupLineInterpolated($"[bold].NET hosts[/]  {now:HH:mm:ss}  every {every} s, q to quit");
                if (hosts.Count > 0) {
                    context.Console.Write(Render.HostTable(hosts, now));
                }
                else {
                    context.Console.MarkupLine("\n  Nothing running.\n");
                }

                foreach (string? line in events.TakeLast(8)) {
                    context.Console.MarkupLine(line);
                }

                DateTime until = DateTime.UtcNow.AddSeconds(every);
                while (DateTime.UtcNow < until && !cancellation.IsCancellationRequested) {
                    if (!Console.IsInputRedirected &&
                        Console.KeyAvailable &&
                        char.ToUpperInvariant(Console.ReadKey(intercept: true).KeyChar) == 'Q') {
                        return ExitCodes.Ok;
                    }

                    await Task.Delay(100, CancellationToken.None);
                }
            }

            return ExitCodes.Ok;
        }));
        return command;
    }

    private static string Describe(HostEvent e)
    {
        string name = Markup.Escape(e.Name);
        return e.Kind switch {
            HostEventKind.Started => $"{e.At:HH:mm:ss}  [green]▲ started[/] {name} (pid {e.Pid})",
            HostEventKind.Stopped => $"{e.At:HH:mm:ss}  [red]▼ stopped[/] {name} (pid {e.Pid})",
            _ => $"{e.At:HH:mm:ss}  [yellow]◆ {name}[/]: {Render.StatusName(e.From ?? default)} → {Render.StatusName(e.To ?? default)}",
        };
    }

    private static Command Completion(CliContext context)
    {
        var shell = new Argument<string>("shell") { Description = "pwsh, bash or zsh." };
        shell.AcceptOnlyFromAmong("pwsh", "bash", "zsh");
        var command = new Command(
            "completion",
            "Print a script that completes commands and host names; add it to the shell's profile.") { shell };
        command.SetAction((parse, _) => context.RunAsync(() => {
            context.Output.WriteLine(parse.GetValue(shell) switch {
                "bash" =>
                    """
                    _orihosts() { local IFS=$'\n'; COMPREPLY=($(orihosts __complete "${COMP_LINE:0:$COMP_POINT}")); }
                    complete -F _orihosts orihosts
                    """,
                "zsh" =>
                    """
                    _orihosts() { local -a found; found=("${(@f)$(orihosts __complete "$LBUFFER")}"); compadd -a found }
                    compdef _orihosts orihosts
                    """,
                _ =>
                    """
                    Register-ArgumentCompleter -Native -CommandName orihosts -ScriptBlock {
                        param($wordToComplete, $commandAst, $cursorPosition)
                        $line = $commandAst.ToString()
                        $typed = if ($cursorPosition -lt $line.Length) { $line.Substring(0, $cursorPosition) } else { $line.PadRight($cursorPosition) }
                        orihosts __complete $typed | ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
                    }
                    """,
            });
            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }

    /// <summary>What the completion scripts call: the line typed so far in, the words that may come next out.</summary>
    private static Command Complete(RootCommand root, CliContext context)
    {
        var typed = new Argument<string>("typed");
        var command = new Command(CompleteCommandName) { typed };
        command.Hidden = true;
        command.SetAction((parse, _) => context.RunAsync(() => {
            string line = parse.GetValue(typed) ?? "";
            var words = CommandLineParser.SplitCommandLine(line).Skip(1).ToList();   // without the command's own name
            string partial = "";
            if (words.Count > 0 && !line.EndsWith(' ')) {
                partial = words[^1];
                words.RemoveAt(words.Count - 1);
            }

            var all = root.Parse(words).GetCompletions()
                .Select(c => c.Label)
                .Where(label => !label.StartsWith("__", StringComparison.Ordinal))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // What starts with the letters typed; failing that, names holding them ("Sam" finds "repo/Sample.Web").
            var candidates = all.Where(label => label.StartsWith(partial, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count == 0 && !partial.StartsWith('-')) {
                candidates = [.. all.Where(label => !label.StartsWith('-') && label.Contains(partial, StringComparison.OrdinalIgnoreCase))];
            }

            foreach (string? candidate in candidates) {
                context.Output.WriteLine(candidate);
            }

            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }
}
