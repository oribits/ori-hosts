using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Primitives;
using OriHosts.Catalog;
using OriHosts.Cli;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Groups;
using OriHosts.Guards.Orchard;
using OriHosts.Housekeeping;
using OriHosts.Info;
using OriHosts.Io;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Platform;
using OriHosts.Ports;
using OriHosts.Security;
using OriHosts.State;
using OriHosts.Tools;

namespace OriHosts.Dashboard;

/// <summary>
/// The local web dashboard: a small API over the same services the commands use, and one page that calls it.
/// It reads no settings from the folder it runs in, listens on this machine only and calls nothing but the hosts'
/// own health addresses on localhost.
/// </summary>
public sealed class DashboardServer : IAsyncDisposable
{
    private static readonly DashboardJsonContext Json = DashboardJsonContext.Default;

    private static readonly Dictionary<string, (string Resource, string ContentType)> Assets = new() {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
        ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
        ["/theme.js"] = ("theme.js", "text/javascript; charset=utf-8"),
        ["/favicon.svg"] = ("favicon.svg", "image/svg+xml"),
    };

    private readonly Func<HostWorkspace> _workspaces;
    private readonly Func<HostWorkspace, HostLifecycle> _lifecycles;
    private readonly ConcurrentQueue<ActivityJson> _activity = new();
    private readonly WebApplication _app;
    private int _building;   // 1 while a build from the dashboard runs

    public DashboardServer(
        Func<HostWorkspace> workspaces,
        Func<HostWorkspace, HostLifecycle> lifecycles,
        int port,
        DashboardSecurity? security = null)
    {
        _workspaces = workspaces;
        _lifecycles = lifecycles;
        Security = security ?? new DashboardSecurity();

        // An empty builder: no appsettings.json or environment variables from wherever the command happens to run.
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.Services.AddRoutingCore();
        _app = builder.Build();
        _app.Use(Security.InvokeAsync);
        Map(_app);
    }

    public DashboardSecurity Security { get; }

    /// <summary>The port it listens on; known once started.</summary>
    public int Port { get; private set; }

    public string Address => $"http://127.0.0.1:{Port}";

    /// <summary>The link that lets a browser in, for as long as this run lasts.</summary>
    public string EntryLink => $"{Address}/?token={Security.Token}";

    public async Task StartAsync(CancellationToken cancellation = default)
    {
        await _app.StartAsync(cancellation);
        string address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
    }

    public Task WaitForShutdownAsync(CancellationToken cancellation) => _app.WaitForShutdownAsync(cancellation);

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private void Note(string message, string level = "info", string? log = null, IReadOnlyList<string>? lines = null)
    {
        _activity.Enqueue(new ActivityJson(DateTime.Now, level, message, log, lines is { Count: > 0 } ? lines : null));
        while (_activity.Count > 60) {
            _activity.TryDequeue(out _);
        }
    }

