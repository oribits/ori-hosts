using System.Security.AccessControl;
using System.Security.Principal;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Housekeeping;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Monitoring;
using OriHosts.Platform;
using OriHosts.State;
using OriHosts.Tools;

namespace OriHosts.Core.Tests;

public class BuildOutputCleanerTests
{
    [Fact]
    public void Only_bin_and_obj_beside_a_project_go_and_busy_ones_stay()
    {
        using var temp = new TempFolder();
        temp.Write(Path.Combine("shop", "Shop.csproj"), "<Project />");
        temp.Write(Path.Combine("shop", "bin", "Debug", "Shop.dll"), new string('x', 2048));
        temp.Write(Path.Combine("shop", "obj", "project.assets.json"), "{}");
        temp.Write(Path.Combine("worker", "Worker.csproj"), "<Project />");
        string busyApp = temp.Write(Path.Combine("worker", "bin", "Debug", "Worker.exe"), "x");
        temp.Write(Path.Combine("notes", "bin", "keep.txt"), "not build output: no project beside it");
        temp.Write(Path.Combine("shop", "node_modules", "pkg", "Pkg.csproj"), "<Project />");
        temp.Write(Path.Combine("shop", "node_modules", "pkg", "bin", "x.dll"), "x");

        CleanPlan plan = BuildOutputCleaner.Plan(temp.Root, new UserConfig(), [Make.Host("worker", 7, app: busyApp)], force: false);

        Assert.Equal([temp.PathTo("shop", "bin"), temp.PathTo("shop", "obj")], plan.Targets.Select(t => t.Path));
        Assert.True(plan.TotalBytes >= 2048);
        KeptFolder kept = Assert.Single(plan.Kept);
        Assert.Equal((temp.PathTo("worker", "bin"), "worker", 7), (kept.Path, kept.HostName, kept.Pid));

        Assert.All(plan.Targets, t => Assert.Null(BuildOutputCleaner.Delete(t)));
        Assert.False(Directory.Exists(temp.PathTo("shop", "bin")));
        Assert.True(File.Exists(temp.PathTo("notes", "bin", "keep.txt")));
        Assert.True(File.Exists(busyApp));
    }

    [Fact]
    public void The_build_output_of_a_helper_process_under_a_started_run_is_kept_too()
    {
        using var temp = new TempFolder();
        string project = temp.Write(Path.Combine("Shop.Web", "Shop.Web.csproj"), "<Project />");
        string web = temp.Write(Path.Combine("Shop.Web", "bin", "Debug", "Shop.Web.exe"), "x");
        temp.Write(Path.Combine("Shop.Helper", "Shop.Helper.csproj"), "<Project />");
        string helper = temp.Write(Path.Combine("Shop.Helper", "bin", "Debug", "Shop.Helper.exe"), "x");

        // A supervisor (200) runs dotnet run (201), whose app (202) starts a helper of another project (203).
        var processes = new Dictionary<int, ProcessInfo>();
        Process(200, 1, @"C:\Tools\orihosts\orihosts.exe", "orihosts supervise");
        Process(201, 200, @"C:\dotnet\dotnet.exe", "dotnet run");
        Process(202, 201, web, "");
        Process(203, 202, helper, "");
        var run = new RunState {
            Id = "shop",
            Name = "shop",
            Project = project,
            WorkingDirectory = temp.PathTo("Shop.Web"),
            Log = "shop.log",
            ErrorLog = "shop.err.log",
            SupervisorPid = 200,
            ChildPid = 201,
        };
        var config = new UserConfig { Roots = [temp.Root] };
        var discovery = new HostDiscovery(new DotNetAppIdentifier(_ => true));
        IReadOnlyList<RunningHost> hosts = discovery.Discover(new DiscoveryInput(config, processes, [], [], [run]), all: true);

        CleanPlan plan = BuildOutputCleaner.Plan(temp.Root, config, hosts, force: false);

        Assert.Empty(plan.Targets);
        var kept = plan.Kept.Select(k => (k.Path, k.Pid)).Order().ToList();
        Assert.Equal([(temp.PathTo("Shop.Helper", "bin"), 203), (temp.PathTo("Shop.Web", "bin"), 202)], kept);

        void Process(int pid, int parent, string exe, string commandLine) =>
            processes[pid] = new ProcessInfo {
                Pid = pid,
                ParentPid = parent,
                Name = Path.GetFileName(exe),
                ExecutablePath = exe,
                RawCommandLine = commandLine,
                Started = new DateTime(2026, 1, 5, 9, 0, 0).AddMinutes(pid - 200),
            };
    }

