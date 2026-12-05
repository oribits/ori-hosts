using System.Text.Json.Serialization;
using OriHosts.Config;

namespace OriHosts.Catalog;

/// <summary>One launch profile of a project that runs the project itself.</summary>
public sealed record LaunchProfile(string Name, IReadOnlyList<string> Urls, string? Environment);

/// <summary>What a repository's orihosts.json says about a host, with the file's defaults already applied.</summary>
public sealed record HostSettings
{
    /// <summary>The host's short name in its file.</summary>
    public required string Key { get; init; }

    public required string ConfigFile { get; init; }

    public string? Profile { get; init; }

    public bool Watch { get; init; }

    /// <summary>Environment variables as written: ${NAME} is filled in when the host starts.</summary>
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();

    /// <summary>True when the host is healthy while its process runs, with nothing to request.</summary>
    public bool ProcessHealth { get; init; }

    public string? HealthPath { get; init; }

    public int? HealthTimeoutMs { get; init; }

    /// <summary>The short names of the hosts in the same file that must be up first.</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = [];

    public RepoEf? Ef { get; init; }
}

/// <summary>A project that can be started: what the scan found on disk, plus what its repository's file adds.</summary>
public sealed record CatalogEntry
{
    /// <summary>The name used on the command line; set once all entries are known.</summary>
    public string Name { get; init; } = "";

    /// <summary>The project file name without its extension.</summary>
    public required string Project { get; init; }

    public required string ProjectFile { get; init; }

    public required string ProjectDir { get; init; }

    public required string Repo { get; init; }

    public required string RepoName { get; init; }

    /// <summary>
    /// The tree's name when the project is a worktree copy (&lt;repo&gt;\.claude\worktrees\&lt;tree&gt;); null in the main
    /// checkout. Repo is then the tree's folder and RepoName the main checkout's name.
    /// </summary>
    public string? Worktree { get; init; }

    public string Framework { get; init; } = "";

    public IReadOnlyList<LaunchProfile> Profiles { get; init; } = [];

    public IReadOnlyList<int> Ports { get; init; } = [];

    /// <summary>Null for a project found by the scan alone. Read fresh from orihosts.json each time, never cached.</summary>
    [JsonIgnore]
    public HostSettings? Settings { get; init; }
}

/// <summary>A repository's orihosts.json as last read: its content, or why it could not be used.</summary>
public sealed record RepoView(string File, string Root, RepoConfig? Config, IReadOnlyList<string> Problems);

/// <summary>The catalog: the cached scan, with every repository file laid over it.</summary>
public sealed record CatalogSnapshot(DateTimeOffset ScannedAt, IReadOnlyList<CatalogEntry> Entries)
{
    /// <summary>The orihosts.json files the scan found.</summary>
    public IReadOnlyList<string> RepoFiles { get; init; } = [];

    /// <summary>The roots that were scanned; null in a cache written before this was recorded.</summary>
    public IReadOnlyList<string>? Roots { get; init; }

    [JsonIgnore]
    public IReadOnlyList<RepoView> Repos { get; init; } = [];
}