    private void Map(IEndpointRouteBuilder app)
    {
        foreach ((string? path, (string Resource, string ContentType) asset) in Assets) {
            app.MapGet(
                path,
                async context => {
                    context.Response.ContentType = asset.ContentType;
                    await using Stream stream = typeof(DashboardServer).Assembly.GetManifestResourceStream($"dashboard/{asset.Resource}") ??
                        throw new InvalidOperationException($"The dashboard file {asset.Resource} is missing from this build.");
                    await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
                });
        }

        app.MapGet("/api/version", context => Write(context, new VersionJson(CliApp.Version()), Json.VersionJson));
        app.MapGet(
            "/api/state",
            context => Guarded(
                context,
                async workspace =>
                    await Write(context, await StateAsync(workspace, context.RequestAborted), Json.StateJson)));
        app.MapGet(
            "/api/hosts",
            context => Guarded(
                context,
                async workspace =>
                    await Write(
                        context,
                        [.. (await workspace.RunningAsync(all: Flag(context, "all"), cancellation: context.RequestAborted))
                            .Select(HostJson.From)],
                        Json.IReadOnlyListHostJson)));
        app.MapGet(
            "/api/hosts/{pid:int}",
            context => Guarded(
                context,
                async workspace =>
                    await Write(context, HostJson.From(await HostAsync(workspace, context, health: true)), Json.HostJson)));
        app.MapGet("/api/events", EventsAsync);

        app.MapPost(
            "/api/hosts/start",
            context => Guarded(
                context,
                async workspace => {
                    StartRequest? request = await ReadAsync(context, Json.StartRequest);
                    if (string.IsNullOrWhiteSpace(request?.Name)) {
                        throw new BadRequestException("Say which project to start: { \"name\": \"…\" }.");
                    }

                    HostLifecycle lifecycle = _lifecycles(workspace);
                    var options = new StartOptions {
                        LaunchProfile = request.Profile,
                        Watch = request.Watch,
                        Force = MayForce(workspace, request.Force),
                    };
                    StartPreparation preparation = Prepare(workspace, () => lifecycle.Prepare(request.Name, options));
                    if (preparation.Plan is null) {
                        await Write(
                            context,
                            new MessageJson($"{preparation.AlreadyRunning[0].Name} is already running."),
                            Json.MessageJson);
                        return;
                    }

                    Launched launched = lifecycle.Launch(preparation);
                    Note($"Starting {preparation.Plan.Name}.");
                    _ = Task.Run(() => FollowStartAsync(launched));
                    context.Response.StatusCode = StatusCodes.Status202Accepted;
                    await Write(context, new MessageJson($"Starting {preparation.Plan.Name}."), Json.MessageJson);
                }));

        app.MapPost(
            "/api/hosts/{pid:int}/stop",
            context => Guarded(
                context,
                async workspace => {
                    StopRequest request = await ReadAsync(context, Json.StopRequest) ?? new StopRequest(false, false);
                    RunningHost host = await HostAsync(workspace, context, health: false);
                    EnsureStillThatHost(host, request.Name);
                    EnsureMayTouch(workspace, host, request.Force);
                    bool gone = await _lifecycles(workspace).StopAsync(host, request.Now, context.RequestAborted);
                    Note(
                        gone ? $"Stopped {host.Name} (pid {host.Pid})." : $"{host.Name} (pid {host.Pid}) is still running.",
                        gone ? "info" : "warning");
                    if (!gone) {
                        throw new HostRefusedException($"{host.Name} (pid {host.Pid}) is still running.");
                    }

                    await Write(context, new MessageJson($"Stopped {host.Name}."), Json.MessageJson);
                }));

        app.MapPost(
            "/api/hosts/{pid:int}/restart",
            context => Guarded(
                context,
                async workspace => {
                    StopRequest request = await ReadAsync(context, Json.StopRequest) ?? new StopRequest(false, false);
                    RunningHost host = await HostAsync(workspace, context, health: false);
                    EnsureStillThatHost(host, request.Name);
                    EnsureMayTouch(workspace, host, request.Force);
                    HostLifecycle lifecycle = _lifecycles(workspace);
                    var options = new StartOptions { Force = MayForce(workspace, request.Force) };
                    Func<StartPreparation> prepare;
                    if (host.Protected) {
                        prepare = () => lifecycle.Prepare(host.Name, options);
                    }
                    else if (host.Kind is HostKind.Dev or HostKind.Worktree && HostLifecycle.RestartEntry(host) is { } entry) {
                        options = options with { LaunchProfile = host.Profile, Watch = host.Launcher.Kind == Launcher.DotnetWatch };
                        prepare = () => lifecycle.Prepare(entry, options);
                    }
                    else {
                        throw new HostRefusedException(
                            $"{host.Name} was not started from a catalog project, so how to start it again is unknown.");
                    }

                    if (!await lifecycle.StopAsync(host, request.Now, context.RequestAborted)) {
                        throw new HostRefusedException($"{host.Name} (pid {host.Pid}) is still running.");
                    }

                    Launched launched = lifecycle.Launch(Prepare(workspace, prepare));
                    Note($"Restarting {host.Name}.");
                    _ = Task.Run(() => FollowStartAsync(launched));
                    context.Response.StatusCode = StatusCodes.Status202Accepted;
                    await Write(context, new MessageJson($"Restarting {host.Name}."), Json.MessageJson);
                }));

        app.MapGet(
            "/api/logs",
            context => Guarded(
                context,
                async workspace => {
                    IReadOnlyList<LogFile> files = await LogFilesAsync(workspace, context);
                    LogFile? file = Pick(files, context.Request.Query["source"].ToString());
                    int tail = int.TryParse(context.Request.Query["tail"], out int wanted) ? Math.Clamp(wanted, 1, 2000) : 200;
                    IReadOnlyList<string> lines =
                        file is null ? [] : [.. LogTailer.Tail(file.Path, tail).Select(line => Shown(line, file.Source))];
                    await Write(context, new LogJson(file?.Path, lines, [.. files.Select(f => f.Source.Name()).Distinct()]), Json.LogJson);
                }));

        app.MapGet(
            "/api/logs/stream",
            context => Guarded(
                context,
                async workspace => {
                    LogFile file = Pick(await LogFilesAsync(workspace, context), context.Request.Query["source"].ToString()) ??
                        throw new HostNotFoundException("No log found for that host.");
                    StartEvents(context);
                    await foreach (string line in LogTailer.FollowAsync(file.Path, 0, context.RequestAborted)) {
                        await SendAsync(context, "line", JsonSerializer.Serialize(Shown(line, file.Source), Json.String));
                    }
                }));

        app.MapPost(
            "/api/repos/up",
            context => Guarded(
                context,
                async workspace => {
                    (RepoView? repo, IReadOnlyList<string>? keys) = RepoTargets(
                        workspace,
                        await ReadAsync(context, Json.RepoRequest),
                        GroupPlanner.Up);
                    EnsureNoneProtected(workspace, repo, keys);
                    _ = Task.Run(() => UpAsync(repo.File, keys));
                    context.Response.StatusCode = StatusCodes.Status202Accepted;
                    await Write(context, new MessageJson($"Starting {string.Join(", ", keys)}."), Json.MessageJson);
                }));

        app.MapPost(
            "/api/repos/down",
            context => Guarded(
                context,
                async workspace => {
                    (RepoView? repo, IReadOnlyList<string>? keys) = RepoTargets(
                        workspace,
                        await ReadAsync(context, Json.RepoRequest),
                        GroupPlanner.Down);
                    EnsureNoneProtected(workspace, repo, keys);
                    HostLifecycle lifecycle = _lifecycles(workspace);
                    IReadOnlyList<RunningHost> running = await workspace.RunningAsync(health: false, cancellation: context.RequestAborted);
                    var stopped = new List<string>();
                    foreach (CatalogEntry entry in keys
                        .Select(key => workspace.HostsOf(repo).FirstOrDefault(e => e.Settings!.Key == key))
                        .OfType<CatalogEntry>()) {
                        foreach (RunningHost? host in running.Where(h => h.Kind is HostKind.Dev or HostKind.Worktree &&
                            h.Entry is not null &&
                            PathUtil.SamePath(h.Entry.ProjectFile, entry.ProjectFile))) {
                            if (await lifecycle.StopAsync(host, cancellation: context.RequestAborted)) {
                                stopped.Add(host.Name);
                                Note($"Stopped {host.Name} (pid {host.Pid}).");
                            }
                        }
                    }

                    await Write(
                        context,
                        new MessageJson(stopped.Count == 0 ? "None of them was running." : $"Stopped {string.Join(", ", stopped)}."),
                        Json.MessageJson);
                }));

        app.MapGet(
            "/api/doctor",
            context => Guarded(
                context,
                async workspace =>
                    await Write(
                        context,
                        DoctorRunner.Run(await workspace.ExamineAsync(context.RequestAborted)),
                        Json.IReadOnlyListFinding)));

        app.MapGet(
            "/api/catalog",
            context => Guarded(
                context,
                async workspace =>
                    await Write(
                        context,
                        (await StateAsync(workspace, context.RequestAborted, health: false)).Catalog,
                        Json.IReadOnlyListCatalogItemJson)));

        app.MapPost(
            "/api/catalog/scan",
            context => Guarded(
                context,
                async workspace => {
                    CatalogSnapshot snapshot = await Task.Run(() => workspace.Catalog.Refresh(workspace.Config));
                    Note($"Scanned: {snapshot.Entries.Count} projects.");
                    await Write(context, new MessageJson($"{snapshot.Entries.Count} projects found."), Json.MessageJson);
                }));

        app.MapGet(
            "/api/ports",
            context => Guarded(
                context,
                async workspace => {
                    DiscoveryInput snapshot = workspace.TakeSnapshot();
                    IReadOnlyList<RunningHost> hosts = workspace.Discovery.Discover(snapshot, all: true);
                    var identifier = new DotNetAppIdentifier();
                    IReadOnlyList<ListenerJson> listeners = [.. snapshot.Listeners
                        .OrderBy(l => l.Port)
                        .Select(l => {
                            ProcessInfo? process = snapshot.Processes.GetValueOrDefault(l.Pid);
                            string? host = hosts.FirstOrDefault(h => h.Pid == l.Pid)?.Name;
                            return new ListenerJson(
                                l.Port,
                                l.Address,
                                l.Pid,
                                process?.Name ?? "",
                                host,
                                l.Address is "0.0.0.0" or "::",
                                host is not null || (process is not null && IsDotNet(process, identifier)));
                        })];
                    await Write(context, listeners, Json.IReadOnlyListListenerJson);
                }));

        app.MapGet(
            "/api/config",
            context => Guarded(
                context,
                async workspace => {
                    string userFile = workspace.Paths.UserConfigFile;
                    ConfigFileJson user;
                    try {
                        UserConfig config = UserConfigLoader.Load(userFile);
                        foreach (ProtectedHostConfig? guarded in config.Protected.Where(p => p.Start is not null)) {
                            RepoCommands.Mask(guarded.Start!.Env);
                        }

                        user = new ConfigFileJson(userFile, File.Exists(userFile), UserConfigLoader.Serialize(config), []);
                    }
                    catch (ConfigException e) {
                        user = new ConfigFileJson(userFile, true, null, [e.Message]);
                    }

                    var repos = workspace.Catalog.Get(workspace.Config).Repos.Select(repo => {
                        string? text = null;
                        if (repo.Config is not null) {
                            RepoConfig copy = RepoConfigLoader.Load(repo.File);
                            RepoCommands.Mask(copy.Defaults?.Env);
                            foreach (RepoHost host in copy.Hosts.Values) {
                                RepoCommands.Mask(host.Env);
                            }

                            text = RepoConfigLoader.Serialize(copy);
                        }

                        return new ConfigFileJson(repo.File, true, text, repo.Problems);
                    })
                        .ToList();
                    await Write(context, new ConfigJson(user, repos), Json.ConfigJson);
                }));

        MapHousekeeping(app);
    }

