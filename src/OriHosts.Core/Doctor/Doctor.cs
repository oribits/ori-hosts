using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Platform;
using OriHosts.State;
using OriHosts.Tools;

namespace OriHosts.Doctor;

public enum Severity
{
    Ok,
    Warning,
    Problem,
}

public enum Section
{
    Hosts,
    Ports,
    Tooling,
}

/// <summary>One line of the doctor's report.</summary>
public sealed record Finding(Section Section, Severity Severity, string Message);

/// <summary>What every check may look at: one snapshot of the machine, taken once.</summary>
public sealed record DoctorContext(
    UserConfig Config,
    CatalogSnapshot Catalog,
    IReadOnlyList<RunningHost> Hosts,
    IReadOnlyDictionary<int, ProcessInfo> Processes,
    IReadOnlyList<Listener> Listeners,
    IReadOnlyList<RunState> States,
    ICommandRunner Runner,
    IProcessKiller Killer,
    DateTime Now)
{
    /// <summary>The hosts 'list' shows without --all: under the roots, or protected. Null when every host is one.</summary>
    public IReadOnlySet<int>? ManagedPids { get; init; }
}

public interface ICheck
{
    IEnumerable<Finding> Run(DoctorContext context);
}

public static class DoctorRunner
{
    /// <summary>Every check, in the order the report shows them.</summary>
    public static IReadOnlyList<ICheck> AllChecks { get; } =
    [
        new SummaryCheck(),
        new ProtectedDownCheck(),
        new UnhealthyCheck(),
        new ExposedCheck(),
        new WorktreeHostCheck(),
        new LongRunningCheck(),
        new OrphanLauncherCheck(),
        new WatchBuildCheck(),
        new StaleStateCheck(),
        new PortClashCheck(),
        new ClaimedPortHeldCheck(),
        new BuildServerMemoryCheck(),
        new DevCertCheck(),
        new CatalogFreshnessCheck(),
        new RepoConfigCheck(),
    ];

    public static IReadOnlyList<Finding> Run(DoctorContext context, IEnumerable<ICheck>? checks = null) =>
        [.. (checks ?? AllChecks).SelectMany(c => c.Run(context)).OrderBy(f => f.Section)];

    internal static string Span(TimeSpan span) => Durations.Format(span);

    /// <summary>"1 record", "2 records".</summary>
    internal static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    internal static string StatusText(RunningHost host) =>
        $"{host.Status switch {
            HostStatus.NoAnswer => "no answer",
            HostStatus.NoPort => "no port",
            HostStatus.BuildFailed => "build failed",
            var s => s.ToString().ToLowerInvariant(),
        }} {host.Health?.Code}"
            .TrimEnd();
}