    [Fact]
    public void Protected_folders_are_refused_or_skipped_unless_forced()
    {
        using var temp = new TempFolder();
        temp.Write(Path.Combine("prod", "Shop.csproj"), "<Project />");
        temp.Write(Path.Combine("prod", "bin", "Shop.dll"), "x");
        temp.Write(Path.Combine("dev", "Shop.csproj"), "<Project />");
        temp.Write(Path.Combine("dev", "bin", "Shop.dll"), "x");
        var config = new UserConfig();
        config.Protected.Add(new ProtectedHostConfig { Name = "prod", Path = temp.PathTo("prod") });

        Assert.Throws<HostRefusedException>(() => BuildOutputCleaner.Plan(temp.PathTo("prod"), config, [], force: false));
        Assert.Equal([temp.PathTo("dev", "bin")], BuildOutputCleaner.Plan(temp.Root, config, [], force: false).Targets.Select(t => t.Path));
        Assert.Equal(2, BuildOutputCleaner.Plan(temp.Root, config, [], force: true).Targets.Count);
    }
}

public class BuildServersTests
{
    [Fact]
    public void Servers_and_running_builds_are_recognised()
    {
        var inspector = new FakeProcessInspector();
        inspector.Add(
            1,
            @"C:\dotnet\dotnet.exe",
            @"dotnet C:\dotnet\sdk\11.0.100\MSBuild.dll /nologo /nodemode:1 /nodeReuse:true",
            memoryMb: 300);
        inspector.Add(2, @"C:\dotnet\sdk\11.0.100\Roslyn\bincore\VBCSCompiler.exe", memoryMb: 500);
        inspector.Add(3, @"C:\dotnet\dotnet.exe", "dotnet build Shop.slnx");
        inspector.Add(4, @"C:\dotnet\dotnet.exe", "dotnet run --project Shop");

        IReadOnlyList<BuildServer> servers = BuildServers.Find(inspector.Processes);

        Assert.Equal(
            [(BuildServers.MsBuildNode, 1, 300L), ("compiler server", 2, 500L)],
            servers.OrderBy(s => s.Pid).Select(s => (s.Kind, s.Pid, s.MemoryMb)));
        Assert.Equal([3], BuildServers.BuildsRunning(inspector.Processes));
    }
}

public class SnapshotDifferTests
{
    [Fact]
    public void Starts_stops_and_status_changes_are_reported_after_the_first_look()
    {
        var differ = new SnapshotDiffer();
        var at = new DateTime(2026, 1, 5, 9, 0, 0);
        RunningHost shop = Make.Host("shop", 1);
        shop.Status = HostStatus.Up;

        Assert.Empty(differ.Next([shop, Make.Host("billing", 2)], at));

        RunningHost shopNow = Make.Host("shop", 1);
        shopNow.Status = HostStatus.Error;
        IReadOnlyList<HostEvent> events = differ.Next([shopNow, Make.Host("worker", 3)], at);

        Assert.Equal(
            [(HostEventKind.Started, "worker"), (HostEventKind.Stopped, "billing"), (HostEventKind.StatusChanged, "shop")],
            events.Select(e => (e.Kind, e.Name)));
        Assert.Equal((HostStatus.Up, HostStatus.Error), (events[2].From, events[2].To));
    }
}