    /// <summary>What the command line does beyond starting and stopping one host: stop all, build, tidy, a project's details, free ports.</summary>
    private void MapHousekeeping(IEndpointRouteBuilder app)
    {
        app.MapPost(
            "/api/hosts/stop-all",
            context => Guarded(
                context,
                async workspace => {
                    StopAllRequest request = await ReadAsync(context, Json.StopAllRequest) ?? new StopAllRequest(false);
                    bool force = MayForce(workspace, request.Force);
                    IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(health: false, cancellation: context.RequestAborted);
                    HostLifecycle lifecycle = _lifecycles(workspace);
                    var stopped = new List<string>();
                    var left = new List<string>();
                    foreach (RunningHost host in hosts.Where(h => !h.Protected || force)) {
                        if (await lifecycle.StopAsync(host, cancellation: context.RequestAborted)) {
                            stopped.Add(host.Name);
                            Note($"Stopped {host.Name} (pid {host.Pid}).");
                        }
                        else {
                            left.Add(host.Name);
                            Note($"{host.Name} (pid {host.Pid}) is still running.", "warning");
                        }
                    }

                    int kept = hosts.Count(h => h.Protected && !force);
                    string message = (stopped.Count == 0 ? "No host to stop." : $"Stopped {Count(stopped.Count, "host", "hosts")}.") +
                        (kept > 0 ? $" Kept {Count(kept, "protected host", "protected hosts")}." : "") +
                        (left.Count > 0 ? $" Still running: {string.Join(", ", left)}." : "");
                    if (left.Count > 0) {
                        throw new HostRefusedException(message);
                    }

                    await Write(context, new MessageJson(message), Json.MessageJson);
                }));

        app.MapPost(
            "/api/repos/build",
            context => Guarded(
                context,
                async workspace => {
                    (RepoView repo, IReadOnlyList<string> keys) = RepoTargets(
                        workspace,
                        await ReadAsync(context, Json.RepoRequest),
                        GroupPlanner.Up);
                    if (Interlocked.CompareExchange(ref _building, 1, 0) != 0) {
                        throw new HostRefusedException("A build is already running: wait for it to finish.");
                    }

                    _ = Task.Run(() => BuildAsync(repo.File, keys));
                    context.Response.StatusCode = StatusCodes.Status202Accepted;
                    await Write(context, new MessageJson($"Building {string.Join(", ", keys)}."), Json.MessageJson);
                }));

        app.MapPost(
            "/api/tidy",
            context => Guarded(
                context,
                async workspace => {
                    int removed = _lifecycles(workspace).Prune();
                    string servers = await Task.Run(() => ShutDownBuildServers(workspace));
                    string records = removed > 0 ? $"Removed {Count(removed, "record", "records")} of hosts that are gone. " : "";
                    string message = records + servers;
                    Note(message);
                    await Write(context, new MessageJson(message), Json.MessageJson);
                }));

        app.MapGet(
            "/api/projects",
            context => Guarded(
                context,
                async workspace => {
                    string project = context.Request.Query["project"].ToString();
                    CatalogEntry entry = workspace.Entries.FirstOrDefault(e => PathUtil.SamePath(e.ProjectFile, project)) ??
                        throw new HostNotFoundException("That project is not in the catalog. Scan again if it is new.");
                    IReadOnlyList<RunningHost> all =
                        await workspace.RunningAsync(all: true, health: false, cancellation: context.RequestAborted);
                    IReadOnlyList<RunningHost> running =
                        [.. all.Where(h => h.Entry is not null && PathUtil.SamePath(h.Entry.ProjectFile, entry.ProjectFile))];
                    GitSummary? git = await Task.Run(() => GitSummary.Read(entry.Repo, workspace.Runner));
                    IReadOnlyList<LogFile> logs = new LogLocator(workspace.Paths.LogDir).Find(entry.Name, entry, running.FirstOrDefault());
                    await Write(
                        context,
                        new ProjectJson(
                            entry.Name,
                            entry.ProjectFile,
                            entry.Framework,
                            entry.Repo,
                            git is null ? null : new GitJson(git.Branch, git.Changes, git.Last),
                            [.. entry.Profiles.Select(p => new ProfileJson(p.Name, p.Urls, p.Environment))],
                            entry.Ports,
                            [.. OrchardTenantReader.Read(entry.ProjectDir).Select(d => new DatabaseJson(d.Tenant, d.Provider, d.Database))],
                            [.. logs.Select(l => new LogFileJson(l.Path, l.Source.Name(), l.LastWrite))],
                            entry.Settings?.Key,
                            entry.Settings?.ConfigFile,
                            [.. running.Select(h => h.Pid)],
                            workspace.Config.Protected.Any(p =>
                                !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(entry.ProjectDir, p.Path!))),
                        Json.ProjectJson);
                }));

        app.MapGet(
            "/api/ports/free",
            context => Guarded(
                context,
                async workspace =>
                    await Write(
                        context,
                        [.. PortAllocator.FindFree(workspace.Config, workspace.Ports.Listeners(), workspace.Entries)
                            .Select(b => new PortBlockJson(b.First, b.Last, b.HttpUrl, b.HttpsUrl, b.ApplicationUrl))],
                        Json.IReadOnlyListPortBlockJson)));
    }

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    /// <summary>A process that belongs to .NET development: the dotnet muxer, a .NET app, or IIS Express.</summary>
    private static bool IsDotNet(ProcessInfo process, DotNetAppIdentifier identifier) =>
        DotNetAppIdentifier.IsDotnetMuxer(process) ||
        identifier.AppPath(process) is not null ||
        Path.GetFileNameWithoutExtension(process.Name).StartsWith("iisexpress", StringComparison.OrdinalIgnoreCase);

