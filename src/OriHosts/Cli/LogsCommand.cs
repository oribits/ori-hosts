using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Launch;
using OriHosts.Logs;
using OriHosts.Security;
using OriHosts.State;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>
/// logs: a host's output. Its end, the part since a time or a mark, and what comes after it, for as long as asked or
/// until a line shows. The standard output holds log lines only (or one JSON document); the file read is named on the
/// error stream.
/// </summary>
internal static class LogsCommand
{
    /// <summary>The most lines --since shows when --tail does not say otherwise.</summary>
    private const int SinceCap = 1000;

    private sealed record Request(
        string Name,
        int Tail,
        bool TailGiven,
        bool Follow,
        bool App,
        bool Errors,
        bool Raw,
        string? Since,
        string? UntilMatch,
        int? ForSeconds,
        bool Timestamps,
        bool Json);

    public static void AddTo(RootCommand root, CliContext context) => root.Subcommands.Add(Create(context));

    private static Command Create(CliContext context)
    {
        var name = new Argument<string>("name") { Description = "The host whose output to show." };
        var tail = new Option<int>("--tail") {
            Description = "How many lines from the end; with --since, the most to show (default 1000), the newest kept.",
            DefaultValueFactory = _ => 40,
        };
        tail.Within(0, OptionLimits.MaxLines, "a number of lines");
        var follow = new Option<bool>("--follow") { Description = "Keep reading as it grows; Ctrl+C ends." };
        var app = new Option<bool>("--app") { Description = "The app's own newest log file, not the captured output." };
        var errors = new Option<bool>("--errors") { Description = "Only what the host wrote to its error stream." };
        var raw = new Option<bool>("--raw") { Description = "Show lines as written, without masking what looks like a secret." };
        var since = new Option<string?>("--since") {
            Description = "From a time on: 90s, 5m or 2h ago, HH:mm[:ss] today, a date and time, " +
                "or 'start' or 'rebuild' (the last one).",
            HelpName = "when",
        };
        var untilMatch = new Option<string?>("--until-match") {
            Description = "Follow until a line matches this regular expression, at most start.timeoutSec unless --for says.",
            HelpName = "regex",
        };
        var forSeconds = new Option<int?>("--for") { Description = "Follow for this many seconds, then end.", HelpName = "sec" };
        forSeconds.Within(1, OptionLimits.MaxSeconds, "a number of seconds");
        var timestamps = new Option<bool>("--timestamps") { Description = "Put the local time each line was written before it." };
        var json = new Option<bool>("--json") {
            Description = "Write one JSON document; a follow needs an end (--for or --until-match).",
        };
        follow.Aliases.Add("-f");
        var command = new Command(
            "logs",
            "Show a host's output: what start captured, or else the app's own newest log.")
        {
            name, tail, follow, app, errors, raw, since, untilMatch, forSeconds, timestamps, json,
        };
        command.Aliases.Add("log");
        command.SetAction((parse, cancellation) => context.RunAsync(() => RunAsync(
            context,
            new Request(
                parse.GetValue(name)!,
                parse.GetValue(tail),
                parse.GetResult(tail) is { Implicit: false },
                parse.GetValue(follow),
                parse.GetValue(app),
                parse.GetValue(errors),
                parse.GetValue(raw),
                parse.GetValue(since),
                parse.GetValue(untilMatch),
                parse.GetValue(forSeconds),
                parse.GetValue(timestamps),
                parse.GetValue(json)),
            cancellation)));
        return command;
    }

