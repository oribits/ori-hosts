using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Guards.Orchard;
using OriHosts.Info;
using OriHosts.Logs;
using OriHosts.Net;
using OriHosts.Platform;
using OriHosts.Ports;
using OriHosts.State;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The commands that only look: list, info, catalog, scan, port, newport, open.</summary>
public static partial class ReadCommands
{
    private static readonly Option<bool> Json = new("--json") { Description = "Write JSON for another program to read." };

    [GeneratedRegex(@"[\\/]bin[\\/](Debug|Release)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex Configuration();

    public static void AddTo(RootCommand root, CliContext context)
    {
        root.Subcommands.Add(List(context));
        root.Subcommands.Add(Info(context));
        root.Subcommands.Add(Catalog(context));
        root.Subcommands.Add(Scan(context));
        root.Subcommands.Add(Port(context));
        root.Subcommands.Add(NewPort(context));
        root.Subcommands.Add(Open(context));
    }

    private static Command List(CliContext context)
    {
        var name = new Argument<string?>("name") { Description = "Only hosts matching this name.", Arity = ArgumentArity.ZeroOrOne };
        var all = new Option<bool>("--all") { Description = "Also every other .NET app that listens on a port." };
        var noHealth = new Option<bool>("--no-health") { Description = "Skip the health requests." };
        var command = new Command("list", "The .NET hosts running now.") { name, all, noHealth, Json };
        command.Aliases.Add("ls");
        command.Aliases.Add("ps");
        command.Aliases.Add("status");
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            IReadOnlyList<RunningHost> hosts = await context.Workspace.RunningAsync(
                parse.GetValue(name),
                parse.GetValue(all),
                !parse.GetValue(noHealth),
                cancellation);
            if (parse.GetValue(Json)) {
                JsonOutput.Write(context.Output, hosts);
            }
            else if (hosts.Count == 0) {
                context.Console.MarkupLine("[grey]No host is running.[/] 'orihosts catalog' lists what can be started.");
            }
            else {
                context.Console.Write(Render.HostTable(hosts, DateTime.Now));
            }

            return ExitCodes.Ok;
        }));
        return command;
    }

    private static Command Catalog(CliContext context)
    {
        var name = new Argument<string?>("name") { Description = "Only projects matching this name.", Arity = ArgumentArity.ZeroOrOne };
        var command = new Command("catalog", "The projects that can be started.") { name, Json };
        command.SetAction((parse, _) => context.RunAsync(() => {
            HostWorkspace workspace = context.Workspace;
            if (workspace.Config.Roots.Count == 0) {
                context.Warn("No roots are configured, so there is nothing to scan. Run 'orihosts init --global'.");
            }

            IReadOnlyList<CatalogEntry> entries = parse.GetValue(name) is { Length: > 0 } wanted ?
                workspace.FindEntries(wanted) :
                workspace.Entries;
            WriteCatalog(context, entries, parse.GetValue(Json));
            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }

    private static Command Scan(CliContext context)
    {
        var command = new Command("scan", "Look through the roots again for projects that can be started.") { Json };
        command.SetAction((parse, _) => context.RunAsync(() => {
            HostWorkspace workspace = context.Workspace;
            CatalogSnapshot snapshot = workspace.Catalog.Refresh(workspace.Config);
            if (parse.GetValue(Json)) {
                JsonOutput.Write(context.Output, snapshot.Entries);
            }
            else {
                context.Console.MarkupLineInterpolated(
                    $"[green]{snapshot.Entries.Count} projects[/] found under {string.Join(", ", workspace.Config.Roots)}.");
            }

            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }

    private static void WriteCatalog(CliContext context, IReadOnlyList<CatalogEntry> entries, bool json)
    {
        if (json) {
            JsonOutput.Write(context.Output, entries);
            return;
        }

        Table table = new Table().Border(TableBorder.Simple);
        table.AddColumn("Name");
        table.AddColumn("Framework");
        table.AddColumn("Ports");
        table.AddColumn("Profiles");
        table.AddColumn("Project");
        foreach (CatalogEntry entry in entries) {
            table.AddRow(
                Markup.Escape(entry.Name),
                Markup.Escape(entry.Framework),
                string.Join(", ", entry.Ports),
                Markup.Escape(string.Join(", ", entry.Profiles.Select(p => p.Name))),
                $"[grey]{Markup.Escape(entry.ProjectFile)}[/]");
        }

        context.Console.Write(table);
    }

    private static Command Port(CliContext context)
    {
        var port = new Argument<int>("port") { Description = "The port number." };
        var command = new Command("port", "Who listens on a port, and which projects claim it.") { port, Json };
        command.Aliases.Add("ports");
        command.SetAction((parse, _) => context.RunAsync(() => {
            int number = parse.GetValue(port);
            HostWorkspace workspace = context.Workspace;
            DiscoveryInput snapshot = workspace.TakeSnapshot();
            IReadOnlyList<RunningHost> hosts = workspace.Discovery.Discover(snapshot, all: true);
            var holders = snapshot.Listeners.Where(l => l.Port == number).GroupBy(l => l.Pid).Select(g => {
                snapshot.Processes.TryGetValue(g.Key, out ProcessInfo? process);
                RunningHost? host = hosts.FirstOrDefault(h => h.Pid == g.Key);
                return new PortHolderJson(
                    g.Key,
                    process?.Name ?? "?",
                    host?.Name,
                    host?.Protected ?? false,
                    [.. g.Select(l => l.Address).Distinct()],
                    process?.ExecutablePath,
                    HostDiscovery.CommandLineOf(snapshot, g.Key).Value);
            })
                .ToList();
            var claims = workspace.Entries.Where(e => e.Ports.Contains(number)).Select(e => new PortClaimJson(
                e.Name,
                [.. e.Profiles
                    .Where(p => p.Urls.Any(u => UrlPorts.PortOf(u) == number))
                    .Select(p => $"{p.Name} {string.Join(", ", p.Urls)}")]))
                .ToList();
            var result = new PortJson(number, holders.Count == 0, holders, claims);

            if (parse.GetValue(Json)) {
                JsonOutput.Write(context.Output, result);
                return Task.FromResult(ExitCodes.Ok);
            }

            if (result.Free) {
                context.Console.MarkupLineInterpolated($"[green]Port {number} is free.[/]");
            }

            foreach (PortHolderJson? holder in holders) {
                string host = holder.Host is null ? "" : $" — host {holder.Host}{(holder.Protected ? " (protected)" : "")}";
                context.Console.MarkupLineInterpolated($"[yellow]Port {number} is held by pid {holder.Pid}: {holder.Process}{host}[/]");
                context.Console.MarkupLineInterpolated($"  listening on {string.Join(", ", holder.Addresses)}");
                if (holder.Path is not null) {
                    context.Console.MarkupLineInterpolated($"  {holder.Path}");
                }

                if (holder.CommandLine.Length > 0) {
                    context.Console.MarkupLineInterpolated($"  [grey]{holder.CommandLine}[/]");
                }
            }

            foreach (PortClaimJson? claim in claims) {
                context.Console.MarkupLineInterpolated($"Claimed by {claim.Name}: {string.Join("; ", claim.Profiles)}");
            }

            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }

    private static Command NewPort(CliContext context)
    {
        var from = new Option<int?>("--from") { Description = "Start looking at this port (default: ports.from in the config)." };
        var count = new Option<int>("--count") { Description = "How many blocks to find.", DefaultValueFactory = _ => 1 };
        var command = new Command("newport", "The next free block of ports for a new project.") { from, count, Json };
        command.Aliases.Add("free");
        command.SetAction((parse, _) => context.RunAsync(() => {
            if (parse.GetValue(count) < 1) {
                throw new UsageException("--count must be 1 or more.");
            }

            HostWorkspace workspace = context.Workspace;
            IReadOnlyList<PortBlock> blocks = PortAllocator.FindFree(
                workspace.Config,
                workspace.Ports.Listeners(),
                workspace.Entries,
                parse.GetValue(from),
                parse.GetValue(count));
            if (parse.GetValue(Json)) {
                JsonOutput.Write(context.Output, blocks);
                return Task.FromResult(blocks.Count > 0 ? ExitCodes.Ok : ExitCodes.Failed);
            }

            foreach (PortBlock block in blocks) {
                context.Console.MarkupLineInterpolated($"[green]{block.First}–{block.Last}[/]  {block.HttpsUrl}  {block.HttpUrl}");
                context.Console.MarkupLineInterpolated($"  [grey]applicationUrl:[/] {block.ApplicationUrl}");
            }

            return Task.FromResult(blocks.Count > 0 ? ExitCodes.Ok : ExitCodes.Failed);
        }));
        return command;
    }

    private static Command Open(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "The host to open." };
        var path = new Argument<string?>("path") { Description = "A path to add to the address.", Arity = ArgumentArity.ZeroOrOne };
        var command = new Command("open", "Open a running host's address in the browser.") { name, path };
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            string wanted = parse.GetValue(name)!;
            RunningHost host =
                (await context.Workspace.RunningAsync(wanted, cancellation: cancellation)).FirstOrDefault(h => h.Url is not null) ??
                throw new CliException($"No running host matching '{wanted}' has an address.");
            string url = host.Url!.TrimEnd('/') + "/" + (parse.GetValue(path) ?? "").TrimStart('/');
            if (!UrlPorts.IsLoopback(url)) {
                throw new CliException($"{url} is not an address on this machine.", ExitCodes.Refused);
            }

            // As localhost: a wildcard address such as http://*:5000 is nothing a browser can open.
            url = UrlPorts.ToLocalUri(url)!.ToString();

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            context.Console.MarkupLineInterpolated($"Opened {url}");
            return ExitCodes.Ok;
        }));
        return command;
    }

    private static Command Info(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "A host or project name, or a pid." };
        var command = new Command(
            "info",
            "Everything about one host: project, repository, profiles, processes, health, logs.") { name, Json };
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            string wanted = parse.GetValue(name)!;
            HostWorkspace workspace = context.Workspace;
            IReadOnlyList<RunningHost> running;
            CatalogEntry? entry;

            if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) {
                // A pid: the host's own, or the dotnet run/watch that started it.
                DiscoveryInput snapshot = workspace.TakeSnapshot();
                running = [.. workspace.Discovery.Discover(snapshot, all: true).Where(h => h.Pid == pid || h.Launcher.Pid == pid)];
                if (running.Count == 0) {
                    throw new CliException(snapshot.Processes.TryGetValue(pid, out ProcessInfo? other) ?
                        $"pid {pid} is {other.Name}{(other.ExecutablePath is null ? "" : $" ({other.ExecutablePath})")}, not a .NET host." :
                        $"No process has pid {pid}.");
                }

                await workspace.Probe.CheckAsync(running, TimeSpan.FromMilliseconds(workspace.Config.Health.TimeoutMs), cancellation);
                entry = running[0].Entry;
            }
            else {
                // The host of that very name, not its worktree copies, which have projects of their own.
                running = workspace.SelectOneRunning(
                    await workspace.RunningAsync(all: true, health: false, cancellation: cancellation),
                    wanted);
                if (running.Count > 0) {
                    await workspace.Probe.CheckAsync(running, TimeSpan.FromMilliseconds(workspace.Config.Health.TimeoutMs), cancellation);
                }

                entry = running.FirstOrDefault(h => h.Entry is not null)?.Entry ?? workspace.FindEntries(wanted).FirstOrDefault();
            }

            if (running.Count == 0 && entry is null) {
                throw new CliException($"Nothing running or in the catalog matches '{wanted}'.");
            }

            if (parse.GetValue(Json)) {
                JsonOutput.Write(context.Output, running);
                return ExitCodes.Ok;
            }

            // A run that has ended, started under this very name, still has its record and its logs.
            WriteInfo(context, entry, running, running.Count == 0 ? workspace.RecordNamed(wanted) : null);
            return ExitCodes.Ok;
        }));
        return command;
    }

    private static void WriteInfo(CliContext context, CatalogEntry? entry, IReadOnlyList<RunningHost> running, RunState? ended)
    {
        IAnsiConsole console = context.Console;
        HostWorkspace workspace = context.Workspace;
        DateTime now = DateTime.Now;
        string title = entry?.Name ?? running[0].Name;

        void Line(string label, string? value, string colour = "")
        {
            if (!string.IsNullOrEmpty(value)) {
                string text = Markup.Escape(value);
                console.MarkupLine($"  {label,-14} {(colour.Length > 0 ? $"[{colour}]{text}[/]" : text)}");
            }
        }

        console.WriteLine();
        console.MarkupLine(
            $"[bold]{Markup.Escape(title)}[/]  " +
            $"{(running.Count > 0 ? $"[green]● running ({running.Count})[/]" : "[grey]○ down[/]")}");
        if (entry is not null) {
            Line("Project", entry.ProjectFile);
            Line("Framework", entry.Framework);
            Line("Repository", entry.Repo);
            if (GitSummary.Read(entry.Repo, workspace.Runner) is { } git) {
                Line(
                    "Branch",
                    git.Changes > 0 ? $"{git.Branch}  {git.Changes} uncommitted" : $"{git.Branch}  clean",
                    git.Changes > 0 ? "yellow" : "");
                Line("Last commit", git.Last);
            }

            foreach (LaunchProfile profile in entry.Profiles) {
                Line(
                    "Profile",
                    $"{profile.Name}: {string.Join(", ", profile.Urls)}" +
                    $"{(profile.Environment is null ? "" : $"  [{profile.Environment}]")}");
            }

            foreach (DatabaseInfo db in OrchardTenantReader.Read(entry.ProjectDir)) {
                Line("Database", $"{db.Database} ({db.Provider}, tenant {db.Tenant})");
            }
        }

        foreach (RunningHost host in running) {
            console.WriteLine();
            console.MarkupLine($"  [bold]pid {host.Pid}[/]  {Render.Health(host)}{(host.Protected ? "  [magenta]protected[/]" : "")}");
            Line("Note", host.Guard?.Note);
            Line("Name", host.Name);
            Line("Kind", Render.KindName(host.Kind) + (host.Profile is null ? "" : $", profile {host.Profile}"));
            Line("Address", string.Join(", ", host.Urls.Count > 0 ? host.Urls : host.Ports.Select(p => $"port {p}")));
            if (host.Exposed) {
                Line("Listens on", "every network interface, not only localhost", "yellow");
            }

            if (host.Started is { } started) {
                Line("Started", $"{started:yyyy-MM-dd HH:mm:ss} ({Render.Span(now - started)} ago)");
            }

            Line("Started by", host.Launcher.Kind + (host.Launcher.Pid is { } launcher ? $" (pid {launcher})" : ""));
            if (host.WatchPhase is { } phase) {
                Line("Watch", phase + (host.LastBuildFailed ? "; the last change did not build" : ""), host.LastBuildFailed ? "red" : "");
            }

            if (host.Pending) {
                // No app yet: the pid is the dotnet run or watch, and there is nothing built to show.
                Line("App", "none yet (the pid is its dotnet run or watch)");
            }
            else {
                Line("Runs", host.App);
                if (File.Exists(host.App)) {
                    DateTime built = File.GetLastWriteTime(host.App);
                    Line("Built", $"{built:yyyy-MM-dd HH:mm} ({Render.Span(now - built)} ago)");
                }

                if (Configuration().Match(host.App) is { Success: true } configuration) {
                    Line("Configuration", configuration.Groups[1].Value);
                }
            }

            Line("Resources", $"{host.MemoryMb:N0} MB, {host.Threads} threads, {host.Handles:N0} handles, CPU {Render.Span(host.CpuTime)}");
            if (host.Guard?.Path is { Length: > 0 } guarded) {
                foreach (DatabaseInfo db in OrchardTenantReader.Read(guarded)) {
                    Line("Database", $"{db.Database} ({db.Provider}, tenant {db.Tenant})");
                }
            }
        }

        IReadOnlyList<LogFile> logs = new LogLocator(workspace.Paths.LogDir).Find(title, entry, running.FirstOrDefault(), ended);
        if (logs.Count > 0) {
            console.WriteLine();
            foreach (LogFile log in logs) {
                Line("Log", $"{log.Path}  ({Render.Span(now - log.LastWrite)} ago)");
            }
        }

        console.WriteLine();
    }
}
