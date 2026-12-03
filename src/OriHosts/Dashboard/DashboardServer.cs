using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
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
using OriHosts.Io;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Platform;
using OriHosts.Security;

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

    private void Note(string message, string level = "info")
    {
        _activity.Enqueue(new ActivityJson(DateTime.Now, level, message));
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

        app.MapGet("/api/version", context => Write(context, new VersionJson(Version()), Json.VersionJson));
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

                    lifecycle.Launch(preparation);
                    Note($"Starting {preparation.Plan.Name}.");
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
                    EnsureMayTouch(workspace, host, request.Force);
                    HostLifecycle lifecycle = _lifecycles(workspace);
                    var options = new StartOptions { Force = MayForce(workspace, request.Force) };
                    Func<StartPreparation> prepare;
                    if (host.Protected) {
                        prepare = () => lifecycle.Prepare(host.Name, options);
                    }
                    else if (host.Kind == HostKind.Dev && host.Entry is { } entry) {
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

                    lifecycle.Launch(Prepare(workspace, prepare));
                    Note($"Restarting {host.Name}.");
                    context.Response.StatusCode = StatusCodes.Status202Accepted;
                    await Write(context, new MessageJson($"Restarting {host.Name}."), Json.MessageJson);
                }));

        app.MapGet(
            "/api/logs",
            context => Guarded(
                context,
                async workspace => {
                string? file = await LogFileAsync(workspace, context);
                int tail = int.TryParse(context.Request.Query["tail"], out int wanted) ? Math.Clamp(wanted, 1, 2000) : 200;
                    IReadOnlyList<string> lines = file is null ? [] : [.. LogTailer.Tail(file, tail).Select(l => Redactor.Redact(l).Value)];
                    await Write(context, new LogJson(file, lines), Json.LogJson);
                }));

        app.MapGet(
            "/api/logs/stream",
            context => Guarded(
                context,
                async workspace => {
                string file = await LogFileAsync(workspace, context) ?? throw new HostNotFoundException("No log found for that host.");
                    StartEvents(context);
                    await foreach (string line in LogTailer.FollowAsync(file, 0, context.RequestAborted)) {
                        await SendAsync(context, "line", JsonSerializer.Serialize(Redactor.Redact(line).Value, Json.String));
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
                        foreach (RunningHost? host in running.Where(h => h.Kind == HostKind.Dev &&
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
                    IReadOnlyList<ListenerJson> listeners = [.. snapshot.Listeners
                        .OrderBy(l => l.Port)
                        .Select(l => new ListenerJson(
                            l.Port,
                            l.Address,
                            l.Pid,
                            snapshot.Processes.TryGetValue(l.Pid, out ProcessInfo? process) ? process.Name : "",
                            hosts.FirstOrDefault(h => h.Pid == l.Pid)?.Name,
                            l.Address is "0.0.0.0" or "::"))];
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
    }

    private static string Version() =>
        typeof(DashboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ??
        "0.0.0";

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
            hosts.Any(h => h.Kind == HostKind.Dev && h.Entry is not null && PathUtil.SamePath(h.Entry.ProjectFile, e.ProjectFile)),
            config.Protected.Any(p => !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(e.ProjectDir, p.Path!))))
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

    private static async Task<string?> LogFileAsync(HostWorkspace workspace, HttpContext context)
    {
        string name = context.Request.Query["name"].ToString();
        if (string.IsNullOrWhiteSpace(name)) {
            throw new BadRequestException("Say which host: ?name=…");
        }

        RunningHost? running =
            (await workspace.RunningAsync(name, all: true, health: false, cancellation: context.RequestAborted)).FirstOrDefault();
        CatalogEntry? entry = running?.Entry ?? workspace.FindEntries(name).FirstOrDefault();
        IReadOnlyList<LogFile> files = new LogLocator(workspace.Paths.LogDir).Find(running?.Name ?? name, entry, running);
        string source = context.Request.Query["source"].ToString();
        LogFile? file = source switch {
            "errors" => files.FirstOrDefault(f => f.Source == LogSource.CapturedErrors),
            "app" => files.FirstOrDefault(f => f.Source == LogSource.App),
            _ => files.FirstOrDefault(f => f.Source == LogSource.Captured) ?? files.FirstOrDefault(),
        };
        return file?.Path;
    }

    /// <summary>The dashboard acts on protected hosts only when the user config allows it and the page asked for it.</summary>
    private static bool MayForce(HostWorkspace workspace, bool asked) => asked && workspace.Config.Dashboard.AllowForce;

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
                StartupResult result = await lifecycle.WaitAsync(
                    lifecycle.Launch(preparation),
                    TimeSpan.FromSeconds(workspace.Config.Start.TimeoutSec));
                if (result.Outcome is not (StartupOutcome.Up or StartupOutcome.Running)) {
                    var rest = keys.SkipWhile(k => k != key).Skip(1).ToList();
                    Note(
                        $"{entry.Name} did not come up " +
                        $"({(result.Outcome == StartupOutcome.Failed ? "it stopped; see its log" : "still starting")})." +
                        $"{(rest.Count > 0 ? $" Not started: {string.Join(", ", rest)}." : "")}",
                        "error");
                    return;
                }

                Note($"{entry.Name} is {(result.Outcome == StartupOutcome.Up ? "up" : "running")}.");
            }
        }
        catch (Exception e) when (e is HostRefusedException or HostNotFoundException or ConfigException or UsageException) {
            Note(e.Message, "error");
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