    /// <summary>
    /// Runs logs. Failures (a bad option, no such host, no log yet) are said on the error stream with their exit code
    /// and leave the standard output empty: the command keeps <see cref="CliContext.JsonMode"/> off, since its document
    /// is not an action report.
    /// </summary>
    private static async Task<int> RunAsync(CliContext context, Request request, CancellationToken cancellation)
    {
        // Everything that can be wrong with the command line is said before anything is read.
        Regex? pattern = null;
        if (request.UntilMatch is { } text) {
            try {
                pattern = new Regex(text, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) {
                throw new CliException($"--until-match: '{text}' is not a pattern this tool can use. {e.Message}", ExitCodes.Usage);
            }
        }

        LogSince? since = null;
        if (request.Since is { } typed) {
            if (!LogSince.TryParse(typed, DateTimeOffset.Now, out LogSince parsed)) {
                throw new CliException(
                    $"--since: '{typed}' is none of 90s, 5m, 2h, HH:mm, HH:mm:ss, a date and time, start or rebuild.",
                    ExitCodes.Usage);
            }

            since = parsed;
        }

        bool bounded = pattern is not null || request.ForSeconds is not null;
        bool follow = request.Follow || bounded;
        if (request.Json && follow && !bounded) {
            throw new CliException(
                "--json with --follow needs an end: add --for <sec> or --until-match <regex>, or leave out --follow.",
                ExitCodes.Usage);
        }

        HostWorkspace workspace = context.Workspace;
        IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(all: true, health: false, cancellation: cancellation);
        RunningHost? running = workspace.SelectOneRunning(hosts, request.Name).FirstOrDefault();
        CatalogEntry? entry = running?.Entry ?? workspace.FindEntries(request.Name).FirstOrDefault();
        string hostName = running?.Name ?? entry?.Name ?? request.Name;

        // A run orihosts started knows its logs, whatever the host is called now. With none running, a run started
        // under this very name that has ended still has its record.
        RunState? run = running is null ? workspace.RecordNamed(request.Name) : running.Run;
        var locator = new LogLocator(workspace.Paths.LogDir);
        IReadOnlyList<LogFile> files = locator.Find(hostName, entry, running, run);
        LogFile file = (request.Errors ? files.FirstOrDefault(f => f.Source == LogSource.CapturedErrors) :
            request.App ? files.FirstOrDefault(f => f.Source == LogSource.App) :
            files.FirstOrDefault(f => f.Source == LogSource.Captured) ?? files.FirstOrDefault()) ??
            throw new CliException(
                $"No log found for '{request.Name}'. 'orihosts start' captures one; an Orchard app also writes App_Data/logs.");

        // Named apart from the lines, so that the standard output holds log lines alone.
        context.Errors.MarkupLineInterpolated($"[grey]{file.Path}[/]");

        IReadOnlyList<LogLine> back;
        long end;
        bool truncated = false;
        bool honoured = false;
        if (since is { } from) {
            int max = request.TailGiven ? request.Tail : SinceCap;
            string captured = locator.Captured(hostName, run).Log;
            back = ReadSince(context, file, captured, from, max, request.Tail, out truncated, out honoured, out end);
        }
        else {
            back = Lines(file, LogTailer.Tail(file.Path, request.Tail, out end));
        }

        bool timed = honoured || back.Any(line => line.Time is not null);
        var shown = new List<string>();
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        bool? matched = pattern is null ? null : false;

        void Show(LogLine line)
        {
            string shownText = request.Raw ? line.Text : Redactor.Redact(line.Text).Value;
            if (request.Timestamps) {
                string at = line.Time is { } time ?
                    time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) :
                    new string(' ', 12);
                shownText = $"{at} {shownText}";
            }

            if (request.Json) {
                shown.Add(shownText);
            }
            else {
                context.Output.WriteLine(shownText);
            }

            first ??= line.Time;
            last = line.Time ?? last;
        }

        int Finish(int exitCode)
        {
            if (request.Json) {
                JsonOutput.Write(
                    context.Output,
                    new LogsJson(file.Path, file.Source.Name(), shown, truncated, timed, first, last, matched));
            }

            return exitCode;
        }

        // From the --since point on, every line counts toward a match, so a line that is there already ends it at once.
        // Without --since, the end of the log is shown as usual but only what comes after it counts.
        foreach (LogLine line in back) {
            Show(line);
            if (honoured && pattern is not null && pattern.IsMatch(line.Text)) {
                matched = true;
                return Finish(ExitCodes.Ok);
            }
        }

        if (!follow) {
            return Finish(ExitCodes.Ok);
        }

        TimeSpan? limit = request.ForSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) :
            pattern is not null ? TimeSpan.FromSeconds(workspace.Config.Start.TimeoutSec) :
            null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        if (limit is { } span) {
            stop.CancelAfter(span);
        }

        // A run orihosts started: when its supervisor ends before the line shows, the line will not come; when it ended
        // before the follow began, the lines read are all there will be. A log of no run of orihosts is followed for the
        // whole time.
        bool ended = false;
        Task watching = Task.CompletedTask;
        string id = run?.Id ?? RunStateStore.IdFor(hostName);
        bool ofRun = pattern is not null &&
            file.Source != LogSource.App &&
            (workspace.States.Get(id) is not null || File.Exists(LaunchPlanFile.PathFor(workspace.Paths.StateDir, id)));
        if (ofRun && !Goes(workspace, id)) {
            // A moment to read what it wrote after the lines above, and no more.
            ended = true;
            stop.CancelAfter(TimeSpan.FromMilliseconds(300));
        }
        else if (ofRun) {
            watching = WatchSupervisorAsync(workspace, id, () => ended = true, stop);
        }