    /// <summary>As 'orihosts tidy' does, but a running build keeps its servers rather than being broken.</summary>
    private static string ShutDownBuildServers(HostWorkspace workspace)
    {
        IReadOnlyDictionary<int, ProcessInfo> processes = workspace.Processes.Snapshot();
        IReadOnlyList<BuildServer> servers = BuildServers.Find(processes);
        if (servers.Count == 0) {
            return "No build server was running.";
        }

        if (BuildServers.BuildsRunning(processes).Count > 0) {
            return "The build servers were kept: a build is running.";
        }

        BuildServers.Shutdown(workspace.Runner, workspace.Processes, workspace.Killer);
        return $"Shut down {Count(servers.Count, "build server", "build servers")}, about {servers.Sum(s => s.MemoryMb)} MB.";
    }

    /// <summary>Builds a repository's projects one after another, stopping at the first that fails. Runs after the request ended.</summary>
    private async Task BuildAsync(string repoFile, IReadOnlyList<string> keys)
    {
        try {
            using HostWorkspace workspace = _workspaces();
            RepoView repo = workspace.Catalog.Get(workspace.Config).Repos.First(r => PathUtil.SamePath(r.File, repoFile));
            string dotnet = DotnetLocator.Find();
            foreach (string key in keys) {
                CatalogEntry entry = workspace.HostsOf(repo).FirstOrDefault(e => e.Settings!.Key == key) ??
                    throw new ConfigException($"host '{key}' has no project.");
                Note($"Building {entry.Name}.");
                CommandResult result = await Task.Run(() => workspace.Runner.Run(
                    dotnet,
                    ["build", entry.ProjectFile, "-nologo"],
                    entry.ProjectDir,
                    TimeSpan.FromMinutes(10)));
                if (!result.Succeeded) {
                    // Each line masked before it is read, as the command line's build does: a secret is masked where the
                    // whole line shows it, whatever part of the line the error then keeps (message, file, project).
                    IEnumerable<string> masked =
                        (result.Output + "\n" + result.Error).Split('\n').Select(line => Redactor.Redact(line).Value);
                    string? error = BuildDiagnostics.Errors(masked)
                        .FirstOrDefault()?
                        .ToString();
                    Note($"{entry.Name} did not build{(error is null ? $" (exit {result.ExitCode})" : $": {error}")}", "error");
                    return;
                }

                Note($"Built {entry.Name}.");
            }
        }
        catch (Exception e) when (e is HostNotFoundException or ConfigException or UsageException or InvalidOperationException) {
            Note(e.Message, "error");
        }
        finally {
            Interlocked.Exchange(ref _building, 0);
        }
    }

