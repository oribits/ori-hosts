using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Security;

namespace OriHosts.Discovery;

public enum HostKind
{
    /// <summary>Runs from a catalog project's folder.</summary>
    Dev,

    /// <summary>Runs from a worktree copy of a repository; named name@tree.</summary>
    Worktree,

    /// <summary>A named copy recognised by its port.</summary>
    Instance,

    /// <summary>Guarded by the user config: not stopped, started or cleaned without --force.</summary>
    Protected,

    /// <summary>Any other .NET app: published output, or a project the catalog does not know.</summary>
    Published,
}

public enum HostStatus
{
    Unknown,
    Up,

    /// <summary>Its process runs, and its repository file says that is all there is to check.</summary>
    Running,
    Error,
    Slow,
    NoAnswer,
    NoPort,
}

/// <summary>The answer to one health request.</summary>
public sealed record HealthResult(int? Code, long? Ms, string? Error);

/// <summary>The dotnet run or dotnet watch above an app, or the name of whatever else started it.</summary>
public sealed record Launcher(int? Pid, string Kind)
{
    public const string DotnetRun = "dotnet run";
    public const string DotnetWatch = "dotnet watch";
}

/// <summary>One running .NET app, with what the tool worked out about it.</summary>
public sealed class RunningHost
{
    public required string Name { get; init; }
    public required int Pid { get; init; }
    public required HostKind Kind { get; init; }
    public required string App { get; init; }
    public IReadOnlyList<int> Ports { get; init; } = [];
    public IReadOnlyList<string> Urls { get; init; } = [];
    public bool Exposed { get; init; }
    public ProtectedHostConfig? Guard { get; init; }
    public bool Protected => Guard is not null;

    /// <summary>True when the host belongs to a catalog project.</summary>
    public bool Listed { get; init; }
    public CatalogEntry? Entry { get; init; }
    public string? Profile { get; init; }
    public required Launcher Launcher { get; init; }
    public RedactedText CommandLine { get; init; }
    public DateTime? Started { get; init; }
    public long MemoryMb { get; init; }
    public int Threads { get; init; }
    public int Handles { get; init; }
    public TimeSpan? CpuTime { get; init; }

    /// <summary>The address to show and open: https first. The health check may replace it with the one that answered.</summary>
    public string? Url { get; set; }
    public HostStatus Status { get; set; }
    public HealthResult? Health { get; set; }

    public TimeSpan? Uptime(DateTime now) => Started is { } s ? now - s : null;
}
