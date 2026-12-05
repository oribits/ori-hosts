using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Platform;
using OriHosts.State;

namespace OriHosts.Core.Tests;

/// <summary>Waiting for a host that is already started: what counts as ready, and what ends the wait early.</summary>
public sealed class WaitTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly AppPaths _paths;
    private readonly FakeProcessInspector _processes = new();
    private readonly FakePortInspector _ports = new();
    private readonly FakeProcessKiller _killer = new();
    private readonly string _project;
    private readonly string _app;

    public WaitTests()
    {
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _project = _temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7811");
        _app = _temp.PathTo("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.exe");

        // A .NET app is an executable with its runtimeconfig beside it.
        _temp.Write(Path.Combine("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.runtimeconfig.json"), "{}");
        UserConfigLoader.Save(new UserConfig { Roots = [_temp.PathTo("code")] }, _paths.UserConfigFile);
    }

    private async Task<StartupResult> WaitAsync(
        Health.IHealthProbe probe,
        WaitTarget target,
        WaitOptions options,
        TimeProvider? time = null)
    {
        using var workspace = new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer) { Probe = probe };
        var lifecycle = new HostLifecycle(workspace, new FakeDetachedSpawner(), new SelfCommand("orihosts", [])) {
            Time = time ?? TimeProvider.System,
        };
        return await lifecycle.WaitAsync(target, options);
    }

    private WaitTarget Shop(int? supervisor = null) =>
        new("shop", Path.GetDirectoryName(_project)!, _project, Since: null, supervisor, ExpectsPort: true);

    private void RunShop(string app, int pid = 41, int parent = 1)
    {
        _processes.Add(pid, app, "Shop.Web.exe", parent);
        _ports.Open.Add(new Listener(pid, 7811, "127.0.0.1"));
        _killer.Running.Add(pid);
    }

    /// <summary>Answers with each code in turn, then with the last one for ever.</summary>
    private sealed class AnswersInTurn(params int[] codes) : Health.IHealthProbe
    {
        private int _asked;

        public Task CheckAsync(IReadOnlyList<RunningHost> hosts, TimeSpan timeout, CancellationToken cancellation = default)
        {
            int code = codes[Math.Min(_asked++, codes.Length - 1)];
            foreach (RunningHost host in hosts.Where(h => !h.Pending)) {
                host.Status = code < 500 ? HostStatus.Up : HostStatus.Error;
                host.Health = new HealthResult(code, 5, null);
                host.Url ??= host.Urls.FirstOrDefault();
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Healthy_keeps_waiting_through_a_500_and_ends_unhealthy()
    {
        RunShop(_app);

        StartupResult recovered =
            await WaitAsync(new AnswersInTurn(500, 200), Shop(), new WaitOptions(TimeSpan.FromSeconds(10), Healthy: true));
        Assert.Equal(StartupOutcome.Up, recovered.Outcome);
        Assert.Equal(200, recovered.Host!.Health!.Code);

        StartupResult failing =
            await WaitAsync(new FakeHealthProbe { Code = 500 }, Shop(), new WaitOptions(TimeSpan.Zero, Healthy: true));
        Assert.Equal(StartupOutcome.Unhealthy, failing.Outcome);
        Assert.Equal(500, failing.Host!.Health!.Code);
    }

    [Fact]
    public async Task Without_healthy_any_answer_is_up()
    {
        RunShop(_app);

        StartupResult result = await WaitAsync(new FakeHealthProbe { Code = 500 }, Shop(), new WaitOptions(TimeSpan.Zero));

        Assert.Equal(StartupOutcome.Up, result.Outcome);
    }

    [Fact]
    public async Task Wait_ends_at_once_when_the_watch_build_failed()
    {
        // Its supervisor (90) and the dotnet watch under it (91): no app, and the record says the build failed.
        _processes.Add(90, @"C:\Tools\orihosts\orihosts.exe");
        _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet watch --non-interactive run --project {_project}", parent: 90);
        _killer.Running.Add(90);
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = "shop",
            Name = "shop",
            Project = _project,
            WorkingDirectory = Path.GetDirectoryName(_project)!,
            Watch = true,
            Log = "shop.log",
            ErrorLog = "shop.err.log",
            SupervisorPid = 90,
            ChildPid = 91,
            Started = DateTimeOffset.Now,
            Phase = WatchPhase.BuildFailed,
            PhaseAt = DateTimeOffset.Now,
        });

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)));

        Assert.Equal(StartupOutcome.BuildFailed, result.Outcome);
        Assert.Equal((91, true), (result.Host!.Pid, result.Host.Pending));
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_app_is_matched_by_its_project_not_by_a_folder_above_it()
    {
        // A worktree copy of shop, which sits at the root of its repository, runs; shop itself does not.
        string tree = Path.Combine("code", "shop", ".claude", "worktrees", "fix-cart");
        _temp.Write(Path.Combine(tree, ".git"), "gitdir: elsewhere");
        _temp.WriteProject(tree, "Shop.Web", "http://localhost:7811");
        _temp.Write(Path.Combine(tree, "bin", "Debug", "net11.0", "Shop.Web.runtimeconfig.json"), "{}");
        RunShop(_temp.PathTo(tree, "bin", "Debug", "net11.0", "Shop.Web.exe"));

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(), new WaitOptions(TimeSpan.Zero));

        // The copy's app is under shop's folder, but it is not shop: nothing of shop runs.
        Assert.Equal(StartupOutcome.Failed, result.Outcome);
        Assert.Null(result.Host);
    }

    // When the shop's files were last saved, before the run below.
    private static readonly DateTimeOffset Saved = new(2026, 1, 5, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// shop under dotnet watch, started by this tool: its supervisor (90), the dotnet watch under it (91) and the app
    /// (41), which answers on 7811. Every file of the project was last written at <see cref="Saved"/>.
    /// </summary>
    private void WatchShop(string? phase, DateTimeOffset? rebuildAt, bool lastBuildFailed = false, bool watch = true)
    {
        _processes.Add(90, @"C:\Tools\orihosts\orihosts.exe");
        _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet watch --non-interactive run --project {_project}", parent: 90);
        _killer.Running.Add(90);
        RunShop(_app, parent: 91);
        SaveAll(Saved);
        Record(phase, rebuildAt, lastBuildFailed, watch);
    }

    /// <summary>Every file of shop last written at a time.</summary>
    private void SaveAll(DateTimeOffset at)
    {
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(_project)!, "*", SearchOption.AllDirectories)) {
            File.SetLastWriteTimeUtc(file, at.UtcDateTime);
        }
    }

    /// <summary>What shop's supervisor would write: the phase, and when the last rebuild began.</summary>
    private void Record(string? phase, DateTimeOffset? rebuildAt, bool lastBuildFailed = false, bool watch = true) =>
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = "shop",
            Name = "shop",
            Project = _project,
            WorkingDirectory = Path.GetDirectoryName(_project)!,
            Watch = watch,
            Log = _temp.PathTo("home", "logs", "shop.log"),
            ErrorLog = _temp.PathTo("home", "logs", "shop.err.log"),
            Started = Saved.AddMinutes(30),
            SupervisorPid = 90,
            ChildPid = 91,
            Phase = phase,
            PhaseAt = rebuildAt ?? Saved.AddMinutes(30),
            RebuildAt = rebuildAt,
            LastBuildFailed = lastBuildFailed,
        });

    /// <summary>A file of shop saved at a time.</summary>
    private string Save(string relativePath, DateTimeOffset at)
    {
        string file = _temp.Write(Path.Combine("code", "shop", relativePath), "made-up content");
        File.SetLastWriteTimeUtc(file, at.UtcDateTime);
        return file;
    }

    [Fact]
    public async Task Wait_keeps_waiting_while_a_file_is_newer_than_the_last_rebuild_and_is_ready_once_watch_took_it_in()
    {
        // Watch rebuilt at 10:00 and runs that; Program.cs was saved at 10:05, and watch has not said so yet.
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt);
        Save("Program.cs", rebuilt.AddMinutes(5));
        var time = new FakeTime();

        // Watch sees the file and applies the change; then it is applied.
        time.OnPause = _ => Record(time.Pauses == 1 ? WatchPhase.Building : WatchPhase.Running, rebuilt.AddMinutes(6));

        StartupResult result =
            await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2), Healthy: true), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);

        // Once while the file was unseen, once while watch applied it: the app answered all along, and was not taken.
        Assert.Equal(2, time.Pauses);
        Assert.True(result.Elapsed < SourceChanges.NoticeTime, $"it took {result.Elapsed}");
    }

    [Fact]
    public async Task A_newer_file_watch_never_reacts_to_ends_the_wait_after_the_notice_time_and_is_named()
    {
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt);
        string page = Save(Path.Combine("Pages", "About.cshtml"), rebuilt.AddMinutes(5));
        var time = new FakeTime();

        StartupResult result =
            await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2), Healthy: true), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Equal(page, result.NotTakenIn);
        Assert.InRange(result.Elapsed, SourceChanges.NoticeTime, SourceChanges.NoticeTime + TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Files_in_bin_obj_node_modules_and_dot_folders_do_not_count()
    {
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt);
        foreach (string written in new[] {
            Path.Combine("bin", "Debug", "net11.0", "Shop.Web.dll"),
            Path.Combine("obj", "Debug", "net11.0", "Shop.Web.AssemblyInfo.cs"),
            Path.Combine("node_modules", "made-up", "index.js"),
            Path.Combine(".vs", "shop", "state.json"),
            ".editorconfig",
        }) {
            Save(written, rebuilt.AddMinutes(5));
        }

        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public async Task Files_the_app_writes_itself_do_not_count_only_source_files_do()
    {
        // Watch on SDK 11 reacts to these too ("File updated: .\App_Data\logs\app.log"), older SDKs do not: neither
        // changes what the app runs, and an app may write them on every request.
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt);
        foreach (string written in new[] {
            Path.Combine("App_Data", "logs", "app.log"),
            Path.Combine("App_Data", "shop.db"),
            Path.Combine("App_Data", "cache", "prices.html"),
            Path.Combine("logs", "app.log"),
            "shop.db",
            "shop.db-wal",
            "shop.sqlite",
            Path.Combine("wwwroot", "uploads", "photo.png"),
            Path.Combine("Data", "seed.json"),
            Path.Combine("docs", "notes.txt"),
            "Shop.Web.csproj.user",
        }) {
            Save(written, rebuilt.AddMinutes(5));
        }

        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public async Task A_file_whose_time_is_ahead_of_the_clock_does_not_hold_every_wait()
    {
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt);
        Save("Program.cs", DateTimeOffset.UtcNow.AddDays(1));
        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public void A_file_up_to_two_seconds_ahead_still_counts_and_one_further_ahead_does_not()
    {
        DateTimeOffset now = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        SaveAll(now.AddMinutes(-10));
        string folder = _temp.PathTo("code", "shop");

        string program = Save("Program.cs", now.AddSeconds(1));
        Assert.Equal(program, SourceChanges.NewerThan([folder], now.AddMinutes(-1), now: now));

        Save("Program.cs", now.AddSeconds(5));
        Assert.Null(SourceChanges.NewerThan([folder], now.AddMinutes(-1), now: now));
    }

    [Fact]
    public async Task A_record_from_a_supervisor_that_keeps_no_phase_is_waited_for_as_before_with_no_look_at_the_files()
    {
        // orihosts 0.1.0 under watch: no phase and no rebuild time in the record, and Program.cs newer than its start.
        WatchShop(phase: null, rebuildAt: null);
        Save("Program.cs", Saved.AddHours(2));
        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public void A_record_whose_supervisor_pid_was_taken_since_refuses_no_start_and_is_pruned()
    {
        // A record of shop whose supervisor (90) died; pid 90 now belongs to a process that started an hour after it.
        var recorded = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        _processes.Add(90, @"C:\Tools\other\other.exe", started: recorded.UtcDateTime.AddHours(1).ToLocalTime());
        _killer.Running.Add(90);
        var states = new RunStateStore(_paths.StateDir);
        RunState stale = new() {
            Id = "shop",
            Name = "shop",
            Project = _project,
            WorkingDirectory = Path.GetDirectoryName(_project)!,
            Log = "shop.log",
            ErrorLog = "shop.err.log",
            Started = recorded,
            SupervisorPid = 90,
            ChildPid = 91,
        };
        states.Save(stale);
        states.Save(stale with { Id = "shop-web", Name = "Shop.Web" });   // the same project, by another name
        using var workspace = new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer);
        var lifecycle = new HostLifecycle(workspace, new FakeDetachedSpawner(), new SelfCommand("orihosts", []));
        CatalogEntry entry = ProjectReader.Read(_project) with { Name = "shop" };

        Assert.NotNull(lifecycle.Prepare(entry, new StartOptions()).Plan);
        Assert.Equal(2, lifecycle.Prune());
        Assert.Empty(states.All());

        // The same record while its own supervisor runs, which started just before it wrote the record: refused.
        _processes.Add(90, @"C:\Tools\orihosts\orihosts.exe", started: recorded.UtcDateTime.AddSeconds(-0.3).ToLocalTime());
        states.Save(stale with { Id = "shop-web", Name = "Shop.Web" });
        Assert.Throws<HostRefusedException>(() => lifecycle.Prepare(entry, new StartOptions()));
        Assert.Equal(0, lifecycle.Prune());
    }

    [Fact]
    public async Task Without_watch_a_newer_file_changes_nothing()
    {
        WatchShop(WatchPhase.Running, rebuildAt: null, watch: false);
        Save("Program.cs", Saved.AddHours(2));
        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public async Task While_watch_applies_a_change_the_app_that_answers_is_not_ready()
    {
        // The change began at 10:00, after the app started, and is not applied yet; nothing was saved since.
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Building, rebuilt);
        var time = new FakeTime();
        time.OnPause = _ => Record(WatchPhase.Running, rebuilt);

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Equal(1, time.Pauses);
    }

    [Fact]
    public async Task A_change_that_did_not_build_still_ends_the_wait_at_once()
    {
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt, lastBuildFailed: true);
        Save("Program.cs", rebuilt.AddSeconds(-1));   // the change that did not build, which watch took in
        var time = new FakeTime();

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.BuildFailed, result.Outcome);
        Assert.Equal(0, time.Pauses);
    }

    [Fact]
    public async Task A_fix_saved_after_a_failed_build_is_waited_for_instead_of_the_old_errors()
    {
        DateTimeOffset rebuilt = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        WatchShop(WatchPhase.Running, rebuilt, lastBuildFailed: true);
        Save("Program.cs", rebuilt.AddMinutes(1));   // the fix, which watch has not seen yet
        var time = new FakeTime();
        time.OnPause = _ => Record(WatchPhase.Running, rebuilt.AddMinutes(2));   // it rebuilt, and the fix applied

        StartupResult result = await WaitAsync(new FakeHealthProbe(), Shop(supervisor: 90), new WaitOptions(TimeSpan.FromMinutes(2)), time);

        Assert.Equal(StartupOutcome.Up, result.Outcome);
        Assert.Null(result.NotTakenIn);
    }

    [Fact]
    public void The_folders_looked_in_are_the_projects_and_those_it_references()
    {
        string core = _temp.Write(Path.Combine("code", "shop-core", "Shop.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        _temp.Write(Path.Combine("code", "shop-data", "Shop.Data.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        _temp.Write(Path.Combine("code", "shop", "tools", "Shop.Tools.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(
            core,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="..\shop-data\Shop.Data.csproj" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(
            _project,
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <ProjectReference Include="..\shop-core\Shop.Core.csproj" />
                <ProjectReference Include="tools\Shop.Tools.csproj" />
                <ProjectReference Include="$(SharedDir)\Shop.Shared.csproj" />
                <ProjectReference Include="..\missing\Missing.csproj" />
              </ItemGroup>
            </Project>
            """);

        IReadOnlyList<string> folders = SourceChanges.Folders(_project);

        // tools is inside shop's folder already; a path built from a property, or one that is not there, is not followed.
        Assert.Equal([_temp.PathTo("code", "shop"), _temp.PathTo("code", "shop-core"), _temp.PathTo("code", "shop-data")], folders);
    }

    [Fact]
    public void A_look_through_a_folder_stops_at_the_first_newer_file_or_at_its_limit()
    {
        DateTimeOffset since = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        SaveAll(since.AddMinutes(-1));
        for (int i = 0; i < 20; i++) {
            Save(Path.Combine("Pages", $"Page{i:00}.cshtml"), since.AddMinutes(-1));
        }

        string wishlist = Save(Path.Combine("Pages", "Wishlist.razor"), since.AddMinutes(1));
        string folder = _temp.PathTo("code", "shop");

        Assert.Equal(wishlist, SourceChanges.NewerThan([folder], since));
        Assert.Null(SourceChanges.NewerThan([folder], since.AddMinutes(2)));
        Assert.Null(SourceChanges.NewerThan([folder], since, maxEntries: 10));   // gave up before it got to Wishlist.razor
    }

    public void Dispose() => _temp.Dispose();
}
