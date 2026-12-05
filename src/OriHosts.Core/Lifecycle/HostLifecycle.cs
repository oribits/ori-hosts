using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Guards.Orchard;
using OriHosts.Io;
using OriHosts.Launch;
using OriHosts.Net;
using OriHosts.Platform;
using OriHosts.Ports;
using OriHosts.State;

namespace OriHosts.Lifecycle;

/// <summary>A start, stop or clean the tool will not do: the host is protected, a port is taken, a guard said no.</summary>
public sealed class HostRefusedException : Exception
{
    public HostRefusedException(string message) : base(message) { }

    /// <summary>The port a start was refused for, when it was refused for a port.</summary>
    public int? Port { get; init; }

    public int? HolderPid { get; init; }

    /// <summary>The host that holds the port, or else its process's name.</summary>
    public string? HolderName { get; init; }

    /// <summary>The holder's kind (dev, worktree…) when it is a host.</summary>
    public string? HolderKind { get; init; }

    /// <summary>What to do about it, when there is more to say than the message.</summary>
    public string? Hint { get; init; }
}

public sealed record StartOptions
{
    public string? LaunchProfile { get; init; }
    /// <summary>Null means whatever the host's orihosts.json says (else no watch).</summary>
    public bool? Watch { get; init; }
    public bool NoBuild { get; init; }
    public bool Open { get; init; }
    public bool Force { get; init; }
}

/// <summary>What a start would do: run a plan, or nothing because the host is already running.</summary>
public sealed record StartPreparation(LaunchPlan? Plan, IReadOnlyList<RunningHost> AlreadyRunning, bool Protected, bool ExpectsPort);

public sealed record Launched(LaunchPlan Plan, int SupervisorPid, DateTime Since, bool ExpectsPort);

/// <summary>
/// The host to wait for: the app of its project (or, with no project, one run from its folder), started at or after
/// <paramref name="Since"/> when that is given. With a supervisor, the app under that supervisor; and while the
/// supervisor runs and no app has come, the host is still on its way.
/// </summary>
public sealed record WaitTarget(string Name, string Directory, string? Project, DateTime? Since, int? SupervisorPid, bool ExpectsPort)
{
    public static WaitTarget From(Launched launched) => new(
        launched.Plan.Name,
        launched.Plan.WorkingDirectory,
        launched.Plan.Project,
        launched.Since,
        launched.SupervisorPid,
        launched.ExpectsPort);
}

/// <summary>
/// How long to wait, and what counts as ready. Without <paramref name="Healthy"/> any HTTP answer will do; with it, only
/// an answer below 500 (as <see cref="HostStatus.Up"/> means everywhere), and a 5xx at the limit is unhealthy.
/// </summary>
public sealed record WaitOptions(TimeSpan Limit, bool Healthy = false);

public enum StartupOutcome
{
    /// <summary>It answers HTTP.</summary>
    Up,

    /// <summary>Its process runs; it has no address to ask.</summary>
    Running,

    /// <summary>It ended before it started; under watch, its app ended and watch waits for a change.</summary>
    Failed,

    /// <summary>Time ran out; it keeps going.</summary>
    StillStarting,

    /// <summary>Under dotnet watch, the code did not build: watch waits for a fix.</summary>
    BuildFailed,

    /// <summary>Asked to be healthy, it answered only with server errors (5xx) until time ran out.</summary>
    Unhealthy,
}

public sealed record StartupResult(StartupOutcome Outcome, RunningHost? Host, string Phase, TimeSpan Elapsed)
{
    /// <summary>
    /// Under dotnet watch: a file saved after the last change watch took in, which watch did not react to in time
    /// (<see cref="SourceChanges.NoticeTime"/>). What the host does may be from before it. Null when there is none.
    /// </summary>
    public string? NotTakenIn { get; init; }
}