    private static bool Flag(HttpContext context, string name) =>
        context.Request.Query.TryGetValue(name, out StringValues value) && value != "false" && value != "0";

    /// <summary>The whole picture: what runs, what could, and what the dashboard did lately.</summary>
    private async Task<StateJson> StateAsync(HostWorkspace workspace, CancellationToken cancellation, bool health = true)
    {
        IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(health: health, cancellation: cancellation);
        CatalogSnapshot snapshot = workspace.Catalog.Get(workspace.Config);
        UserConfig config = workspace.Config;
        var catalog = snapshot.Entries.Select(e => new CatalogItemJson(
            e.Name,
            e.ProjectFile,
            e.Framework,
            e.Ports,
            [.. e.Profiles.Select(p => p.Name)],
            e.Settings?.Key,
            e.Settings?.ConfigFile,
            hosts.Any(h => RunsFrom(h, e)),
            IsProtected(config, e, hosts)))
            .ToList();
        var repos = snapshot.Repos.Select(r => new RepoJson(
            r.File,
            r.Root,
            [.. r.Config?.Hosts.Keys ?? Enumerable.Empty<string>()],
            r.Config?.Groups ?? [],
            r.Problems))
            .ToList();
        return new StateJson(
            DateTime.Now,
            [.. hosts.Select(HostJson.From)],
            catalog,
            repos,
            [.. _activity],
            snapshot.ScannedAt,
            config.Dashboard.AllowForce);
    }