public class DoctorTests
{
    private static readonly DateTime Now = new(2026, 1, 9, 9, 0, 0);

    private static DoctorContext Context(
        UserConfig? config = null,
        IReadOnlyList<CatalogEntry>? catalog = null,
        IReadOnlyList<RunningHost>? hosts = null,
        FakeProcessInspector? processes = null,
        IReadOnlyList<Listener>? listeners = null,
        IReadOnlyList<RunState>? states = null,
        FakeCommandRunner? runner = null,
        DateTime? scannedAt = null) => new(
            config ?? new UserConfig(),
            new CatalogSnapshot(new DateTimeOffset(scannedAt ?? Now), catalog ?? []),
            hosts ?? [],
            (processes ?? new FakeProcessInspector()).Processes,
            listeners ?? [],
            states ?? [],
            runner ?? new FakeCommandRunner(),
            new FakeProcessKiller(),
            Now);

    private static IReadOnlyList<Finding> Run<T>(DoctorContext context) where T : ICheck, new() => [.. new T().Run(context)];

    [Fact]
    public void A_protected_host_that_is_down_is_a_problem()
    {
        var config = new UserConfig();
        var up = new ProtectedHostConfig { Name = "shop-prod", Ports = [7462] };
        config.Protected.AddRange(
            [up, new ProtectedHostConfig { Name = "billing-prod", Ports = [7562], Note = "Start it with its script." }]);
        var running = new RunningHost {
            Name = "shop-prod",
            Pid = 5,
            Kind = HostKind.Protected,
            App = "x",
            Guard = up,
            Launcher = new Launcher(null, "-"),
            Status = HostStatus.Up,
            Health = new HealthResult(200, 40, null),
        };

        IReadOnlyList<Finding> findings = Run<ProtectedDownCheck>(Context(config, hosts: [running]));

        Assert.Equal([Severity.Ok, Severity.Problem], findings.Select(f => f.Severity));
        Assert.Contains("billing-prod is not running. Start it with its script.", findings[1].Message);
    }

    [Fact]
    public void Ports_claimed_by_the_same_projects_share_a_line()
    {
        IReadOnlyList<CatalogEntry> catalog =
        [
            Make.Entry("shop", @"C:\Code\shop", 7451, 7452),
            Make.Entry("shop-copy", @"C:\Code\shop-copy", 7451, 7452),
            Make.Entry("billing", @"C:\Code\billing", 7461),
            Make.Entry("worker", @"C:\Code\worker", 7461),
            Make.Entry("alone", @"C:\Code\alone", 7471),
        ];
        IReadOnlyList<Finding> findings = Run<PortClashCheck>(Context(catalog: catalog));

        Assert.Equal(
            ["Ports 7451, 7452 are claimed by shop, shop-copy.", "Port 7461 is claimed by billing, worker."],
            findings.Select(f => f.Message));
        Assert.Equal(
            Severity.Ok,
            Assert.Single(Run<PortClashCheck>(Context(catalog: [Make.Entry("alone", @"C:\Code\alone", 7471)]))).Severity);
    }

    [Fact]
    public void A_claimed_port_held_by_someone_else_is_reported_but_not_by_its_own_project()
    {
        CatalogEntry shop = Make.Entry("shop", @"C:\Code\shop", 7451);
        CatalogEntry billing = Make.Entry("billing", @"C:\Code\billing", 7461);
        var processes = new FakeProcessInspector();
        processes.Add(9, @"C:\Tools\squatter.exe");

        IReadOnlyList<Finding> findings = Run<ClaimedPortHeldCheck>(Context(
            catalog: [shop, billing],
            hosts: [Make.Host("shop", 8, entry: shop, ports: 7451)],
            processes: processes,
            listeners: [new Listener(8, 7451, "127.0.0.1"), new Listener(9, 7461, "127.0.0.1")]));

        Assert.Equal(
            "Port 7461, claimed by billing, is held by squatter.exe (pid 9): billing can't start on it.",
            Assert.Single(findings).Message);
    }

