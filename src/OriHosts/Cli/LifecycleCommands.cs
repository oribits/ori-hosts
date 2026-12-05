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

/// <summary>The commands that change what runs: start, stop, restart and killall. logs is in <see cref="LogsCommand"/>.</summary>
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
        timeout.Within(0, OptionLimits.MaxSeconds, "a number of seconds");
        Option<bool> healthy = HealthyOption();
        var command = new Command("start", "Start a project hidden, with its output in a log, and wait until it answers.")
        {
            name, profile, watch, noBuild, noWait, open, timeout, healthy, Force, DryRun, Json,
        };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                EnsureWaits(parse.GetValue(healthy), parse.GetValue(noWait));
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
                    parse.GetValue(healthy),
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
        int exit = context.Results.Count == 0 ? ExitCodes.Ok : context.Results.Max(r => ActionOutcomes.ExitCodeOf(r.Outcome, r.Action));
        context.WriteDocument(exit);
        return exit;
    }

    /// <summary>
    /// The --healthy option: ready means an answer below 500, and a server error until the time runs out is a failure.
    /// </summary>
    internal static Option<bool> HealthyOption() => new("--healthy") {
        Description = "Ready means an answer below 500; answering with server errors (5xx) until the time runs out is a failure.",
    };

    /// <summary>--healthy is about what the wait waits for, so there must be one.</summary>
    internal static void EnsureWaits(bool healthy, bool noWait)
    {
        if (healthy && noWait) {
            throw new CliException("--healthy is about the wait, and --no-wait skips it: use one or the other.", ExitCodes.Usage);
        }
    }

    internal static Task<HostActionJson> StartAsync(
        CliContext context,
        string name,
        StartOptions options,
        bool noWait,
        int? timeout,
        bool healthy,
        bool dryRun,
        CancellationToken cancellation,
        string action = ActionNames.Start) =>
        StartAsync(
            context,
            name,
            () => context.Lifecycle.Prepare(name, options),
            options,
            noWait,
            timeout,
            healthy,
            dryRun,
            action,
            cancellation);

    internal static Task<HostActionJson> StartAsync(
        CliContext context,
        CatalogEntry entry,
        StartOptions options,
        bool noWait,
        int? timeout,
        bool healthy,
        bool dryRun,
        CancellationToken cancellation,
        string action = ActionNames.Start) =>
        StartAsync(
            context,
            entry.Name,
            () => context.Lifecycle.Prepare(entry, options),
            options,
            noWait,
            timeout,
            healthy,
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
        bool healthy,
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
            WaitTarget.From(launched),
            new WaitOptions(TimeSpan.FromSeconds(limit), healthy),
            (phase, changed) => console.Markup(changed ? $"  [grey]{phase}…[/]" : "[grey].[/]"),
            cancellation);
        console.WriteLine();
        HostActionJson settled = Settle(context, plan.Name, action, plan.Log, plan.Profile, result, limit);
        if (options.Open && result is { Outcome: StartupOutcome.Up, Host.Url: { } url } && UrlPorts.IsLoopback(url)) {
            // As localhost: a wildcard address such as http://*:5000 is nothing a browser can open.
            Process.Start(new ProcessStartInfo(UrlPorts.ToLocalUri(url)!.ToString()) { UseShellExecute = true })?.Dispose();
        }

        return settled;
    }

    /// <summary>
    /// Says how a wait for a host ended (after a start, or for 'wait'), and keeps the result for the report. A start
    /// that ends well is started, a wait ready; a failure carries the build errors and the last lines of the log.
    /// </summary>
    internal static HostActionJson Settle(
        CliContext context,
        string name,
        string action,
        string? log,
        string? profile,
        StartupResult result,
        int limit)
    {
        IAnsiConsole console = context.Progress;
        long elapsedMs = (long)result.Elapsed.TotalMilliseconds;
        string elapsed = Render.Span(result.Elapsed);
        string good = action == ActionNames.Wait ? ActionOutcomes.Ready : ActionOutcomes.Started;

        // Under watch, a file saved after the last change it took in, which it did not react to: said with any outcome.
        string? unseen = result.NotTakenIn;
        string seen = unseen is null ? "" :
            $" dotnet watch has not reacted to {unseen}, saved after its last build, so this may be the code from before it.";
        string? hint = unseen is null ? null :
            $"If that file matters to the app, save it again so that dotnet watch takes it in, or 'orihosts restart {name}'; " +
            $"'orihosts logs {name} --since rebuild' shows what watch did.";
        if (unseen is not null) {
            context.Warn($"dotnet watch has not reacted to {unseen}, saved after its last build. {hint}");
        }

        HostActionJson Outcome(string outcome, string message) => context.Record(new HostActionJson(
            name,
            action,
            outcome,
            Pid: result.Host?.Pid,
            Url: result.Host?.Url,
            Urls: result.Host?.Urls,
            Status: result.Host is { } h ? Render.StatusName(h.Status) : null,
            HealthCode: result.Host?.Health?.Code,
            Profile: profile,
            Log: log,
            ElapsedMs: elapsedMs,
            Message: message + seen,
            Hint: hint,
            UnseenChange: unseen));

        HostActionJson Failure(string outcome, string message, bool lastBuild)
        {
            (IReadOnlyList<BuildDiagnostic> errors, IReadOnlyList<string> tail) = Evidence(context, log, lastBuild);
            context.Error(message);
            return context.Record(new HostActionJson(
                name,
                action,
                outcome == ActionOutcomes.Failed && errors.Count > 0 ? ActionOutcomes.BuildFailed : outcome,
                Pid: result.Host?.Pid,
                Status: result.Host is { } h ? Render.StatusName(h.Status) : null,
                Profile: profile,
                Log: log,
                ElapsedMs: elapsedMs,
                Message: message + seen,
                Errors: errors.Count > 0 ? errors : null,
                LogTail: tail,
                Hint: hint,
                UnseenChange: unseen));
        }

        string whole = log is null ? "" : $" The whole output is in {log}.";
        switch (result.Outcome) {
            case StartupOutcome.Up:
                RunningHost host = result.Host!;
                string up = $"{name} is up at {host.Url} ({host.Health?.Code}) after {elapsed}.";
                console.MarkupLineInterpolated($"[green]{up}[/]");
                return Outcome(good, up);

            case StartupOutcome.Running:
                string running = $"{name} is running (pid {result.Host!.Pid}) after {elapsed}.";
                console.MarkupLineInterpolated($"[green]{running}[/] It listens on no port.");
                return Outcome(good, running + " It listens on no port.");

            case StartupOutcome.BuildFailed when result.Host is { Pending: false }:
                return Failure(
                    ActionOutcomes.BuildFailed,
                    $"{name}'s last change did not build; it runs the code from before it, and dotnet watch waits for a fix.{whole}",
                    lastBuild: true);

            case StartupOutcome.BuildFailed:
                return Failure(
                    ActionOutcomes.BuildFailed,
                    $"{name} did not build; dotnet watch waits for a fix.{whole}",
                    lastBuild: true);

            case StartupOutcome.Failed when result.Host is { Status: HostStatus.Waiting }:
                return Failure(
                    ActionOutcomes.Failed,
                    $"{name}'s app ended; dotnet watch waits for a file to change before it starts it again.{whole}",
                    lastBuild: true);

            case StartupOutcome.Failed when action == ActionNames.Wait:
                return Failure(ActionOutcomes.Failed, $"{name} ended after {elapsed} without becoming ready.{whole}", lastBuild: false);

            case StartupOutcome.Failed:
                return Failure(ActionOutcomes.Failed, $"{name} stopped after {elapsed} without starting.{whole}", lastBuild: false);

            case StartupOutcome.Unhealthy:
                string unhealthy = $"{name} answers {result.Host?.Health?.Code} at {result.Host?.Url}, a server error, " +
                    $"after {limit} s; it keeps running. 'orihosts logs {name}' shows why.";
                context.Error(unhealthy);
                return Outcome(ActionOutcomes.Unhealthy, unhealthy);

            default:
                string still = $"{name} is still {result.Phase} after {limit} s; it keeps going. " +
                    $"'orihosts logs {name} --follow' shows its output.";
                context.Warn(still);
                return Outcome(ActionOutcomes.TimedOut, still);
        }
    }

    /// <summary>
    /// The build errors in a host's log and its last lines, as a person sees them: without their times, masked like
    /// every log shown. In text mode the lines are printed. With <paramref name="lastBuild"/> the errors are read from
    /// the last start or rebuild on, so that an error fixed since is not reported.
    /// </summary>
    private static (IReadOnlyList<BuildDiagnostic> Errors, IReadOnlyList<string> Tail) Evidence(
        CliContext context,
        string? log,
        bool lastBuild)
    {
        if (log is null) {
            return ([], []);
        }

        static string Shown(string line) => Redactor.Redact(line).Value;
        IReadOnlyList<string> tail = [.. LogTailer.Tail(log, 15).Select(line => Shown(LogLine.Parse(line).Text))];
        if (!context.JsonMode) {
            foreach (string line in tail) {
                context.Output.WriteLine(line);
            }
        }

        IEnumerable<string> lines = LogTailer.Tail(log, 2000).Select(line => LogLine.Parse(line).Text);
        if (lastBuild) {
            DateTimeOffset? started = LogTailer.MarkerTime(log, LogMarker.Start);
            LogMarker marker = LogTailer.MarkerTime(log, LogMarker.Rebuild) >= started ? LogMarker.Rebuild : LogMarker.Start;
            if (LogTailer.SinceMarker(log, marker, 2000, out _) is { } since) {
                lines = since.Select(line => line.Text);
            }
        }

        return (BuildDiagnostics.Errors(lines.Select(Shown)), tail);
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
                        ActionNames.Stop,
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
                ActionNames.Stop,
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
        var timeout = new Option<int?>("--timeout") {
            Description = "Seconds to wait for it to answer (default: start.timeoutSec in the config).",
        };
        timeout.Within(0, OptionLimits.MaxSeconds, "a number of seconds");
        Option<bool> healthy = HealthyOption();
        var command = new Command(
            "restart",
            "Stop a host and start it again with the same profile (and watch, if it had it).")
        {
            name, noBuild, open, timeout, healthy, Force, DryRun, Json,
        };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                string wanted = parse.GetValue(name)!;
                bool force = parse.GetValue(Force);
                bool dryRun = parse.GetValue(DryRun);
                int? limit = parse.GetValue(timeout);
                bool healthyOnly = parse.GetValue(healthy);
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
                    await StartAsync(
                        context,
                        wanted,
                        options,
                        noWait: false,
                        limit,
                        healthyOnly,
                        dryRun,
                        cancellation,
                        ActionNames.Restart);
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
                            ActionNames.Restart,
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
                    entry = HostLifecycle.RestartEntry(host);
                    options = options with { LaunchProfile = host.Profile, Watch = host.Launcher.Kind == Launcher.DotnetWatch };
                }

                if (dryRun) {
                    context.Progress.MarkupLineInterpolated($"Would restart {host.Name} (pid {host.Pid}).");
                    context.Record(new HostActionJson(
                        host.Name,
                        ActionNames.Restart,
                        ActionOutcomes.Started,
                        DryRun: true,
                        Pid: host.Pid,
                        Profile: host.Profile,
                        Message: $"Would restart {host.Name} (pid {host.Pid})."));
                    return Report(context);
                }

                if (!await context.Lifecycle.StopAsync(host, cancellation: cancellation)) {
                    // Reported as stop reports it, so that the same event reads the same in JSON; it is not started again.
                    string still = $"{host.Name} (pid {host.Pid}) is still running, so it was not started again.";
                    context.Warn(still);
                    context.Record(new HostActionJson(
                        host.Name,
                        ActionNames.Restart,
                        ActionOutcomes.StillRunning,
                        Pid: host.Pid,
                        Url: host.Url,
                        Urls: host.Urls,
                        Profile: host.Profile,
                        Message: still));
                    return Report(context);
                }

                context.Progress.MarkupLineInterpolated($"Stopped {host.Name} (pid {host.Pid}).");
                if (entry is null) {
                    await StartAsync(
                        context,
                        host.Name,
                        options,
                        noWait: false,
                        limit,
                        healthyOnly,
                        dryRun: false,
                        cancellation,
                        ActionNames.Restart);
                }
                else {
                    await StartAsync(
                        context,
                        entry,
                        options,
                        noWait: false,
                        limit,
                        healthyOnly,
                        dryRun: false,
                        cancellation,
                        ActionNames.Restart);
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
}