    /// <summary>A project in a protected folder, or one that runs now as a protected host (one known by its ports).</summary>
    private static bool IsProtected(UserConfig config, CatalogEntry entry, IReadOnlyList<RunningHost> hosts) =>
        config.Protected.Any(p => !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(entry.ProjectDir, p.Path!)) ||
        hosts.Any(h => h.Protected && RunsFrom(h, entry));

    /// <summary>Whether a running host is this catalog project, protected or not.</summary>
    private static bool RunsFrom(RunningHost host, CatalogEntry entry) =>
        host.Entry is not null && PathUtil.SamePath(host.Entry.ProjectFile, entry.ProjectFile);

    private static async Task<RunningHost> HostAsync(HostWorkspace workspace, HttpContext context, bool health)
    {
        int pid = int.Parse((string)context.Request.RouteValues["pid"]!, System.Globalization.CultureInfo.InvariantCulture);
        IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(all: true, health: false, cancellation: context.RequestAborted);
        RunningHost host = hosts.FirstOrDefault(h => h.Pid == pid) ?? throw new HostNotFoundException($"No host runs with pid {pid}.");
        if (health) {
            await workspace.Probe.CheckAsync([host], TimeSpan.FromMilliseconds(workspace.Config.Health.TimeoutMs), context.RequestAborted);
        }

        return host;
    }

    private static async Task<IReadOnlyList<LogFile>> LogFilesAsync(HostWorkspace workspace, HttpContext context)
    {
        string name = context.Request.Query["name"].ToString();
        if (string.IsNullOrWhiteSpace(name)) {
            throw new BadRequestException("Say which host: ?name=…");
        }

        IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(all: true, health: false, cancellation: context.RequestAborted);
        RunningHost? running = workspace.SelectOneRunning(hosts, name).FirstOrDefault();
        CatalogEntry? entry = running?.Entry ?? workspace.FindEntries(name).FirstOrDefault();
        RunState? run = running is null ? workspace.RecordNamed(name) : running.Run;
        return new LogLocator(workspace.Paths.LogDir).Find(running?.Name ?? entry?.Name ?? name, entry, running, run);
    }

    /// <summary>The log asked for: errors, the app's own, or else the captured output (or whatever there is).</summary>
    private static LogFile? Pick(IReadOnlyList<LogFile> files, string source) => source switch {
        "errors" => files.FirstOrDefault(f => f.Source == LogSource.CapturedErrors),
        "app" => files.FirstOrDefault(f => f.Source == LogSource.App),
        _ => files.FirstOrDefault(f => f.Source == LogSource.Captured) ?? files.FirstOrDefault(),
    };

    /// <summary>
    /// A log line as the page shows it, masked: a captured log's without the time the supervisor put before it, an app's
    /// own as the app wrote it.
    /// </summary>
    private static string Shown(string line, LogSource source) => Redactor.Redact(LogLine.Parse(line, source).Text).Value;

    /// <summary>The dashboard acts on protected hosts only when the user config allows it and the page asked for it.</summary>
    private static bool MayForce(HostWorkspace workspace, bool asked) => asked && workspace.Config.Dashboard.AllowForce;