        DateTimeOffset? lastTime = back.Count > 0 ? back[^1].Time : null;
        try {
            await foreach (string written in LogTailer.FollowFromAsync(file.Path, end, stop.Token)) {
                LogLine line = LogLine.Parse(written, file.Source);
                if (line.Time is null) {
                    line = line with { Time = lastTime };
                }

                lastTime = line.Time;
                Show(line);
                if (pattern?.IsMatch(line.Text) == true) {
                    matched = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) {
            // The time ran out, the supervisor ended, or Ctrl+C: said below, the same wherever the follow was.
        }

        await stop.CancelAsync();
        await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (cancellation.IsCancellationRequested) {
            // Ctrl+C: the usual end of a plain follow, an interruption of one that was to end by itself.
            if (bounded) {
                throw new OperationCanceledException(cancellation);
            }

            return ExitCodes.Ok;
        }

        if (matched == true || pattern is null) {
            return Finish(ExitCodes.Ok);
        }

        if (ended) {
            context.Error($"{hostName} ended before a line matched '{pattern}': the run orihosts started is over.");
            return Finish(ExitCodes.Failed);
        }

        context.Warn($"No line matched '{pattern}' within {Render.Span(limit)}.");
        return Finish(ExitCodes.StillStarting);
    }

    /// <summary>
    /// The lines since a time or a mark. A log without times cannot say what came when: it gives the end of the log,
    /// with a warning, and <paramref name="honoured"/> false. The error log has no marks of its own: it is read from
    /// the time of the mark in the output log beside it.
    /// </summary>
    private static IReadOnlyList<LogLine> ReadSince(
        CliContext context,
        LogFile file,
        string capturedLog,
        LogSince since,
        int max,
        int tail,
        out bool truncated,
        out bool honoured,
        out long end)
    {
        truncated = false;
        honoured = false;
        IReadOnlyList<LogLine> Tail(out long tailEnd) => Lines(file, LogTailer.Tail(file.Path, tail, out tailEnd));

        if (file.Source == LogSource.App || !LogTailer.IsTimed(file.Path)) {
            context.Warn(
                "This log has no times (an app's own log, or one an older orihosts wrote), so --since cannot be honoured: " +
                $"showing the last {tail} lines.");
            return Tail(out end);
        }

        if (since.Time is { } time) {
            honoured = true;
            return LogTailer.Since(file.Path, time, max, out truncated, out end);
        }

        string markedLog = file.Source == LogSource.CapturedErrors ? capturedLog : file.Path;
        LogMarker marker = since.Marker;
        if (marker == LogMarker.Rebuild && LogTailer.MarkerTime(markedLog, marker) is null) {
            context.Warn("No rebuild since the start: showing the log since the start.");
            marker = LogMarker.Start;
        }

        if (LogTailer.MarkerTime(markedLog, marker) is not { } marked) {
            context.Warn($"This log has no mark of a start: showing the last {tail} lines.");
            return Tail(out end);
        }

        honoured = true;
        return file.Source == LogSource.CapturedErrors ?
            LogTailer.Since(file.Path, marked, max, out truncated, out end) :
            LogTailer.SinceMarker(file.Path, marker, max, out truncated, out end)!;
    }

    /// <summary>The lines of a log as read: a captured log's split from their stamps, an app's own kept whole.</summary>
    private static IReadOnlyList<LogLine> Lines(LogFile file, IEnumerable<string> lines) =>
        file.Source == LogSource.App ? [.. lines.Select(line => LogLine.Parse(line, LogSource.App))] : [.. LogLine.ParseAll(lines)];

    /// <summary>
    /// Whether the run with this record id goes on: its plan waits for its supervisor, or its record says the run has
    /// not ended and its supervisor runs (<see cref="RunLiveness"/>, which tells a pid taken by another process apart).
    /// </summary>
    private static bool Goes(HostWorkspace workspace, string id) =>
        File.Exists(LaunchPlanFile.PathFor(workspace.Paths.StateDir, id)) ||
        (workspace.States.Get(id) is { } state && RunLiveness.Runs(state, workspace.Killer.IsRunning, workspace.Processes.Snapshot()));

    /// <summary>
    /// Ends the follow when the host's run ends, after a moment for its last lines to be read. A run seen to end is
    /// looked at once more then, so that the moment between its plan being taken and its record written does not count.
    /// </summary>
    private static async Task WatchSupervisorAsync(HostWorkspace workspace, string id, Action ended, CancellationTokenSource stop)
    {
        while (!stop.IsCancellationRequested) {
            await Task.Delay(500, stop.Token).ConfigureAwait(false);
            if (Goes(workspace, id)) {
                continue;
            }

            await Task.Delay(1000, stop.Token).ConfigureAwait(false);
            if (!Goes(workspace, id)) {
                ended();
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }
}