/// <summary>How this tool is run again as a supervisor: the program, and the arguments that come before its own.</summary>
public sealed record SelfCommand(string File, IReadOnlyList<string> Arguments);

/// <summary>Starts and stops hosts.</summary>
public sealed class HostLifecycle
{
    public const string SupervisorCommandName = "__run";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(1500);

    // While dotnet watch is at a change (or has yet to see one) and the app answers: it is about to be done.
    private static readonly TimeSpan QuickPoll = TimeSpan.FromMilliseconds(400);

    private readonly HostWorkspace _workspace;
    private readonly IDetachedSpawner _spawner;
    private readonly SelfCommand _self;

    public HostLifecycle(HostWorkspace workspace, IDetachedSpawner spawner, SelfCommand self)
    {
        _workspace = workspace;
        _spawner = spawner;
        _self = self;
    }

    /// <summary>The clock a wait counts its time and makes its pauses by.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// Works out what starting a name means and checks it may go ahead. Changes nothing, so a dry run can stop here.
    /// </summary>
    public StartPreparation Prepare(string name, StartOptions options)
    {
        ProtectedHostConfig? guard = _workspace.FindProtectedByName(name);
        return guard is null ? Prepare(_workspace.ResolveEntry(name), options) : PrepareProtected(guard, options);
    }

    /// <summary>
    /// The same for a project already found. What the command line says wins over the host's orihosts.json, which
    /// wins over the first launch profile.
    /// </summary>
    public StartPreparation Prepare(CatalogEntry entry, StartOptions options)
    {
        if (!File.Exists(entry.ProjectFile)) {
            throw new HostNotFoundException(
                $"{entry.Name}: {entry.ProjectFile} is no longer there. 'orihosts scan' brings the catalog up to date.");
        }

        HostSettings? settings = entry.Settings;
        string? profileName = options.LaunchProfile ?? settings?.Profile;
        bool watch = options.Watch ?? settings?.Watch ?? false;
        LaunchProfile? profile = profileName is null ?
            entry.Profiles.FirstOrDefault() :
            entry.Profiles.FirstOrDefault(p => string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase)) ??
            throw new HostNotFoundException(
                $"{entry.Name} has no launch profile '{profileName}'. It has: {string.Join(", ", entry.Profiles.Select(p => p.Name))}.");
        bool expectsPort = settings?.ProcessHealth != true;
        DiscoveryInput snapshot = _workspace.TakeSnapshot();
        IReadOnlyList<int> wanted = UrlPorts.PortsOf(profile?.Urls ?? []);
        // A run still on its way (pending) is not running yet: the record check below refuses a second start of it.
        var same = _workspace.Discovery.Discover(snapshot)
            .Where(h => h.Kind is HostKind.Dev or HostKind.Worktree &&
                h.Entry is not null &&
                PathUtil.SamePath(h.Entry.ProjectFile, entry.ProjectFile))
            .Where(h => !h.Pending && (wanted.Count == 0 || h.Ports.Any(wanted.Contains)))
            .ToList();
        if (same.Count > 0) {
            return new StartPreparation(null, same, Protected: false, expectsPort && wanted.Count > 0);
        }