    /// <summary>
    /// The page names the host it showed for a pid. Between the page being drawn and the button being pressed that
    /// host can end and its pid go to another: then nothing is stopped.
    /// </summary>
    private static void EnsureStillThatHost(RunningHost host, string? expected)
    {
        if (!string.IsNullOrEmpty(expected) && !string.Equals(host.Name, expected, StringComparison.OrdinalIgnoreCase)) {
            throw new HostRefusedException(
                $"Pid {host.Pid} is now {host.Name}, not {expected}: nothing was done. The page shows what runs now.");
        }
    }

    private static void EnsureMayTouch(HostWorkspace workspace, RunningHost host, bool asked)
    {
        if (host.Protected && !MayForce(workspace, asked)) {
            throw new HostRefusedException(ProtectedMessage(workspace, host.Name));
        }
    }

    private static string ProtectedMessage(HostWorkspace workspace, string name) =>
        workspace.Config.Dashboard.AllowForce ?
            $"{name} is protected: confirm to act on it anyway." :
            $"{name} is protected. The dashboard leaves protected hosts alone unless \"dashboard\": {{ \"allowForce\": true }} " +
            "is in the user config; the command line can still do it with --force.";

    private static StartPreparation Prepare(HostWorkspace workspace, Func<StartPreparation> prepare)
    {
        try {
            return prepare();
        }
        catch (HostRefusedException e) when (e.Message.Contains("--force", StringComparison.Ordinal)) {
            throw new HostRefusedException(ProtectedMessage(workspace, e.Message.Split(' ')[0]));
        }
    }

    private static (RepoView Repo, IReadOnlyList<string> Keys) RepoTargets(
        HostWorkspace workspace, RepoRequest? request, Func<RepoConfig, IReadOnlyList<string>, IReadOnlyList<string>> plan)
    {
        RepoView repo = workspace.Catalog.Get(workspace.Config).Repos.FirstOrDefault(r => PathUtil.SamePath(r.File, request?.File ?? "")) ??
            throw new HostNotFoundException("That orihosts.json is not known. Scan again if it is new.");
        return repo.Config is null ?
            throw new ConfigException(string.Join(" ", repo.Problems)) :
            (repo, plan(repo.Config, request?.Targets ?? []));
    }

    private static void EnsureNoneProtected(HostWorkspace workspace, RepoView repo, IReadOnlyList<string> keys)
    {
        CatalogEntry? inside = workspace.HostsOf(repo)
            .Where(e => keys.Contains(e.Settings!.Key))
            .FirstOrDefault(e => workspace.Config.Protected.Any(p =>
                !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(e.ProjectDir, p.Path!)));
        if (inside is not null) {
            throw new HostRefusedException($"{inside.Name} is protected: start or stop it by itself.");
        }
    }

    /// <summary>Starts a repository's hosts one after another, each once the one before is healthy. Runs after the request ended.</summary>
    private async Task UpAsync(string repoFile, IReadOnlyList<string> keys)
    {
        try {
            using HostWorkspace workspace = _workspaces();
            HostLifecycle lifecycle = _lifecycles(workspace);
            RepoView repo = workspace.Catalog.Get(workspace.Config).Repos.First(r => PathUtil.SamePath(r.File, repoFile));
            foreach (string key in keys) {
                CatalogEntry entry = workspace.HostsOf(repo).FirstOrDefault(e => e.Settings!.Key == key) ??
                    throw new ConfigException($"host '{key}' has no project.");
                StartPreparation preparation = lifecycle.Prepare(entry, new StartOptions());
                if (preparation.Plan is null) {
                    Note($"{entry.Name} is already running.");
                    continue;
                }

                Note($"Starting {entry.Name}.");
                if (!await ReportStartAsync(workspace, lifecycle, lifecycle.Launch(preparation))) {
                    var rest = keys.SkipWhile(k => k != key).Skip(1).ToList();
                    if (rest.Count > 0) {
                        Note($"Not started: {string.Join(", ", rest)}.", "warning");
                    }

                    return;
                }
            }
        }
        catch (Exception e) when (e is HostRefusedException or HostNotFoundException or ConfigException or UsageException) {
            Note(e.Message, "error");
        }
    }

    /// <summary>Waits for a host the page started or restarted and says under Activity how it went. Runs after the request ended.</summary>
    private async Task FollowStartAsync(Launched launched)
    {
        try {
            using HostWorkspace workspace = _workspaces();
            await ReportStartAsync(workspace, _lifecycles(workspace), launched);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ConfigException) {
            Note($"Could not follow how {launched.Plan.Name} started: {e.Message}", "warning");
        }
    }

