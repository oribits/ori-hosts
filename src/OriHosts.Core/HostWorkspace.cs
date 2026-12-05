using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Health;
using OriHosts.Io;
using OriHosts.Naming;
using OriHosts.Platform;
using OriHosts.State;
using OriHosts.Tools;

namespace OriHosts;

/// <summary>A name that matched nothing, or too much.</summary>
/// <summary>What was asked for cannot be acted on as written: a name that fits several, a command that does not exist.</summary>
public sealed class UsageException : Exception
{
    public UsageException(string message) : base(message) { }
}

public sealed class HostNotFoundException : Exception
{
    public HostNotFoundException(string message) : base(message) { }
}

/// <summary>
/// The services every command needs, wired once: config, catalog, the process and port inspectors, state and health.
/// </summary>
public sealed class HostWorkspace : IDisposable
{
    private readonly HttpHealthProbe _ownedProbe = new();
    private UserConfig? _config;

    public HostWorkspace(
        AppPaths paths,
        IProcessInspector processes,
        IPortInspector ports,
        ICommandRunner runner,
        IProcessKiller killer,
        string? currentDirectory = null)
    {
        Paths = paths;
        Processes = processes;
        Ports = ports;
        Runner = runner;
        Killer = killer;
        CurrentDirectory = currentDirectory;
        Catalog = new CatalogStore(paths.CatalogFile, currentDirectory);
        States = new RunStateStore(paths.StateDir);
        Probe = _ownedProbe;
    }

    public static HostWorkspace Create() => new(
        AppPaths.Resolve(),
        PlatformServices.ProcessInspector(),
        PlatformServices.PortInspector(),
        new CommandRunner(),
        new ProcessKiller(),
        Environment.CurrentDirectory) {
            SelfDirectory = AppContext.BaseDirectory,
    };

    public AppPaths Paths { get; }
    public IProcessInspector Processes { get; }
    public IPortInspector Ports { get; }
    public ICommandRunner Runner { get; }
    public IProcessKiller Killer { get; }
    public CatalogStore Catalog { get; }
    public RunStateStore States { get; }
    public IHealthProbe Probe { get; init; }

    /// <summary>Reads a variable of the environment the command runs in; tests replace it.</summary>
    public Func<string, string?> EnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;
    public HostDiscovery Discovery { get; } = new();

    /// <summary>The tool's own folder, so it never lists itself. Tests leave it null.</summary>
    public string? SelfDirectory { get; init; }

    public UserConfig Config => _config ??= UserConfigLoader.Load(Paths.UserConfigFile);

    public IReadOnlyList<CatalogEntry> Entries => Catalog.Get(Config).Entries;

    /// <summary>Every name a person may type: catalog projects, protected hosts and instances.</summary>
    public IReadOnlyList<string> KnownNames() =>
        [.. Entries.Select(e => e.Name)
            .Concat(Config.Protected.Select(p => p.Name))
            .Concat(Config.Instances.Select(i => i.Name))
            .Where(n => !string.IsNullOrEmpty(n))];

    public DiscoveryInput TakeSnapshot() =>
        new(Config, Processes.Snapshot(), Ports.Listeners(), Entries, States.All()) { SelfDirectory = SelfDirectory };

    /// <summary>The running hosts, optionally narrowed to a name, with their health unless told otherwise.</summary>
    public async Task<IReadOnlyList<RunningHost>> RunningAsync(
        string? name = null,
        bool all = false,
        bool health = true,
        CancellationToken cancellation = default)
    {
        IReadOnlyList<RunningHost> hosts = Discovery.Discover(TakeSnapshot(), all);
        if (!string.IsNullOrEmpty(name)) {
            hosts = SelectRunning(hosts, name);
        }

        if (health && hosts.Count > 0) {
            await Probe.CheckAsync(hosts, TimeSpan.FromMilliseconds(Config.Health.TimeoutMs), cancellation).ConfigureAwait(false);
        }

        return hosts;
    }

    /// <summary>One look at the whole machine for the doctor: every .NET app that listens, with its health.</summary>
    public async Task<DoctorContext> ExamineAsync(CancellationToken cancellation = default)
    {
        DiscoveryInput snapshot = TakeSnapshot();
        IReadOnlyList<RunningHost> hosts = Discovery.Discover(snapshot, all: true);
        var managed = Discovery.Discover(snapshot).Select(h => h.Pid).ToHashSet();
        await Probe.CheckAsync(hosts, TimeSpan.FromMilliseconds(Config.Health.TimeoutMs), cancellation).ConfigureAwait(false);
        return new DoctorContext(
            Config,
            Catalog.Get(Config),
            hosts,
            snapshot.Processes,
            snapshot.Listeners,
            snapshot.Started,
            Runner,
            Killer,
            DateTime.Now) { ManagedPids = managed };
    }

    /// <summary>Names for completion, from what is already on disk: never scans, never looks at processes.</summary>
    public IReadOnlyList<string> NamesWithoutScanning() =>
        [.. (Catalog.Peek(Config)?.Entries.SelectMany(e => e.Settings is null ? [e.Name] : new[] { e.Name, e.Settings.Key }) ?? [])
            .Concat(Config.Protected.Select(p => p.Name))
            .Concat(Config.Instances.Select(i => i.Name))];

    /// <summary>Where the command runs; null in tests that have no folder of their own.</summary>
    public string? CurrentDirectory { get; }

    /// <summary>The repository file the command runs inside: the nearest orihosts.json at or above the current folder.</summary>
    public RepoView? CurrentRepo =>
        CurrentDirectory is null ?
            null :
            Catalog.Get(Config).Repos
                .Where(r => PathUtil.IsSameOrUnder(CurrentDirectory, r.Root))
                .OrderByDescending(r => r.Root.Length)
                .FirstOrDefault();

