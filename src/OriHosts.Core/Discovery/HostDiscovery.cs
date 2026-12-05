using System.Text.RegularExpressions;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Io;
using OriHosts.Launch;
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
        IReadOnlyList<RunState> live = LiveStates(input);
        var withApp = new HashSet<RunState>();
        var apps = new List<(ProcessInfo Process, string App, RunState? State, int Depth)>();

        foreach (ProcessInfo process in input.Processes.Values) {
            string? app = _identifier.AppPath(process);
            if (app is null || (input.SelfDirectory is not null && PathUtil.IsUnder(app, input.SelfDirectory))) {
                continue;
            }

            // Another copy of the tool (a dashboard from another build or install) is not a host either.
            if (string.Equals(Path.GetFileNameWithoutExtension(app), "orihosts", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            // The record of the run it belongs to, when this tool started it.
            RunState? state = StateOf(process, live, input.Processes, out int depth);
            apps.Add((process, app, state, depth));
        }

        // A run's app is the .NET app nearest to the dotnet run or watch its supervisor started. Another one further
        // down (a helper process the app started, a second project) is never the app and does not carry the run: it
        // is described as any process this tool did not start, by the catalog or by its own file name.
        var runApps = apps
            .Where(a => a.State is not null)
            .GroupBy(a => a.State!)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.Depth).ThenBy(a => a.Process.Started).First().Process.Pid);

        foreach ((ProcessInfo process, string app, RunState? under, _) in apps) {
            RunState? state = under is not null && runApps[under] == process.Pid ? under : null;
            if (state is not null) {
                withApp.Add(state);   // its app has come, whether listed or not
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

            hosts.Add(Describe(process, app, ports, guard, input, state));
        }

        // A host this tool started whose app has not come yet (or, under watch, has gone): building, or waiting.
        hosts.AddRange(live.Where(s => !withApp.Contains(s)).Select(s => Pending(s, input)));

        return [.. hosts.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Pid)];
    }

    /// <summary>
    /// The records of runs that go on: not ended, with their supervisor and the dotnet run or watch it started (its
    /// child) both running. A pid given to another process since is told apart by its parent and its start time.
    /// </summary>
    private static IReadOnlyList<RunState> LiveStates(DiscoveryInput input) =>
        [.. input.Started.Where(s =>
            !s.Exited &&
            s.ChildPid > 0 &&
            input.Processes.TryGetValue(s.SupervisorPid, out ProcessInfo? supervisor) &&
            input.Processes.TryGetValue(s.ChildPid, out ProcessInfo? child) &&
            child.ParentPid == s.SupervisorPid &&
            !(supervisor.Started > child.Started))];

    /// <summary>
    /// The live record whose child is the process itself or above it, and how many steps above (0 for the child
    /// itself); null for a process this tool did not start.
    /// </summary>
    private static RunState? StateOf(
        ProcessInfo process,
        IReadOnlyList<RunState> live,
        IReadOnlyDictionary<int, ProcessInfo> processes,
        out int depth)
    {
        depth = 0;
        if (live.Count == 0) {
            return null;
        }

        ProcessInfo current = process;
        for (; depth < 8; depth++) {
            if (live.FirstOrDefault(s => s.ChildPid == current.Pid) is { } state) {
                return state;
            }

            // A parent that started after its child is a different process that reused the pid.
            if (!processes.TryGetValue(current.ParentPid, out ProcessInfo? parent) || parent.Started > current.Started) {
                return null;
            }

            current = parent;
        }

        return null;
    }

    /// <summary>
    /// The watch phase of a running app, from its record; null without watch. A record that says building (or waiting)
    /// from before the app started is out of date: the app is what that build made. A record with no phase (from an
    /// older supervisor) says the app runs.
    /// </summary>
    private static string? PhaseOf(RunState state, DateTime? appStarted)
    {
        if (!state.Watch) {
            return null;
        }

        string phase = state.Phase ?? WatchPhase.Running;
        bool stale = phase is WatchPhase.Building or WatchPhase.Waiting &&
            appStarted is { } started &&
            state.PhaseAt is { } at &&
            started.ToUniversalTime() > at.UtcDateTime;   // in UTC: a change of the clock moves neither
        return stale ? WatchPhase.Running : phase;
    }

    /// <summary>
    /// A host this tool started that has no app: described from its record and the dotnet run or watch its supervisor
    /// started, whose pid it takes. A record with no phase (an older supervisor) reads as building, never as failed.
    /// </summary>
    private static RunningHost Pending(RunState state, DiscoveryInput input)
    {
        ProcessInfo child = input.Processes[state.ChildPid];
        ProtectedHostConfig? guard = state.Project is null ?
            input.Config.Protected.FirstOrDefault(p => string.Equals(p.Name, state.Name, StringComparison.OrdinalIgnoreCase)) :
            null;
        HostKind kind = guard is not null ? HostKind.Protected : HostKind.Dev;
        CatalogEntry? entry = null;
        if (state.Project is { } project) {
            if (WorktreeLocation.TryParse(project, out string repo, out string tree, out _)) {
                kind = HostKind.Worktree;
                entry = WorktreeEntry(project, repo, tree, input);
            }
            else {
                entry = input.Catalog.FirstOrDefault(e => PathUtil.SamePath(e.ProjectFile, project)) ??
                    (File.Exists(project) ? ProjectReader.Read(project) with { Name = state.Name } : null);
            }
        }

        string? phase = state.Watch ? state.Phase ?? WatchPhase.Building : null;
        return new RunningHost {
            Name = state.Name,
            Pid = child.Pid,
            Kind = kind,
            App = state.Project ?? state.WorkingDirectory,
            Guard = guard,
            Listed = entry is not null,
            Entry = entry,
            Profile = state.Profile,
            Launcher = new Launcher(null, DotNetAppIdentifier.LauncherKind(child) ?? Path.GetFileNameWithoutExtension(child.Name)),
            CommandLine = Redactor.Redact(child.RawCommandLine),
            Started = child.Started,
            MemoryMb = (long)Math.Round(child.WorkingSetBytes / 1048576.0),
            Threads = child.Threads,
            Handles = child.Handles,
            CpuTime = child.CpuTime,
            Pending = true,
            SupervisorPid = state.SupervisorPid,
            Run = state,
            WatchPhase = phase,
            Status = phase switch {
                WatchPhase.BuildFailed => HostStatus.BuildFailed,
                WatchPhase.Waiting => HostStatus.Waiting,
                _ => HostStatus.Building,
            },
        };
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
        DiscoveryInput input,
        RunState? run)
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

        // A host this tool started keeps the name it was started under, as its record and logs do, when the catalog
        // names its project otherwise since (a root added or taken away). The entry keeps the catalog's name, which
        // finds the host too.
        if (run is not null && kind is HostKind.Dev or HostKind.Worktree) {
            name = run.Name;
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
            SupervisorPid = run?.SupervisorPid,
            Run = run,
            WatchPhase = run is null ? null : PhaseOf(run, process.Started),
            LastBuildFailed = run is { Watch: true, LastBuildFailed: true },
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