    [Fact]
    public void A_launcher_with_no_app_is_an_orphan_and_its_command_line_is_redacted()
    {
        var processes = new FakeProcessInspector();
        processes.Add(20, @"C:\dotnet\dotnet.exe", "dotnet run --project Shop --api-key made-up-key", started: Now.AddHours(-2));
        processes.Add(21, @"C:\dotnet\dotnet.exe", "dotnet watch run");
        var launched = new RunningHost {
            Name = "shop",
            Pid = 22,
            Kind = HostKind.Dev,
            App = "x",
            Launcher = new Launcher(21, Launcher.DotnetWatch),
        };

        Finding finding = Assert.Single(Run<OrphanLauncherCheck>(Context(hosts: [launched], processes: processes)));

        Assert.Contains("pid 20 (2h 0m)", finding.Message);
        Assert.DoesNotContain("made-up-key", finding.Message);
    }

    [Fact]
    public void Every_launcher_of_a_dotnet_watch_chain_belongs_to_its_host_running_or_pending()
    {
        const string sdkDotnet = @"C:\Program Files\dotnet\dotnet.exe";
        const string watchDll =
            @"""C:\Program Files\dotnet\sdk\11.0.100\DotnetTools\dotnet-watch\11.0.100\tools\net11.0\any\dotnet-watch.dll""";
        var processes = new FakeProcessInspector();

        // shop runs: dotnet watch, its dotnet-watch.dll, the dotnet run it starts, then the app.
        processes.Add(30, sdkDotnet, "dotnet watch --non-interactive run");
        processes.Add(31, sdkDotnet, $"dotnet {watchDll} --non-interactive run", parent: 30);
        processes.Add(32, sdkDotnet, "dotnet run --no-build -e DOTNET_WATCH=1", parent: 31);
        processes.Add(33, @"C:\Code\shop\bin\Debug\net11.0\Shop.exe", parent: 32);

        // billing builds: its host is the dotnet watch, and the dotnet-watch.dll under it has no app yet.
        processes.Add(40, sdkDotnet, "dotnet watch --non-interactive run");
        processes.Add(41, sdkDotnet, $"dotnet {watchDll} --non-interactive run", parent: 40);
        var shop = new RunningHost {
            Name = "shop",
            Pid = 33,
            Kind = HostKind.Dev,
            App = "x",
            Launcher = new Launcher(30, Launcher.DotnetWatch),
        };
        var billing = new RunningHost {
            Name = "billing",
            Pid = 40,
            Kind = HostKind.Dev,
            App = "x",
            Launcher = new Launcher(null, Launcher.DotnetWatch),
            Pending = true,
        };

        Assert.Empty(Run<OrphanLauncherCheck>(Context(hosts: [shop, billing], processes: processes)));
    }

    [Fact]
    public void Exposed_worktree_long_running_and_unhealthy_hosts_are_warned_about()
    {
        var exposed = new RunningHost {
            Name = "open",
            Pid = 1,
            Kind = HostKind.Dev,
            App = "x",
            Exposed = true,
            Launcher = new Launcher(null, "-"),
            Started = Now.AddHours(-1),
        };
        var tree = new RunningHost {
            Name = "shop@spike",
            Pid = 2,
            Kind = HostKind.Worktree,
            App = "x",
            Launcher = new Launcher(null, "-"),
            Started = Now.AddHours(-5),
        };
        var old = new RunningHost {
            Name = "old",
            Pid = 3,
            Kind = HostKind.Dev,
            App = "x",
            Launcher = new Launcher(null, "-"),
            Started = Now.AddDays(-4),
            Status = HostStatus.Error,
            Health = new HealthResult(500, 12, null),
        };
        DoctorContext context = Context(hosts: [exposed, tree, old]);

        Assert.Contains("open (pid 1) listens on every network interface", Assert.Single(Run<ExposedCheck>(context)).Message);
        Assert.Contains("shop@spike (pid 2) runs from a worktree: up 5h 0m", Assert.Single(Run<WorktreeHostCheck>(context)).Message);
        Assert.Equal("old (pid 3) has been up 4d 0h.", Assert.Single(Run<LongRunningCheck>(context)).Message);
        Assert.Equal("old (pid 3) answers: error 500", Assert.Single(Run<UnhealthyCheck>(context)).Message);
    }