        // A project inside a protected folder is protected, whatever name it was started by.
        ProtectedHostConfig? containing = _workspace.Config.Protected.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(entry.ProjectDir, p.Path!));
        if (containing is not null && !options.Force) {
            throw new HostRefusedException(
                $"{entry.Name} is inside protected {containing.Name}: add --force to start it anyway. {containing.Note}".TrimEnd());
        }

        // --force lifts the protection, never the guards, whichever name the start was asked by.
        if (containing is not null) {
            EnsureGuardsPass(containing);
        }

        EnsurePortsFree(snapshot, wanted, entry);

        var arguments = new List<string>(watch ? ["watch", "--non-interactive", "run"] : ["run"]) { "--project", entry.ProjectFile };
        if (profile is not null) {
            arguments.AddRange(["--launch-profile", profile.Name]);
        }

        if (options.NoBuild) {
            arguments.Add("--no-build");
        }

        Dictionary<string, string> environment = EnvironmentInterpolation.Resolve(
            settings?.Env ?? new Dictionary<string, string>(),
            entry.Name,
            _workspace.EnvironmentVariable);
        if (!options.Open) {
            environment["DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER"] = "1";
        }

        LaunchPlan plan = NewPlan(entry.Name, DotnetLocator.Find(), arguments, entry.ProjectDir, environment) with {
            Project = entry.ProjectFile,
            Profile = profile?.Name,
            Watch = watch,
        };

        // One run per host: the record and the logs go by the host's name, so a second run (another profile, or
        // a start typed again while the first still builds) would take them from the first. Two names can make the
        // same file name too (shop/web and shop@web), and the second would take the first's. A run of the same
        // project under another name (started by path before the catalog named it) is that host too.
        bool Live(RunState s) => RunLiveness.Runs(s, _workspace.Killer.IsRunning, snapshot.Processes);
        RunState? current = _workspace.States.Get(plan.Id) is { } named && Live(named) ?
            named :
            _workspace.States.All().FirstOrDefault(s =>
                Live(s) && s.Project is { } project && PathUtil.SamePath(project, entry.ProjectFile));
        if (current is not null) {
            bool sameName = string.Equals(current.Name, entry.Name, StringComparison.OrdinalIgnoreCase);
            if (!sameName && current.Project is { } project && PathUtil.SamePath(project, entry.ProjectFile)) {
                throw new HostRefusedException(
                    $"{entry.Name} is already started by orihosts as {current.Name}, and is still building or running. " +
                    $"'orihosts stop {current.Name}' first, or 'orihosts restart {current.Name}'.");
            }

            if (!sameName) {
                throw new HostRefusedException(
                    $"{entry.Name} would share its record and logs ({plan.Id}) with {current.Name}, which orihosts started " +
                    $"and which still runs. 'orihosts stop {current.Name}' first, or start this one by another name.");
            }

            throw new HostRefusedException(
                $"{entry.Name} is already started by orihosts" +
                $"{(current.Profile is null ? "" : $" with profile {current.Profile}")} and is still building or running. " +
                $"'orihosts stop {entry.Name}' first, or 'orihosts restart {entry.Name}'.");
        }

        return new StartPreparation(plan, [], containing is not null, expectsPort && wanted.Count > 0);
    }

    private StartPreparation PrepareProtected(ProtectedHostConfig guard, StartOptions options)
    {
        // A protected host starts from its recipe in the config (start.exe in its folder, start.env). --force lifts
        // the protection, never the guards: a copy pointed at the wrong data must not serve.
        if (!options.Force) {
            throw new HostRefusedException($"{guard.Name} is protected: add --force to start it anyway. {guard.Note}".TrimEnd());
        }

        if (guard.Start is null || string.IsNullOrWhiteSpace(guard.Start.Exe) || string.IsNullOrWhiteSpace(guard.Path)) {
            throw new HostRefusedException($"{guard.Name} has no start recipe in the config (path and start.exe). {guard.Note}".TrimEnd());
        }

        DiscoveryInput snapshot = _workspace.TakeSnapshot();
        var running = _workspace.Discovery.Discover(snapshot).Where(h => h.Guard == guard).ToList();
        if (running.Count > 0) {
            return new StartPreparation(null, running, Protected: true, guard.Ports.Count > 0);
        }

        string exe = Path.Combine(guard.Path, guard.Start.Exe);
        if (!File.Exists(exe)) {
            throw new HostRefusedException($"{exe} is missing.");
        }

        EnsureGuardsPass(guard);
        EnsurePortsFree(snapshot, guard.Ports, null);
        LaunchPlan plan = NewPlan(guard.Name, exe, [], guard.Path, guard.Start.Env);
        return new StartPreparation(plan, [], Protected: true, guard.Ports.Count > 0);
    }

    /// <summary>
    /// Checks a protected host's guards. --force does not lift them, and what cannot be read counts as a failure:
    /// a tenant whose settings are missing or unreadable is on a database nobody can name.
    /// </summary>
    private static void EnsureGuardsPass(ProtectedHostConfig guard)
    {
        if (string.IsNullOrWhiteSpace(guard.Path)) {
            return;
        }

        foreach (GuardConfig? check in guard.Guards.Where(g => g.Type == UserConfigLoader.OrchardTenantsGuard)) {
            IReadOnlyList<DatabaseInfo> tenants = OrchardTenantReader.Read(guard.Path, out IReadOnlyList<string> unreadable);
            if (unreadable.Count > 0) {
                throw new HostRefusedException(
                    $"Not started: {guard.Name}'s tenants must be on {check.Database}, and the settings of " +
                    $"{string.Join(", ", unreadable)} are missing or cannot be read (App_Data/Sites/<tenant>/appsettings.json).");
            }

            if (tenants.Count == 0 || tenants.Any(t => !string.Equals(t.Database, check.Database, StringComparison.OrdinalIgnoreCase))) {
                string found = tenants.Count > 0 ?
                    string.Join(", ", tenants.Select(t => t.Database).Distinct(StringComparer.OrdinalIgnoreCase)) :
                    "nothing (the settings are missing, so it would install itself afresh)";
                throw new HostRefusedException(
                    $"Not started: {guard.Name}'s tenants must be on {check.Database}, and they are on {found}.");
            }

            if (check.Server is { Length: > 0 } server &&
                tenants.Any(t => !string.Equals(t.Server, server, StringComparison.OrdinalIgnoreCase))) {
                string found = string.Join(
                    ", ",
                    tenants.Select(t => t.Server ?? "no server named").Distinct(StringComparer.OrdinalIgnoreCase));
                throw new HostRefusedException(
                    $"Not started: {guard.Name}'s tenants must be on server {server}, and they are on {found}.");
            }
        }
    }

    private LaunchPlan NewPlan(
        string name,
        string file,
        IReadOnlyList<string> arguments,
        string directory,
        IReadOnlyDictionary<string, string> environment)
    {
        string id = RunStateStore.IdFor(name);
        return new LaunchPlan {
            Id = id,
            Name = name,
            File = file,
            Arguments = arguments,
            WorkingDirectory = directory,
            Environment = environment,
            Log = Path.Combine(_workspace.Paths.LogDir, id + ".log"),
            ErrorLog = Path.Combine(_workspace.Paths.LogDir, id + ".err.log"),
            StateDirectory = _workspace.Paths.StateDir,
            GraceSeconds = _workspace.Config.Stop.GraceSec,
        };
    }

    /// <summary>
    /// The one place that refuses a start because a port is taken. The refusal names what holds the port: a host by
    /// its name and kind, anything else by its process. When the two are a worktree copy and the main checkout of
    /// one project, it says how to give the copy ports of its own.
    /// </summary>
    private void EnsurePortsFree(DiscoveryInput snapshot, IEnumerable<int> ports, CatalogEntry? starting)
    {
        foreach (int port in ports) {
            if (PortAllocator.Holder(snapshot.Listeners, port) is not { } holder) {
                continue;
            }

            RunningHost? host = _workspace.Discovery.Discover(snapshot, all: true).FirstOrDefault(h => h.Pid == holder.Pid);
            if (host is null) {
                string? process = snapshot.Processes.TryGetValue(holder.Pid, out ProcessInfo? info) ?
                    Path.GetFileNameWithoutExtension(info.Name) :
                    null;
                string by = $"Port {port} is taken by pid {holder.Pid}{(process is null ? "" : $" ({process})")}.";
                throw new HostRefusedException($"{by} 'orihosts port {port}' says more.") {
                    Port = port,
                    HolderPid = holder.Pid,
                    HolderName = process,
                };
            }

            string kind = host.Kind.ToString().ToLowerInvariant();
            string taken = $"Port {port} is taken by {host.Name} (pid {holder.Pid}, {kind}).";
            string? hint = IsWorktreePair(starting, host.Entry) ?
                "In a worktree, give this copy its own ports: 'orihosts newport' proposes free ones; put them in the " +
                "copy's launchSettings.json or pick another profile with --launch-profile." :
                null;
            throw new HostRefusedException(hint is null ? $"{taken} 'orihosts port {port}' says more." : $"{taken} {hint}") {
                Port = port,
                HolderPid = holder.Pid,
                HolderName = host.Name,
                HolderKind = kind,
                Hint = hint,
            };
        }
    }

    /// <summary>True when one of the two is a worktree copy of the other's project, or both are copies of one project.</summary>
    private static bool IsWorktreePair(CatalogEntry? a, CatalogEntry? b)
    {
        if (a is null || b is null || (a.Worktree is null && b.Worktree is null)) {
            return false;
        }

        return PathUtil.SamePath(
            WorktreeLocation.MapToMain(a.ProjectFile) ?? a.ProjectFile,
            WorktreeLocation.MapToMain(b.ProjectFile) ?? b.ProjectFile);
    }

    /// <summary>
    /// The project to start a host again from: the one it runs from (a worktree copy's own), under the name its run was
    /// started under when this tool started it, so that a restart keeps its name, record and logs.
    /// </summary>
    public static CatalogEntry? RestartEntry(RunningHost host) =>
        host is { Entry: { } entry, Run: { } run } ? entry with { Name = run.Name } : host.Entry;

    /// <summary>Starts the plan under a supervisor of its own and returns at once.</summary>
    public Launched Launch(StartPreparation preparation)
    {
        LaunchPlan plan = preparation.Plan ?? throw new InvalidOperationException("Nothing to launch: the host is already running.");
        Prune();
        Directory.CreateDirectory(_workspace.Paths.LogDir);
        foreach (string? log in new[] { plan.Log, plan.ErrorLog }.Where(File.Exists)) {
            try {
                File.Move(log, LogNames.Previous(log), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Still held by a reader; the new run appends to it.
            }
        }

        string planFile = LaunchPlanFile.Write(plan);
        DateTime since = DateTime.Now.AddSeconds(-1);
        bool userEnvironment = !string.Equals(_workspace.Config.Start.Environment, "inherit", StringComparison.OrdinalIgnoreCase);
        int pid;
        try {
            pid = _spawner.Spawn(_self.File, [.. _self.Arguments, SupervisorCommandName, planFile], plan.WorkingDirectory, userEnvironment);
        }
        catch {
            LaunchPlanFile.Delete(planFile);   // no supervisor will take it, and it holds the resolved environment
            throw;
        }

        return new Launched(plan, pid, since, preparation.ExpectsPort);
    }

    /// <summary>
    /// The same as <see cref="WaitAsync(WaitTarget, WaitOptions, Action{string, bool}?, CancellationToken)"/> for a host
    /// just launched: any answer will do.
    /// </summary>
    public Task<StartupResult> WaitAsync(
        Launched launched,
        TimeSpan limit,
        Action<string, bool>? onPhase = null,
        CancellationToken cancellation = default) =>
        WaitAsync(WaitTarget.From(launched), new WaitOptions(limit), onPhase, cancellation);

    /// <summary>
    /// Waits until the target's app answers HTTP (or simply runs, when it has no address); or its supervisor ends with
    /// no app; or dotnet watch says the code did not build, or that the app ended; or time runs out. The phase it is in
    /// (building, starting, answering) goes to <paramref name="onPhase"/>, with whether it changed.
    /// <para>
    /// Under dotnet watch the app is not ready while watch is at a change (it builds, or applies it), and none of
    /// these ends counts while a file was saved after the last change watch took in: watch gets
    /// <see cref="SourceChanges.NoticeTime"/> to react to it, after which the wait ends as things are and names the
    /// file (<see cref="StartupResult.NotTakenIn"/>).
    /// </para>
    /// </summary>
    public async Task<StartupResult> WaitAsync(
        WaitTarget target,
        WaitOptions options,
        Action<string, bool>? onPhase = null,
        CancellationToken cancellation = default)
    {
        long began = Time.GetTimestamp();
        string phase = "";
        bool serverError = false;
        var changes = new UnseenChanges();
        while (true) {
            TimeSpan elapsed = Time.GetElapsedTime(began);
            StartupResult Result(StartupOutcome outcome, RunningHost? host) =>
                new(outcome, host, phase, elapsed) { NotTakenIn = changes.NotTakenIn };

            var mine = _workspace.Discovery.Discover(_workspace.TakeSnapshot()).Where(h => IsTarget(h, target)).ToList();
            RunningHost? app = mine.FirstOrDefault(h => !h.Pending);
            RunningHost? pending = mine.FirstOrDefault(h => h.Pending);
            bool supervised = target.SupervisorPid is { } supervisor && _workspace.Killer.IsRunning(supervisor);
            if (app is null && pending is null && !supervised) {
                return Result(StartupOutcome.Failed, null);
            }

            // Under watch, a file saved since the last change it took in: what it says now may be from before that file.
            bool unseen = (app ?? pending) is { } watched && changes.Hold(watched, elapsed);

            // Under watch, nothing more will come until a file changes: a build that failed, or an app that ended.
            if (!unseen && app is { WatchPhase: WatchPhase.BuildFailed } or { LastBuildFailed: true }) {
                return Result(StartupOutcome.BuildFailed, app);
            }

            if (!unseen && app is null && pending?.Status is HostStatus.BuildFailed or HostStatus.Waiting) {
                StartupOutcome ended = pending.Status == HostStatus.BuildFailed ? StartupOutcome.BuildFailed : StartupOutcome.Failed;
                return Result(ended, pending);
            }

            // Under watch, an app that answers while watch builds or applies a change still runs the code from before it.
            bool busy = unseen || app is { WatchPhase: WatchPhase.Building };
            // "waiting for watch": dotnet watch has yet to react to a file saved after its last change.
            string now = unseen ? "waiting for watch" : app is null || busy ? "building" : app.Ports.Count == 0 ? "starting" : "answering";
            onPhase?.Invoke(now, now != phase);
            phase = now;

            if (!busy && app is not null && app.Ports.Count > 0) {
                await _workspace.Probe.CheckAsync([app], TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
                serverError = app.Status == HostStatus.Error;
                if (app.Status == HostStatus.Up || (serverError && !options.Healthy)) {
                    return Result(StartupOutcome.Up, app);
                }

                if (app.Status == HostStatus.Running) {
                    return Result(StartupOutcome.Running, app);
                }
            }
            else if (!busy && app is not null && !target.ExpectsPort && DateTime.Now - app.Started > TimeSpan.FromSeconds(2)) {
                // A worker: nothing to ask, so running for a moment without falling over is as good as it gets.
                return Result(StartupOutcome.Running, app);
            }

            if (elapsed > options.Limit) {
                // Healthy was asked for and the last answer was a server error: it answers, but not well.
                return Result(serverError ? StartupOutcome.Unhealthy : StartupOutcome.StillStarting, app ?? pending);
            }

            await Task.Delay(busy ? QuickPoll : Poll, Time, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether a host is the one waited for. Under a supervisor that says which run it belongs to, that decides; else
    /// its project file, so a worktree copy is never taken for the main checkout's project at the repository root (nor
    /// the other way round); else, with no project, the folder it runs from.
    /// </summary>
    private static bool IsTarget(RunningHost host, WaitTarget target)
    {
        if (target.Since is { } since && !(host.Started >= since)) {
            return false;
        }

        if (target.SupervisorPid is { } supervisor && host.SupervisorPid is { } owner) {
            return owner == supervisor;
        }

        return target.Project is not null && host.Entry is not null ?
            PathUtil.SamePath(host.Entry.ProjectFile, target.Project) :
            PathUtil.IsUnder(host.App, target.Directory);
    }

    /// <summary>
    /// Stops a host. One this tool started gets Ctrl+C and time to finish; anything else, or with
    /// <paramref name="now"/>, is ended at once with the dotnet run or watch above it. True when it is gone.
    /// </summary>
    public async Task<bool> StopAsync(RunningHost host, bool now = false, CancellationToken cancellation = default)
    {
        IReadOnlyDictionary<int, ProcessInfo> processes = _workspace.Processes.Snapshot();
        RunState? state = _workspace.States.All().FirstOrDefault(s =>
            !s.Exited &&
            s.Pipe is not null &&
            _workspace.Killer.IsRunning(s.SupervisorPid) &&
            IsDescendant(host.Pid, s.SupervisorPid, processes));

        if (state is not null && !now && await Supervisor.RequestStopAsync(state.Pipe!, TimeSpan.FromSeconds(3)).ConfigureAwait(false)) {
            DateTime deadline = DateTime.UtcNow.AddSeconds(_workspace.Config.Stop.GraceSec + 8);
            while (DateTime.UtcNow < deadline &&
                (_workspace.Killer.IsRunning(host.Pid) || _workspace.Killer.IsRunning(state.SupervisorPid))) {
                await Task.Delay(200, cancellation).ConfigureAwait(false);
            }

            if (!_workspace.Killer.IsRunning(host.Pid)) {
                Prune();   // a host stopped on request leaves no record; one that ended by itself keeps its exit code
                return true;
            }
        }

        var wait = TimeSpan.FromSeconds(10);
        if (state is not null) {
            _workspace.Killer.KillTree(state.SupervisorPid, wait);
        }

        if (host.Launcher.Pid is { } launcher) {
            _workspace.Killer.KillTree(launcher, wait);
        }

        bool gone = _workspace.Killer.KillTree(host.Pid, wait, host.Started);
        Prune();
        return gone;
    }

    private static bool IsDescendant(int pid, int ancestor, IReadOnlyDictionary<int, ProcessInfo> processes)
    {
        int current = pid;
        for (int depth = 0; depth < 8 && processes.TryGetValue(current, out ProcessInfo? process); depth++) {
            if (process.ParentPid == ancestor) {
                return true;
            }

            current = process.ParentPid;
        }

        return false;
    }

    /// <summary>
    /// Removes the records of hosts whose supervisor is gone, its pid unused or taken by a process started since (see
    /// <see cref="RunLiveness"/>). Returns how many.
    /// </summary>
    public int Prune()
    {
        int removed = 0;
        IReadOnlyDictionary<int, ProcessInfo> processes = _workspace.Processes.Snapshot();
        foreach (RunState? state in _workspace.States.All().Where(s => !RunLiveness.Runs(s, _workspace.Killer.IsRunning, processes))) {
            _workspace.States.Delete(state.Id);
            try {
                File.Delete(Path.Combine(_workspace.Paths.StateDir, state.Id + ".plan"));
            }
            catch (IOException) {
            }

            removed++;
        }

        return removed;
    }
}

/// <summary>Finds the dotnet program to run projects with.</summary>
public static class DotnetLocator
{
    public static string Find()
    {
        string name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var candidates = new List<string?> { Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") };
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root) {
            candidates.Add(Path.Combine(root, name));
        }

        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir.Trim('"'), name)));

        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c)) ?? name;
    }
}
