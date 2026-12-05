using System.Text.Json;
using System.Text.Json.Serialization;
using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Ports;
using OriHosts.Tools;

namespace OriHosts.Cli;

/// <summary>
/// A running host as other programs see it. Every text field is already redacted. Watch: under dotnet watch, the phase
/// (building, running, build-failed, waiting), absent without watch. Pending: true for a host this tool started that has
/// no app yet (the pid is then its dotnet run or watch), absent otherwise. LastBuildFailed: true when, under watch, the
/// last change did not build and the app runs the code from before it; absent otherwise.
/// </summary>
public sealed record HostJson(
    string Name,
    int Pid,
    string Kind,
    string Status,
    string? Url,
    IReadOnlyList<string> Urls,
    IReadOnlyList<int> Ports,
    bool Exposed,
    bool Protected,
    bool Listed,
    string? Profile,
    string? Project,
    string App,
    string Launcher,
    int? LauncherPid,
    DateTime? Started,
    long MemoryMb,
    int Threads,
    HealthResult? Health,
    string CommandLine,
    string? Watch = null,
    bool? Pending = null,
    bool? LastBuildFailed = null)
{
    public static HostJson From(RunningHost h) => new(
        h.Name,
        h.Pid,
        Render.KindName(h.Kind),
        Render.StatusName(h.Status),
        h.Url,
        h.Urls,
        h.Ports,
        h.Exposed,
        h.Protected,
        h.Listed,
        h.Profile,
        h.Entry?.ProjectFile,
        h.App,
        h.Launcher.Kind,
        h.Launcher.Pid,
        h.Started,
        h.MemoryMb,
        h.Threads,
        h.Health,
        h.CommandLine.Value,
        h.WatchPhase,
        h.Pending ? true : null,
        h.LastBuildFailed ? true : null);
}

public sealed record PortHolderJson(
    int Pid,
    string Process,
    string? Host,
    bool Protected,
    IReadOnlyList<string> Addresses,
    string? Path,
    string CommandLine);

public sealed record PortClaimJson(string Name, IReadOnlyList<string> Profiles);

public sealed record PortJson(int Port, bool Free, IReadOnlyList<PortHolderJson> Holders, IReadOnlyList<PortClaimJson> Claims);

/// <summary>
/// What an action command (start, stop, restart, up, down, build) did: one result per host, and the failure that
/// ended it early, if one did. The exit code is the process's own.
/// </summary>
public sealed record ActionReportJson(int ExitCode, IReadOnlyList<HostActionJson> Results, ActionErrorJson? Error);

/// <summary>A failure that ended the command: not-found, usage, config, refused, failed or interrupted.</summary>
public sealed record ActionErrorJson(string Kind, string Message);

/// <summary>
/// What happened to one host. Outcomes: start and restart give started, already-running, refused, failed,
/// build-failed, unhealthy (--healthy), timed-out, launched (--no-wait) or skipped (up, after an earlier host failed);
/// stop gives stopped, not-running, refused or still-running; build gives built or failed; wait gives ready, unhealthy,
/// build-failed, timed-out, not-running or failed. A dry run gives the outcome it would aim for. Every text field is
/// already redacted. UnseenChange: under dotnet watch, a file saved after the last change watch took in that it did
/// not react to before the wait ended, so the outcome may be that of the code from before it; absent otherwise.
/// </summary>
public sealed record HostActionJson(
    string Name,
    string Action,
    string Outcome,
    bool DryRun = false,
    int? Pid = null,
    string? Url = null,
    IReadOnlyList<string>? Urls = null,
    string? Status = null,
    int? HealthCode = null,
    string? Profile = null,
    string? Log = null,
    long? ElapsedMs = null,
    string? Message = null,
    IReadOnlyList<BuildDiagnostic>? Errors = null,
    IReadOnlyList<string>? LogTail = null,
    PortConflictJson? Port = null,
    string? Hint = null,
    string? UnseenChange = null);

/// <summary>The port a start was refused for, and what holds it.</summary>
public sealed record PortConflictJson(int Port, int HolderPid, string? HolderName, string? HolderKind);