    [Fact]
    public void Tooling_checks_read_the_certificate_the_build_servers_and_the_catalogs_age()
    {
        var failing = new FakeCommandRunner { Answer = _ => new CommandResult(8, "", "") };
        Assert.Equal(Severity.Problem, Assert.Single(Run<DevCertCheck>(Context(runner: failing))).Severity);
        Assert.EndsWith(" dev-certs https --check --trust", Assert.Single(failing.Calls));

        // dotnet that did not start or finish says nothing about the certificate: a warning, not a problem.
        var absent = new FakeCommandRunner { Answer = _ => new CommandResult(-1, "", "dotnet could not be started.") };
        Finding unchecked_ = Assert.Single(Run<DevCertCheck>(Context(runner: absent)));
        Assert.Equal(Severity.Warning, unchecked_.Severity);
        Assert.Contains("could not be checked", unchecked_.Message);
        Assert.Equal(Severity.Ok, Assert.Single(Run<DevCertCheck>(Context())).Severity);

        var processes = new FakeProcessInspector();
        processes.Add(1, @"C:\dotnet\VBCSCompiler.exe", memoryMb: 1600);
        Assert.Equal(Severity.Warning, Assert.Single(Run<BuildServerMemoryCheck>(Context(processes: processes))).Severity);

        Assert.Equal(Severity.Warning, Assert.Single(Run<CatalogFreshnessCheck>(Context(scannedAt: Now.AddDays(-8)))).Severity);
        IReadOnlyList<Finding> gone = Run<CatalogFreshnessCheck>(Context(catalog: [Make.Entry("vanished", @"C:\Code\vanished")]));
        Assert.Contains("1 catalog project is gone (vanished)", Assert.Single(gone).Message);
    }

    [Fact]
    public void Records_of_hosts_that_are_gone_are_stale()
    {
        var state = new RunState {
            Id = "shop",
            Name = "shop",
            WorkingDirectory = @"C:\Code\shop",
            Log = "a",
            ErrorLog = "b",
            SupervisorPid = 99,
        };

        Assert.Contains("1 record of hosts", Assert.Single(Run<StaleStateCheck>(Context(states: [state]))).Message);
    }
}

