using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Net;
using OriHosts.Security;
using OriHosts.Tools;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The commands that change what runs: start, stop, restart, killall; and logs.</summary>
public static class LifecycleCommands
{
    private static readonly Option<bool> DryRun = new("--dry-run") { Description = "Say what would happen and change nothing." };
    private static readonly Option<bool> Force = new("--force") { Description = "Also act on protected hosts." };
    private static readonly Option<bool> Json = new("--json") { Description = "Write JSON for another program to read." };

    public static void AddTo(RootCommand root, CliContext context)
    {
        root.Subcommands.Add(Run());
        root.Subcommands.Add(Start(context));
        root.Subcommands.Add(Stop(context));
        root.Subcommands.Add(Restart(context));
        root.Subcommands.Add(KillAll(context));
        root.Subcommands.Add(Logs(context));
    }

    /// <summary>The supervisor: this tool run again, hidden, to own one host. Not for people to call.</summary>
    private static Command Run()
    {
        var plan = new Argument<string>("plan");
        var command = new Command(HostLifecycle.SupervisorCommandName) { plan };
        command.Hidden = true;
        command.SetAction((parse, _) => new Supervisor(LaunchPlanFile.Take(parse.GetValue(plan)!)).RunAsync());
        return command;
    }

    private static Command Start(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "A catalog project, a project path, or (with --force) a protected host." };
        var profile = new Option<string?>("--launch-profile") { Description = "The launch profile to use (default: the first)." };
        var watch = new Option<bool>("--watch") { Description = "Run with dotnet watch." };
        var noBuild = new Option<bool>("--no-build") { Description = "Skip the build." };
        var noWait = new Option<bool>("--no-wait") { Description = "Return at once, without waiting for it to answer." };
        var open = new Option<bool>("--open") { Description = "Open it in the browser when it answers." };
        var timeout = new Option<int?>("--timeout") {
            Description = "Seconds to wait for it to answer (default: start.timeoutSec in the config).",
        };
        var command = new Command("start", "Start a project hidden, with its output in a log, and wait until it answers.")
        {
            name, profile, watch, noBuild, noWait, open, timeout, Force, DryRun, Json,
        };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                await StartAsync(
                    context,
                    parse.GetValue(name)!,
                    new StartOptions {
                        LaunchProfile = parse.GetValue(profile),
                        Watch = parse.GetValue(watch) ? true : null,
                        NoBuild = parse.GetValue(noBuild),
                        Open = parse.GetValue(open),
                        Force = parse.GetValue(Force),
                    },
                    parse.GetValue(noWait),
                    parse.GetValue(timeout),
                    parse.GetValue(DryRun),
                    cancellation);
                return Report(context);
            });
        });
        return command;
    }

    /// <summary>
    /// Ends an action command: its exit code is the highest its results stand for (0 when there are none). In JSON
    /// mode the one document goes to the standard output; in text mode each result was already said as it came.
    /// </summary>
    internal static int Report(CliContext context)
    {
        int exit = context.Results.Count == 0 ? ExitCodes.Ok : context.Results.Max(r => ActionOutcomes.ExitCodeOf(r.Outcome));
        context.WriteDocument(exit);
        return exit;
    }

    internal static Task<HostActionJson> StartAsync(
        CliContext context,
        string name,
        StartOptions options,
        bool noWait,
        int? timeout,
        bool dryRun,
        CancellationToken cancellation,
        string action = "start") =>
        StartAsync(context, name, () => context.Lifecycle.Prepare(name, options), options, noWait, timeout, dryRun, action, cancellation);

    internal static Task<HostActionJson> StartAsync(
        CliContext context,
        CatalogEntry entry,
        StartOptions options,
        bool noWait,
        int? timeout,
        bool dryRun,
        CancellationToken cancellation,
        string action = "start") =>
        StartAsync(
            context,
            entry.Name,
            () => context.Lifecycle.Prepare(entry, options),
            options,
            noWait,
            timeout,
            dryRun,
            action,
            cancellation);

    /// <summary>
    /// Starts one host and says how it went: in text mode as it goes, and as a result kept for the report. A start the
    /// lifecycle refuses (a taken port, a protected host) is a result too, so that the hosts after it can be reported.
    /// </summary>
    private static async Task<HostActionJson> StartAsync(
        CliContext context,
        string name,
        Func<StartPreparation> prepare,
        StartOptions options,
        bool noWait,
        int? timeout,
        bool dryRun,
        string action,
        CancellationToken cancellation)
    {
        StartPreparation preparation;
        try {
            preparation = prepare();
        }
        catch (HostRefusedException e) {
            context.Error(e.Message);
            string refused = Redactor.Redact(e.Message).Value;
            PortConflictJson? port = e is { Port: { } taken, HolderPid: { } holder } ?
                new PortConflictJson(taken, holder, e.HolderName, e.HolderKind) :
                null;
            return context.Record(
                new HostActionJson(name, action, ActionOutcomes.Refused, dryRun, Message: refused, Port: port, Hint: e.Hint));
        }

        IAnsiConsole console = context.Progress;
        if (preparation.Plan is not { } plan) {
            IReadOnlyList<RunningHost> running = preparation.AlreadyRunning;
            string message =
                $"{running[0].Name} is already running (pid {string.Join(", ", running.Select(h => h.Pid))}) " +
                $"at {string.Join(", ", running.Select(h => h.Url ?? string.Join(",", h.Ports)))}.";
            context.Warn(message);
            return context.Record(new HostActionJson(
                running[0].Name,
                action,
                ActionOutcomes.AlreadyRunning,
                dryRun,
                running[0].Pid,
                running[0].Url,
                [.. running.SelectMany(h => h.Urls).Distinct(StringComparer.OrdinalIgnoreCase)],
                Render.StatusName(running[0].Status),
                running[0].Health?.Code,
                running[0].Profile,
                Message: message));
        }

        string what = plan.Profile is null ? plan.Name : $"{plan.Name} ({plan.Profile})";
        if (dryRun) {
            console.MarkupLineInterpolated($"Would start {what}: [grey]{plan.Display}[/]");
            return context.Record(new HostActionJson(
                plan.Name,
                action,
                ActionOutcomes.Started,
                DryRun: true,
                Profile: plan.Profile,
                Log: plan.Log,
                Message: Redactor.Redact($"Would start {what}: {plan.Display}").Value));
        }

        Launched launched = context.Lifecycle.Launch(preparation);
        if (preparation.Protected) {
            console.MarkupLineInterpolated($"[magenta]Starting protected {what} (--force).[/] Output: {plan.Log}");
        }
        else {
            console.MarkupLineInterpolated($"Starting {what} with dotnet {(plan.Watch ? "watch" : "run")}. Output: {plan.Log}");
        }

        if (noWait) {
            return context.Record(new HostActionJson(
                plan.Name,
                action,
                ActionOutcomes.Launched,
                Profile: plan.Profile,
                Log: plan.Log,
                Message: $"Started {what}; not waiting for it to answer."));
        }

        int limit = timeout ?? context.Workspace.Config.Start.TimeoutSec;
        StartupResult result = await context.Lifecycle.WaitAsync(
            launched,
            TimeSpan.FromSeconds(limit),
            (phase, changed) => console.Markup(changed ? $"  [grey]{phase}…[/]" : "[grey].[/]"),
            cancellation);
        console.WriteLine();

        long elapsedMs = (long)result.Elapsed.TotalMilliseconds;
        HostActionJson Outcome(string outcome, string message) => context.Record(new HostActionJson(
            plan.Name,
            action,
            outcome,
            Pid: result.Host?.Pid,
            Url: result.Host?.Url,
            Urls: result.Host?.Urls,
            Status: result.Host is { } h ? Render.StatusName(h.Status) : null,
            HealthCode: result.Host?.Health?.Code,
            Profile: plan.Profile,
            Log: plan.Log,
            ElapsedMs: elapsedMs,
            Message: message));

        switch (result.Outcome) {
            case StartupOutcome.Up:
                RunningHost host = result.Host!;
                string up = $"{plan.Name} is up at {host.Url} ({host.Health?.Code}) after {Render.Span(result.Elapsed)}.";
                console.MarkupLineInterpolated($"[green]{up}[/]");
                if (options.Open && UrlPorts.IsLoopback(host.Url)) {
                    // As localhost: a wildcard address such as http://*:5000 is nothing a browser can open.
                    Process.Start(new ProcessStartInfo(UrlPorts.ToLocalUri(host.Url)!.ToString()) { UseShellExecute = true })?.Dispose();
                }

                return Outcome(ActionOutcomes.Started, up);

            case StartupOutcome.Running:
                string elapsed = Render.Span(result.Elapsed);
                string running = $"{plan.Name} is running (pid {result.Host!.Pid}) after {elapsed}.";
                console.MarkupLineInterpolated($"[green]{running}[/] It listens on no port.");
                return Outcome(ActionOutcomes.Started, running + " It listens on no port.");

            case StartupOutcome.Failed:
                // The lines a person sees, and the build errors among the whole output, masked like every log shown.
                IReadOnlyList<string> tail = [.. LogTailer.Tail(plan.Log, 15).Select(line => Redactor.Redact(line).Value)];
                if (!context.JsonMode) {
                    foreach (string line in tail) {
                        context.Output.WriteLine(line);
                    }
                }

                IReadOnlyList<BuildDiagnostic> errors =
                    BuildDiagnostics.Errors(LogTailer.Tail(plan.Log, 2000).Select(line => Redactor.Redact(line).Value));
                string failed = $"{plan.Name} stopped after {Render.Span(result.Elapsed)} without starting. " +
                    $"The whole output is in {plan.Log}.";
                context.Error(failed);
                return context.Record(new HostActionJson(
                    plan.Name,
                    action,
                    errors.Count > 0 ? ActionOutcomes.BuildFailed : ActionOutcomes.Failed,
                    Profile: plan.Profile,
                    Log: plan.Log,
                    ElapsedMs: elapsedMs,
                    Message: failed,
                    Errors: errors.Count > 0 ? errors : null,
                    LogTail: tail));

            default:
                string still = $"{plan.Name} is still {result.Phase} after {limit} s; it keeps going. " +
                    $"'orihosts logs {plan.Name} --follow' shows its output.";
                context.Warn(still);
                return Outcome(ActionOutcomes.TimedOut, still);
        }
    }

    private static Command Stop(CliContext context)
    {
        var name = new Argument<string?>("name") { Description = "A host name or a pid.", Arity = ArgumentArity.ZeroOrOne };
        var id = new Option<int?>("--id") { Description = "The host with this pid." };
        var port = new Option<int?>("--port") { Description = "The host listening on this port." };
        var all = new Option<bool>("--all") { Description = "Stop every host the name matches; also look beyond the roots." };
        var now = new Option<bool>("--now") { Description = "End it at once, without asking it to finish first." };
        var command = new Command(
            "stop",
            "Stop a running host, with the dotnet run or watch that started it.") { name, id, port, all, now, Force, DryRun, Json };
        command.Aliases.Add("kill");
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                string? wanted = parse.GetValue(name);
                int? pid = parse.GetValue(id);
                int? onPort = parse.GetValue(port);
                if (string.IsNullOrEmpty(wanted) && pid is null && onPort is null) {
                    throw new CliException("Say which host: a name, a pid, --id <pid> or --port <port>.", ExitCodes.Usage);
                }

                if (pid is null && int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out int typedPid)) {
                    pid = typedPid;
                    wanted = null;
                }

                // A pid or a port names one process exactly, wherever it runs from; a name stays within the roots unless --all.
                bool everything = parse.GetValue(all);
                bool dryRun = parse.GetValue(DryRun);
                IReadOnlyList<RunningHost> hosts = await context.Workspace.RunningAsync(
                    all: everything || pid is not null || onPort is not null,
                    health: false,
                    cancellation: cancellation);
                // One host by name means that very host, not its worktree copies; --all takes them all.
                IReadOnlyList<RunningHost> found = pid is not null ? [.. hosts.Where(h => h.Pid == pid)] :
                    onPort is not null ? [.. hosts.Where(h => h.Ports.Contains(onPort.Value))] :
                    everything ? context.Workspace.SelectRunning(hosts, wanted!) :
                    context.Workspace.SelectOneRunning(hosts, wanted!);
                if (found.Count == 0) {
                    string asked = pid is not null ? $"pid {pid}" : onPort is not null ? $"port {onPort}" : $"'{wanted}'";
                    string message = $"No running host matches {asked}." +
                        (pid is null && onPort is null && !everything ? " --all also looks beyond the roots." : "");
                    context.Warn(message);
                    context.Record(new HostActionJson(
                        wanted ?? asked,
                        "stop",
                        ActionOutcomes.NotRunning,
                        dryRun,
                        pid,
                        Message: message));
                    return Report(context);
                }

                var names = found.Select(h => h.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count > 1 && !everything) {
                    throw new CliException(
                        $"'{wanted}' matches several hosts: {string.Join(", ", names)}. " +
                        "Be more specific, or add --all to stop them all.",
                        ExitCodes.Usage);
                }

                await StopHostsAsync(context, found, parse.GetValue(Force), parse.GetValue(now), dryRun, cancellation);
                return Report(context);
            });
        });
        return command;
    }

    /// <summary>Stops the hosts one by one, saying how each went and keeping a result for each for the report.</summary>
    internal static async Task StopHostsAsync(
        CliContext context,
        IEnumerable<RunningHost> hosts,
        bool force,
        bool now,
        bool dryRun,
        CancellationToken cancellation)
    {
        foreach (RunningHost host in hosts) {
            string outcome;
            string message;
            if (host.Protected && !force) {
                message = $"{host.Name} (pid {host.Pid}) is protected: add --force to stop it anyway. {host.Guard!.Note}".TrimEnd();
                context.Warn(message);
                outcome = ActionOutcomes.Refused;
            }
            else {
                string what = $"{host.Name} (pid {host.Pid}" +
                    $"{(host.Launcher.Pid is { } launcher ? $", started by {host.Launcher.Kind} {launcher}" : "")})";
                if (dryRun) {
                    message = $"Would stop {what}.";
                    context.Progress.MarkupLineInterpolated($"Would stop {what}.");
                    outcome = ActionOutcomes.Stopped;
                }
                else if (await context.Lifecycle.StopAsync(host, now, cancellation)) {
                    message = $"Stopped {what}.";
                    context.Progress.MarkupLineInterpolated($"[green]Stopped {what}.[/]");
                    outcome = ActionOutcomes.Stopped;
                }
                else {
                    message = $"{what} is still running.";
                    context.Warn(message);
                    outcome = ActionOutcomes.StillRunning;
                }
            }

            context.Record(new HostActionJson(
                host.Name,
                "stop",
                outcome,
                dryRun,
                host.Pid,
                host.Url,
                host.Urls,
                Profile: host.Profile,
                Message: message));
        }
    }

    private static Command Restart(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "The host to restart." };
        var noBuild = new Option<bool>("--no-build") { Description = "Skip the build." };
        var open = new Option<bool>("--open") { Description = "Open it in the browser when it answers." };
        var command = new Command(
            "restart",
            "Stop a host and start it again with the same profile (and watch, if it had it).") { name, noBuild, open, Force, DryRun, Json };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                string wanted = parse.GetValue(name)!;
                bool force = parse.GetValue(Force);
                bool dryRun = parse.GetValue(DryRun);
                var options = new StartOptions { NoBuild = parse.GetValue(noBuild), Open = parse.GetValue(open), Force = force };
                IReadOnlyList<RunningHost> found = context.Workspace.SelectOneRunning(
                    await context.Workspace.RunningAsync(health: false, cancellation: cancellation),
                    wanted);
                if (found.Count > 1) {
                    throw new CliException(
                        $"'{wanted}' matches several hosts: {string.Join(", ", found.Select(h => h.Name))}. Be more specific.",
                        ExitCodes.Usage);
                }

                if (found.Count == 0) {
                    context.Progress.MarkupLineInterpolated($"{wanted} is not running; starting it.");
                    await StartAsync(context, wanted, options, noWait: false, timeout: null, dryRun, cancellation, "restart");
                    return Report(context);
                }

                RunningHost host = found[0];
                CatalogEntry? entry = null;
                if (host.Protected) {
                    if (!force) {
                        string refused = $"{host.Name} is protected: add --force to restart it anyway. {host.Guard!.Note}".TrimEnd();
                        context.Error(refused);
                        context.Record(new HostActionJson(
                            host.Name,
                            "restart",
                            ActionOutcomes.Refused,
                            dryRun,
                            host.Pid,
                            Message: refused));
                        return Report(context);
                    }
                }
                else if (host.Kind is not (HostKind.Dev or HostKind.Worktree) || host.Entry is null) {
                    throw new CliException(
                        $"{host.Name} is a {Render.KindName(host.Kind)} host: " +
                        "it was not started from a catalog project, so its recipe is unknown. " +
                        "Stop it and start it the way it was started.");
                }
                else {
                    // The project it runs from: a worktree copy's own, not the main checkout's.
                    entry = host.Entry;
                    options = options with { LaunchProfile = host.Profile, Watch = host.Launcher.Kind == Launcher.DotnetWatch };
                }

                if (dryRun) {
                    context.Progress.MarkupLineInterpolated($"Would restart {host.Name} (pid {host.Pid}).");
                    context.Record(new HostActionJson(
                        host.Name,
                        "restart",
                        ActionOutcomes.Started,
                        DryRun: true,
                        Pid: host.Pid,
                        Profile: host.Profile,
                        Message: $"Would restart {host.Name} (pid {host.Pid})."));
                    return Report(context);
                }

                if (!await context.Lifecycle.StopAsync(host, cancellation: cancellation)) {
                    throw new CliException($"{host.Name} (pid {host.Pid}) is still running.");
                }

                context.Progress.MarkupLineInterpolated($"Stopped {host.Name} (pid {host.Pid}).");
                if (entry is null) {
                    await StartAsync(context, host.Name, options, noWait: false, timeout: null, dryRun: false, cancellation, "restart");
                }
                else {
                    await StartAsync(context, entry, options, noWait: false, timeout: null, dryRun: false, cancellation, "restart");
                }

                return Report(context);
            });
        });
        return command;
    }

    private static Command KillAll(CliContext context)
    {
        var all = new Option<bool>("--all") { Description = "Every .NET app that listens, not only those under the roots." };
        var yes = new Option<bool>("--yes") { Description = "Do not ask first." };
        var now = new Option<bool>("--now") { Description = "End them at once, without asking them to finish first." };
        var command = new Command(
            "killall",
            "Stop every running host, but the protected ones unless --force.") { all, yes, now, Force, DryRun };
        command.Aliases.Add("kill-all");
        command.Aliases.Add("stopall");
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            bool force = parse.GetValue(Force);
            bool dryRun = parse.GetValue(DryRun);
            IReadOnlyList<RunningHost> hosts =
                await context.Workspace.RunningAsync(all: parse.GetValue(all), health: false, cancellation: cancellation);
            foreach (RunningHost? kept in hosts.Where(h => h.Protected && !force)) {
                context.Console.MarkupLineInterpolated(
                    $"[magenta]Keeping {kept.Name} (pid {kept.Pid}): protected (--force stops it too).[/]");
            }

            var targets = hosts.Where(h => !h.Protected || force).ToList();
            if (targets.Count == 0) {
                context.Console.MarkupLine("No host to stop.");
                return ExitCodes.Ok;
            }

            context.Console.Write(Render.HostTable(targets, DateTime.Now));
            if (!dryRun && !parse.GetValue(yes)) {
                if (!context.Console.Profile.Capabilities.Interactive) {
                    throw new CliException("Nobody to ask: add --yes to stop these hosts.", ExitCodes.Usage);
                }

                if (!await context.Console.ConfirmAsync($"Stop these {targets.Count} hosts?", defaultValue: false, cancellation)) {
                    return ExitCodes.Ok;
                }
            }

            await StopHostsAsync(context, targets, force, parse.GetValue(now), dryRun, cancellation);
            return Report(context);
        }));
        return command;
    }

    private static Command Logs(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "The host whose output to show." };
        var tail = new Option<int>("--tail") { Description = "How many lines from the end.", DefaultValueFactory = _ => 40 };
        var follow = new Option<bool>("--follow") { Description = "Keep reading as it grows; Ctrl+C ends." };
        var app = new Option<bool>("--app") { Description = "The app's own newest log file, not the captured output." };
        var errors = new Option<bool>("--errors") { Description = "Only what the host wrote to its error stream." };
        var raw = new Option<bool>("--raw") { Description = "Show lines as written, without masking what looks like a secret." };
        follow.Aliases.Add("-f");
        var command = new Command(
            "logs",
            "Show a host's output: what start captured, or else the app's own newest log.") { name, tail, follow, app, errors, raw };
        command.Aliases.Add("log");
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            string wanted = parse.GetValue(name)!;
            HostWorkspace workspace = context.Workspace;
            IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(all: true, health: false, cancellation: cancellation);
            RunningHost? running = workspace.SelectOneRunning(hosts, wanted).FirstOrDefault();
            CatalogEntry? entry = running?.Entry ?? workspace.FindEntries(wanted).FirstOrDefault();
            IReadOnlyList<LogFile> files =
                new LogLocator(workspace.Paths.LogDir).Find(running?.Name ?? entry?.Name ?? wanted, entry, running);
            LogFile? file = parse.GetValue(errors) ? files.FirstOrDefault(f => f.Source == LogSource.CapturedErrors) :
                parse.GetValue(app) ? files.FirstOrDefault(f => f.Source == LogSource.App) :
                files.FirstOrDefault(f => f.Source == LogSource.Captured) ?? files.FirstOrDefault();
            if (file is null) {
                throw new CliException(
                    $"No log found for '{wanted}'. 'orihosts start' captures one; an Orchard app also writes App_Data/logs.");
            }

            context.Console.MarkupLineInterpolated($"[grey]{file.Path}[/]");
            Func<string, string> show = parse.GetValue(raw) ? (Func<string, string>)(line => line) : line => Redactor.Redact(line).Value;
            if (!parse.GetValue(follow)) {
                foreach (string line in LogTailer.Tail(file.Path, parse.GetValue(tail))) {
                    context.Output.WriteLine(show(line));
                }

                return ExitCodes.Ok;
            }

            await foreach (string line in LogTailer.FollowAsync(file.Path, parse.GetValue(tail), cancellation)) {
                context.Output.WriteLine(show(line));
            }

            return ExitCodes.Ok;
        }));
        return command;
    }
}