    /// <summary>
    /// Waits as 'orihosts start' does and notes the outcome: up or running; still starting or answering with server errors;
    /// or ended, with why from its log. True when it is up or running.
    /// </summary>
    private async Task<bool> ReportStartAsync(HostWorkspace workspace, HostLifecycle lifecycle, Launched launched)
    {
        int limit = workspace.Config.Start.TimeoutSec;
        StartupResult result = await lifecycle.WaitAsync(WaitTarget.From(launched), new WaitOptions(TimeSpan.FromSeconds(limit)));
        string name = launched.Plan.Name;
        string after = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{result.Elapsed.TotalSeconds:0.#} s");
        switch (result.Outcome) {
            case StartupOutcome.Up:
                Note($"{name} is up at {result.Host?.Url} after {after}.");
                return true;

            case StartupOutcome.Running:
                Note($"{name} is running (pid {result.Host?.Pid}) after {after}; it listens on no port.");
                return true;

            case StartupOutcome.Unhealthy:
                Note(
                    $"{name} answers {result.Host?.Health?.Code}, a server error, after {limit} s; it keeps running. Its log shows why.",
                    "warning");
                return false;

            case StartupOutcome.StillStarting:
                Note($"{name} is still {result.Phase} after {limit} s; it keeps going. Its log shows how far it got.", "warning");
                return false;

            default:
                LaunchPlan plan = launched.Plan;
                StartFailure failure = StartFailure.Read(plan.Log, plan.ErrorLog, workspace.States.Get(plan.Id)?.ExitCode);
                string? reason = failure.Reason;
                string what;
                if (result.Outcome == StartupOutcome.BuildFailed) {
                    what = "did not build; dotnet watch waits for a fix";
                    reason = reason?.Replace(StartFailure.DidNotBuild, "", StringComparison.Ordinal);
                }
                else if (result.Host is { Status: HostStatus.Waiting }) {
                    what = "started, and its app ended; dotnet watch waits for a file to change";
                }
                else {
                    what = $"stopped after {after} without starting{(failure.ExitCode is null ? "" : $" (exit code {failure.ExitCode})")}";
                }

                Note($"{name} {what}{(reason is null ? "." : $": {reason}.")}", "error", failure.Log, failure.Lines);
                return false;
        }
    }

    /// <summary>Sends the whole state every few seconds for as long as the page listens.</summary>
    private Task EventsAsync(HttpContext context) => Guarded(
        context,
        async _ => {
            StartEvents(context);
            while (!context.RequestAborted.IsCancellationRequested) {
                // A workspace of its own each time, so edits to the config and to orihosts.json show without a restart.
                using (HostWorkspace workspace = _workspaces()) {
                    await SendAsync(
                        context,
                        "state",
                        JsonSerializer.Serialize(await StateAsync(workspace, context.RequestAborted), Json.StateJson));
                }

                await Task.Delay(TimeSpan.FromSeconds(3), context.RequestAborted);
            }
        });

    private static void StartEvents(HttpContext context)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers["X-Accel-Buffering"] = "no";
    }

    private static async Task SendAsync(HttpContext context, string name, string data)
    {
        await context.Response.WriteAsync($"event: {name}\ndata: {data}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext context, JsonTypeInfo<T> type)
    {
        if (context.Request.ContentLength is null or 0) {
            return default;
        }

        try {
            return await JsonSerializer.DeserializeAsync(context.Request.Body, type, context.RequestAborted);
        }
        catch (JsonException) {
            throw new BadRequestException("The request is not the JSON this address expects.");
        }
    }

    private static Task Write<T>(HttpContext context, T value, JsonTypeInfo<T> type)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(value, type), context.RequestAborted);
    }

    /// <summary>Runs a request with a workspace of its own, turning the refusals a person can act on into an answer.</summary>
    private async Task Guarded(HttpContext context, Func<HostWorkspace, Task> body)
    {
        try {
            using HostWorkspace workspace = _workspaces();
            await body(workspace);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) {
            // The page went away.
        }
        catch (Exception e) when (!context.Response.HasStarted && StatusFor(e) is { } status) {
            context.Response.StatusCode = status;
            await Write(context, new ErrorJson(e.Message), Json.ErrorJson);
        }
    }

    private static int? StatusFor(Exception e) => e switch {
        BadRequestException or ConfigException or UsageException => StatusCodes.Status400BadRequest,
        HostNotFoundException => StatusCodes.Status404NotFound,
        HostRefusedException => StatusCodes.Status409Conflict,
        _ => null,
    };

    private sealed class BadRequestException(string message) : Exception(message);
}
