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

    private async Task<StartupResult> WaitAsync(Health.IHealthProbe probe, WaitTarget target, WaitOptions options)
    {
        using var workspace = new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer) { Probe = probe };
        return await new HostLifecycle(workspace, new FakeDetachedSpawner(), new SelfCommand("orihosts", [])).WaitAsync(target, options);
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

    public void Dispose() => _temp.Dispose();
}