/// <summary>
/// What <c>logs --json</c> read. Source: output, errors or app. Lines are as the text output would print them: no
/// stamps unless asked for with --timestamps, masked unless --raw. Truncated: more lines qualified than were kept (the
/// newest are). Timed: the log has times, so --since could be honoured. From and To: the times of the first and last
/// line. Matched: whether --until-match found its line; absent without it.
/// </summary>
public sealed record LogsJson(
    string Path,
    string Source,
    IReadOnlyList<string> Lines,
    bool Truncated,
    bool Timed,
    DateTimeOffset? From,
    DateTimeOffset? To,
    bool? Matched);

/// <summary>The actions a <see cref="HostActionJson"/> reports: what the command set out to do to the host.</summary>
public static class ActionNames
{
    public const string Start = "start";
    public const string Stop = "stop";
    public const string Restart = "restart";
    public const string Build = "build";
    public const string Wait = "wait";
}

/// <summary>The outcomes a <see cref="HostActionJson"/> can have, and the exit code each stands for.</summary>
public static class ActionOutcomes
{
    public const string Started = "started";
    public const string AlreadyRunning = "already-running";
    public const string Refused = "refused";
    public const string Failed = "failed";
    public const string BuildFailed = "build-failed";
    public const string Unhealthy = "unhealthy";
    public const string TimedOut = "timed-out";
    public const string Launched = "launched";
    public const string Skipped = "skipped";
    public const string Stopped = "stopped";
    public const string NotRunning = "not-running";
    public const string StillRunning = "still-running";
    public const string Built = "built";
    public const string Ready = "ready";

    /// <summary>The exit code of a command that ended with this outcome: what it is when it is the only result.</summary>
    public static int ExitCodeOf(string outcome, string action = "") => outcome switch {
        Refused => ExitCodes.Refused,
        Failed or BuildFailed or Unhealthy or StillRunning => ExitCodes.Failed,

        // Nothing to stop is no failure; nothing to wait for is.
        NotRunning when action == ActionNames.Wait => ExitCodes.Failed,
        TimedOut => ExitCodes.StillStarting,
        _ => ExitCodes.Ok,
    };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(IReadOnlyList<HostJson>))]
[JsonSerializable(typeof(IReadOnlyList<CatalogEntry>))]
[JsonSerializable(typeof(IReadOnlyList<PortBlock>))]
[JsonSerializable(typeof(PortJson))]
[JsonSerializable(typeof(IReadOnlyList<Finding>))]
[JsonSerializable(typeof(ActionReportJson))]
[JsonSerializable(typeof(LogsJson))]
internal sealed partial class OutputJsonContext : JsonSerializerContext;

public static class JsonOutput
{
    public static void Write(TextWriter writer, IEnumerable<RunningHost> hosts) =>
        writer.WriteLine(JsonSerializer.Serialize([.. hosts.Select(HostJson.From)], OutputJsonContext.Default.IReadOnlyListHostJson));

    public static void Write(TextWriter writer, IReadOnlyList<CatalogEntry> entries) =>
        writer.WriteLine(JsonSerializer.Serialize(entries, OutputJsonContext.Default.IReadOnlyListCatalogEntry));

    public static void Write(TextWriter writer, IReadOnlyList<PortBlock> blocks) =>
        writer.WriteLine(JsonSerializer.Serialize(blocks, OutputJsonContext.Default.IReadOnlyListPortBlock));

    public static void Write(TextWriter writer, PortJson port) =>
        writer.WriteLine(JsonSerializer.Serialize(port, OutputJsonContext.Default.PortJson));

    public static void Write(TextWriter writer, ActionReportJson report) =>
        writer.WriteLine(JsonSerializer.Serialize(report, OutputJsonContext.Default.ActionReportJson));

    public static void Write(TextWriter writer, LogsJson logs) =>
        writer.WriteLine(JsonSerializer.Serialize(logs, OutputJsonContext.Default.LogsJson));
}
