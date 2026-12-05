using System.Text.RegularExpressions;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Io;
using OriHosts.Net;
using OriHosts.Platform;
using OriHosts.Security;
using OriHosts.State;

namespace OriHosts.Discovery;

/// <summary>Everything discovery looks at, taken at one moment.</summary>
public sealed record DiscoveryInput(
    UserConfig Config,
    IReadOnlyDictionary<int, ProcessInfo> Processes,
    IReadOnlyList<Listener> Listeners,
    IReadOnlyList<CatalogEntry> Catalog,
    IReadOnlyList<RunState> Started)
{
    /// <summary>The tool's own folder: its processes are never hosts.</summary>
    public string? SelfDirectory { get; init; }
}

/// <summary>
/// Finds the running hosts from the process table alone. Nothing is remembered between calls, so the answer is
/// right however a host was started.
/// </summary>
public sealed partial class HostDiscovery
{
    private readonly DotNetAppIdentifier _identifier;

    public HostDiscovery(DotNetAppIdentifier? identifier = null) => _identifier = identifier ?? new DotNetAppIdentifier();

    /// <summary>
    /// The .NET apps running under the roots or protected; with <paramref name="all"/>, also every other one that listens.
    /// </summary>
    public IReadOnlyList<RunningHost> Discover(DiscoveryInput input, bool all = false)
    {
        UserConfig config = input.Config;
        var ignore = config.Ignore.Select(p => new Regex(p, RegexOptions.IgnoreCase)).ToList();
        var roots = config.Roots
            .Concat(input.Started.Select(s => s.Project is null ? s.WorkingDirectory : Path.GetDirectoryName(s.Project)!))
            // a repository with an orihosts.json is managed, wherever it is
            .Concat(input.Catalog.Where(e => e.Settings is not null).Select(e => Path.GetDirectoryName(e.Settings!.ConfigFile)!))
            .ToList();
        ILookup<int, Listener> listeners = input.Listeners.ToLookup(l => l.Pid);
        var hosts = new List<RunningHost>();

        foreach (ProcessInfo process in input.Processes.Values) {
            string? app = _identifier.AppPath(process);
            if (app is null || (input.SelfDirectory is not null && PathUtil.IsUnder(app, input.SelfDirectory))) {
                continue;
            }

            // Another copy of the tool (a dashboard from another build or install) is not a host either.
            if (string.Equals(Path.GetFileNameWithoutExtension(app), "orihosts", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            var ports = listeners[process.Pid].ToList();
            ProtectedHostConfig? guard = FindProtected(config, app, ports);
            bool underRoot = roots.Any(r => PathUtil.IsUnder(app, r));
            if (!underRoot && guard is null && !(all && ports.Count > 0)) {
                continue;
            }

            if (guard is null && ignore.Any(r => r.IsMatch(process.RawCommandLine ?? "") || r.IsMatch(app))) {
                continue;
            }

            hosts.Add(Describe(process, app, ports, guard, input));
        }

        return [.. hosts.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Pid)];
    }

    /// <summary>The command line of any process in the snapshot, masked for showing.</summary>
    public static RedactedText CommandLineOf(DiscoveryInput input, int pid) =>
        Redactor.Redact(input.Processes.TryGetValue(pid, out ProcessInfo? process) ? process.RawCommandLine : null);

    public static ProtectedHostConfig? FindProtected(UserConfig config, string app, IReadOnlyList<Listener> ports)
    {
        foreach (ProtectedHostConfig guard in config.Protected) {
            if (!string.IsNullOrWhiteSpace(guard.Path) && PathUtil.IsUnder(app, guard.Path)) {
                return guard;
            }

            if (guard.Ports.Count > 0 && ports.Any(p => guard.Ports.Contains(p.Port))) {
                return guard;
            }
        }

        return null;
    }

    private static RunningHost Describe(
        ProcessInfo process,
        string app,
        List<Listener> ports,
        ProtectedHostConfig? guard,
        DiscoveryInput input)
    {
        var portNumbers = ports.Select(p => p.Port).Distinct().Order().ToList();
        string name = Path.GetFileNameWithoutExtension(app);
        HostKind kind = HostKind.Published;
        bool listed = false;

        InstanceConfig? instance = input.Config.Instances.FirstOrDefault(i =>
            i.Ports.Any(portNumbers.Contains) && (string.IsNullOrWhiteSpace(i.Project) || PathUtil.IsUnder(app, i.Project)));

        // A worktree copy first: a project at the root of its repository holds its own worktrees, so the catalog
        // alone would take a copy for the main checkout.
        CatalogEntry? entry;
        if (WorktreeLocation.TryParse(app, out string repo, out string tree, out _)) {
            entry = WorktreeEntry(app, repo, tree, input);
            kind = HostKind.Worktree;
            name = entry?.Name ?? $"{name}@{tree}";
            listed = entry is not null;
        }
        else {
            // The deepest catalog project the app runs from; failing that, a project the tool started by path.
            entry = Deepest(input.Catalog.Where(e => e.Worktree is null), app);
            if (entry is null) {
                RunState? state = input.Started.FirstOrDefault(s =>
                    s.Project is not null && PathUtil.IsUnder(app, Path.GetDirectoryName(s.Project)!));
                if (state is not null && File.Exists(state.Project)) {
                    entry = ProjectReader.Read(state.Project!) with { Name = state.Name };
                }
            }

            if (entry is not null) {
                kind = HostKind.Dev;
                name = entry.Name;
                listed = true;
            }
        }

        LaunchProfile? profile = entry?.Profiles.FirstOrDefault(p =>
            p.Urls.Any(u => UrlPorts.PortOf(u) is { } port && portNumbers.Contains(port)));
        IReadOnlyList<string> urls = profile is null ?
            [] :
            [.. profile.Urls.Where(u => UrlPorts.PortOf(u) is { } port && portNumbers.Contains(port))];

        if (instance is not null) {
            name = instance.Name;
            kind = HostKind.Instance;
        }

        if (guard is not null) {
            name = guard.Name;
            kind = HostKind.Protected;
            if (guard.Urls.Count > 0) {
                urls = guard.Urls;
            }
        }

        return new RunningHost {
            Name = name,
            Pid = process.Pid,
            Kind = kind,
            App = app,
            Ports = portNumbers,
            Urls = urls,
            Url = urls.OrderBy(u => u.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault(),
            Exposed = ports.Any(p => p.IsExposed),
            Guard = guard,
            Listed = listed,
            Entry = entry,
            Profile = profile?.Name,
            Launcher = DotNetAppIdentifier.FindLauncher(process, input.Processes),
            CommandLine = Redactor.Redact(process.RawCommandLine),
            Started = process.Started,
            MemoryMb = (long)Math.Round(process.WorkingSetBytes / 1048576.0),
            Threads = process.Threads,
            Handles = process.Handles,
            CpuTime = process.CpuTime,
        };
    }

    private static CatalogEntry? Deepest(IEnumerable<CatalogEntry> entries, string path) =>
        entries.Where(e => PathUtil.IsUnder(path, e.ProjectDir)).OrderByDescending(e => e.ProjectDir.Length).FirstOrDefault();

    /// <summary>
    /// The project a worktree app runs from, as an entry of its own: its own project file and launch settings, named
    /// after the same project in the main checkout (name@tree), with that project's settings when it has none of its
    /// own. A host the tool started keeps the name its record was saved under.
    /// </summary>
    private static CatalogEntry? WorktreeEntry(string app, string repo, string tree, DiscoveryInput input)
    {
        CatalogEntry? counterpart = Deepest(input.Catalog.Where(e => e.Worktree is null), WorktreeLocation.MapToMain(app)!);
        RunState? state = input.Started
            .Where(s => !s.Exited && s.Project is not null && PathUtil.IsUnder(app, Path.GetDirectoryName(s.Project)!))
            .Where(s => WorktreeLocation.TryParse(s.Project!, out string r, out string t, out _) &&
                PathUtil.SamePath(r, repo) &&
                string.Equals(t, tree, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Project!.Length)
            .FirstOrDefault();

        // The catalog knows the copy when the command runs inside its tree; else it is read from the tree.
        CatalogEntry? entry = Deepest(input.Catalog.Where(e => e.Worktree is not null), app);
        if (entry is null && counterpart is not null) {
            string projectFile = WorktreeLocation.MapToTree(counterpart.ProjectFile, repo, tree);
            CatalogEntry copy = File.Exists(projectFile) ?
                ProjectReader.Read(projectFile) :
                counterpart with {
                    ProjectFile = projectFile,
                    ProjectDir = WorktreeLocation.MapToTree(counterpart.ProjectDir, repo, tree),
                    Repo = PathUtil.Normalize(WorktreeLocation.Root(repo, tree)),
                    Worktree = tree,
                    Settings = null,
                };
            entry = copy with { Name = CatalogScanner.WorktreeName(copy, [.. input.Catalog]) };
        }

        if (entry is null && state is not null && File.Exists(state.Project)) {
            CatalogEntry read = ProjectReader.Read(state.Project!);
            entry = read with { Name = CatalogScanner.WorktreeName(read, [.. input.Catalog]) };
        }

        return entry is null ?
            null :
            entry with {
                Name = state?.Name ?? entry.Name,
                Settings = entry.Settings ?? counterpart?.Settings,
            };
    }
}