public class LaunchTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\Program Files\dotnet\", @"""C:\Program Files\dotnet\\""")]
    [InlineData("say \"hi\"", @"""say \""hi\""""")]
    [InlineData(@"C:\Code\shop\Shop.csproj", @"C:\Code\shop\Shop.csproj")]
    public void Arguments_are_quoted_the_way_windows_splits_them(string argument, string expected) =>
        Assert.Equal(expected, WindowsCommandLine.Quote(argument));

    [Fact]
    public void A_plan_survives_its_file()
    {
        using var temp = new TempFolder();
        var plan = new LaunchPlan {
            Id = "shop",
            Name = "shop",
            File = "dotnet",
            Arguments = ["run", "--project", @"C:\Code\shop\Shop.csproj"],
            WorkingDirectory = @"C:\Code\shop",
            Environment = new Dictionary<string, string> { ["A"] = "1" },
            Log = temp.PathTo("logs", "shop.log"),
            ErrorLog = temp.PathTo("logs", "shop.err.log"),
            StateDirectory = temp.PathTo("state"),
            Watch = true,
        };

        LaunchPlan read = LaunchPlanFile.Read(LaunchPlanFile.Write(plan));

        Assert.Equal(plan.Arguments, read.Arguments);
        Assert.Equal("1", read.Environment["A"]);
        Assert.True(read.Watch);
        Assert.Equal(@"dotnet run --project C:\Code\shop\Shop.csproj", read.Display);
    }

    [Fact]
    public void Previous_log_names_follow_the_log()
    {
        Assert.Equal(@"C:\logs\shop.previous.log", LogNames.Previous(@"C:\logs\shop.log"));
        Assert.Equal(@"C:\logs\shop.err.previous.log", LogNames.Previous(@"C:\logs\shop.err.log"));
    }

    [Fact]
    public void State_ids_are_safe_file_names() =>
        Assert.Equal("billing_Api_fix", RunStateStore.IdFor("billing/Api@fix"));

    [Fact]
    public void A_record_that_may_not_be_read_is_left_out_not_thrown()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        using var temp = new TempFolder();
        var store = new RunStateStore(temp.PathTo("state"));
        RunState Record(string id) =>
            new() { Id = id, Name = id, WorkingDirectory = @"C:\Code\shop", Log = id + ".log", ErrorLog = id + ".err.log" };
        store.Save(Record("shop"));
        store.Save(Record("worker"));

        // Reading the worker's record is denied to this user.
        var file = new FileInfo(store.FileFor("worker"));
        FileSecurity security = file.GetAccessControl();
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        try {
            Assert.Equal(["shop"], store.All().Select(s => s.Id));
            Assert.Null(store.Get("worker"));
        }
        finally {
            security.RemoveAccessRule(deny);
            file.SetAccessControl(security);
        }
    }
}

public class LogTests
{
    [Fact]
    public void Tail_gives_the_last_lines_and_follow_gives_what_comes_after()
    {
        using var temp = new TempFolder();
        string file = temp.Write("app.log", string.Join('\n', Enumerable.Range(1, 500).Select(i => $"line {i}")) + "\n");

        Assert.Equal(["line 498", "line 499", "line 500"], LogTailer.Tail(file, 3));
        Assert.Empty(LogTailer.Tail(temp.PathTo("missing.log"), 3));
    }

    [Fact]
    public async Task Follow_keeps_reading_as_the_file_grows()
    {
        using var temp = new TempFolder();
        string file = temp.Write("app.log", "first\n");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<string>();

        await foreach (string line in LogTailer.FollowAsync(file, 5, stop.Token)) {
            seen.Add(line);
            if (seen.Count == 1) {
                await File.AppendAllTextAsync(file, "second\nthird\n", stop.Token);
            }
            else if (seen.Count == 3) {
                break;
            }
        }

        Assert.Equal(["first", "second", "third"], seen);
    }

    [Fact]
    public void Captured_logs_come_first_and_empty_ones_are_left_out()
    {
        using var temp = new TempFolder();
        var locator = new LogLocator(temp.PathTo("logs"));
        temp.Write(Path.Combine("logs", "shop.log"), "started");
        temp.Write(Path.Combine("logs", "shop.err.log"), "");
        temp.Write(Path.Combine("shop", "App_Data", "logs", "old.log"), "old");
        string newest = temp.Write(Path.Combine("shop", "App_Data", "logs", "new.log"), "new");
        File.SetLastWriteTime(temp.PathTo("shop", "App_Data", "logs", "old.log"), DateTime.Now.AddDays(-1));

        IReadOnlyList<LogFile> files = locator.Find("shop", Make.Entry("shop", temp.PathTo("shop")), null);

        Assert.Equal(
            [(LogSource.Captured, temp.PathTo("logs", "shop.log")), (LogSource.App, newest)],
            files.Select(f => (f.Source, f.Path)));
    }
}