    /// <summary>The hosts a repository file defines, in the file's order.</summary>
    public IReadOnlyList<CatalogEntry> HostsOf(RepoView repo) =>
        repo.Config is null ?
            [] :
            [.. repo.Config.Hosts.Keys
                .Select(key => Entries.FirstOrDefault(e =>
                    e.Settings is { } s && s.Key == key && PathUtil.SamePath(s.ConfigFile, repo.File)))
                .OfType<CatalogEntry>()];

    /// <summary>Inside a repository, a host's short name from its orihosts.json means that host; null otherwise.</summary>
    private CatalogEntry? ByShortName(string name) =>
        CurrentRepo is { } repo ?
            HostsOf(repo).FirstOrDefault(e => string.Equals(e.Settings!.Key, name, StringComparison.OrdinalIgnoreCase)) :
            null;

    public IReadOnlyList<RunningHost> SelectRunning(IEnumerable<RunningHost> hosts, string name) =>
        NameMatcher.Select(hosts, ByShortName(name)?.Name ?? name, h => h.Name, KnownNames(), h => h.Entry?.Name);

    /// <summary>
    /// The hosts a name means when one host is wanted: a host with exactly that name wins over its worktree copies
    /// (name@tree) and what else belongs to it, so "shop" means shop while shop@fix-cart runs. Without such a host,
    /// the same as <see cref="SelectRunning"/>.
    /// </summary>
    public IReadOnlyList<RunningHost> SelectOneRunning(IEnumerable<RunningHost> hosts, string name)
    {
        IReadOnlyList<RunningHost> found = SelectRunning(hosts, name);
        string wanted = ByShortName(name)?.Name ?? name;
        var exact = found.Where(h => string.Equals(h.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count > 0 ? exact : found;
    }

    /// <summary>
    /// The names a typed name means among these, picked as <see cref="SelectRunning"/> picks hosts: a short name of this
    /// repository's file, then the whole name, its start or a part of it. For runs that are not hosts yet.
    /// </summary>
    public IReadOnlyList<string> SelectNames(IEnumerable<string> names, string name) =>
        NameMatcher.Select(names, ByShortName(name)?.Name ?? name, n => n, KnownNames());

    /// <summary>
    /// The record of the run started under this very name, while it is kept: running, or ended and not yet cleared by
    /// the next start, stop or tidy. Null for any other name.
    /// </summary>
    public RunState? RecordNamed(string name) =>
        States.Get(RunStateStore.IdFor(name)) is { } state && string.Equals(state.Name, name, StringComparison.OrdinalIgnoreCase) ?
            state :
            null;

    public IReadOnlyList<CatalogEntry> FindEntries(string name) =>
        ByShortName(name) is { } here ? [here] : NameMatcher.Select(Entries, name, e => e.Name);

    /// <summary>
    /// The one project a name or path means. A path may be a project file or a folder holding one, in or out of the catalog.
    /// </summary>
    public CatalogEntry ResolveEntry(string nameOrPath)
    {
        // A plain word is a name first: a folder that happens to be called the same must not shadow the host.
        bool plainWord = nameOrPath.IndexOfAny(['/', '\\', ':']) < 0 && nameOrPath is not ("." or "..") && !File.Exists(nameOrPath);
        if (plainWord && FindEntries(nameOrPath) is { Count: > 0 } named) {
            return named.Count == 1 ?
                named[0] :
                throw new UsageException(
                    $"'{nameOrPath}' matches several projects: {string.Join(", ", named.Select(f => f.Name))}. Be more specific.");
        }

        if (File.Exists(nameOrPath) || Directory.Exists(nameOrPath)) {
            string file = File.Exists(nameOrPath) ?
                Path.GetFullPath(nameOrPath) :
                ProjectReader.ProjectFilesIn(nameOrPath) is [var first, ..] ?
                    first :
                    throw new HostNotFoundException($"No project file in {nameOrPath}.");
            CatalogEntry? known = Entries.FirstOrDefault(e => PathUtil.SamePath(e.ProjectFile, file));
            if (known is not null) {
                return known;
            }

            // Out of the catalog: by its project's name, or as a worktree copy of a project the catalog knows.
            CatalogEntry entry = ProjectReader.Read(file);
            return entry with { Name = entry.Worktree is null ? entry.Project : CatalogScanner.WorktreeName(entry, [.. Entries]) };
        }

        IReadOnlyList<CatalogEntry> found = FindEntries(nameOrPath);
        return found.Count switch {
            0 => throw NothingMatches(nameOrPath),
            1 => found[0],
            _ => throw new UsageException(
                $"'{nameOrPath}' matches several projects: {string.Join(", ", found.Select(f => f.Name))}. Be more specific."),
        };
    }

    /// <summary>A name nothing answers to. A repository file that cannot be read is the likely reason, so it is named.</summary>
    private Exception NothingMatches(string name)
    {
        if (CurrentRepo is { Problems: [var problem, ..] }) {
            return new ConfigException($"No host is named '{name}': this repository's orihosts.json cannot be used. {problem}");
        }

        return new HostNotFoundException(
            $"No project in the catalog matches '{name}'. Try 'orihosts catalog', or 'orihosts scan' if it is new.");
    }

    /// <summary>
    /// A protected host named in full. Part of a name never picks one ("shop" is not "shop-prod", "web" is not
    /// "web-copy"), and a catalog project or a host of this repository with that very name comes first.
    /// </summary>
    public ProtectedHostConfig? FindProtectedByName(string name)
    {
        if (ByShortName(name) is not null || Entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))) {
            return null;
        }

        return Config.Protected.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose() => _ownedProbe.Dispose();
}
