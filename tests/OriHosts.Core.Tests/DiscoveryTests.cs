using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Launch;
using OriHosts.Platform;
using OriHosts.State;

namespace OriHosts.Core.Tests;

/// <summary>A made-up machine: C:\Code holds the repositories, dotnet lives in C:\dotnet.</summary>
public class DiscoveryTests
{
    private const string Dotnet = @"C:\dotnet\dotnet.exe";
    private static readonly DateTime T0 = new(2026, 1, 5, 9, 0, 0);

    private readonly Dictionary<int, ProcessInfo> _processes = [];
    private readonly List<Listener> _listeners = [];
    private readonly List<CatalogEntry> _catalog = [];
    private readonly List<RunState> _started = [];
    private readonly UserConfig _config = new() { Roots = [@"C:\Code"] };

    // Every executable in this made-up machine is a .NET app unless it is dotnet itself or a shell.
    private readonly HostDiscovery _discovery = new(new DotNetAppIdentifier(path => !path.Contains("cmd", StringComparison.Ordinal)));

    private IReadOnlyList<RunningHost> Discover(bool all = false) =>
        _discovery.Discover(new DiscoveryInput(_config, _processes, _listeners, _catalog, _started), all);

    private void Process(int pid, string exe, string commandLine = "", int parent = 1, int startedAfterMinutes = 0, params int[] ports)
    {
        _processes[pid] = new ProcessInfo {
            Pid = pid,
            ParentPid = parent,
            Name = Path.GetFileName(exe),
            ExecutablePath = exe,
            RawCommandLine = commandLine,
            Started = T0.AddMinutes(startedAfterMinutes),
            WorkingSetBytes = 200 * 1048576L,
        };
        _listeners.AddRange(ports.Select(p => new Listener(pid, p, "127.0.0.1")));
    }

    private CatalogEntry Project(string name, string repo, string projectDir, string project, params string[] urls)
    {
        var entry = new CatalogEntry {
            Name = name,
            Project = project,
            ProjectFile = Path.Combine(projectDir, project + ".csproj"),
            ProjectDir = projectDir,
            Repo = repo,
            RepoName = Path.GetFileName(repo),
            Profiles = [new LaunchProfile("https", urls, "Development")],
        };
        _catalog.Add(entry);
        return entry;
    }

    private CatalogEntry Shop() =>
        Project(
            "shop",
            @"C:\Code\Acme\shop",
            @"C:\Code\Acme\shop\src\Shop.Web",
            "Shop.Web",
            "https://localhost:7462",
            "http://localhost:7461");

    [Fact]
    public void An_app_under_a_catalog_project_is_a_dev_host_with_its_profile_and_launcher()
    {
        Shop();
        Process(10, Dotnet, @"dotnet watch --non-interactive run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj");
        Process(11, Dotnet, @"dotnet run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj", parent: 10, startedAfterMinutes: 1);
        Process(
            12,
            @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe",
            parent: 11,
            startedAfterMinutes: 2,
            ports: [7461, 7462]);

        RunningHost host = Assert.Single(Discover());

        Assert.Equal("shop", host.Name);
        Assert.Equal(HostKind.Dev, host.Kind);
        Assert.True(host.Listed);
        Assert.Equal("https", host.Profile);
        Assert.Equal("https://localhost:7462", host.Url);
        Assert.Equal([7461, 7462], host.Ports);
        Assert.Equal(new Launcher(10, Launcher.DotnetWatch), host.Launcher);   // the outermost one
        Assert.Equal(200, host.MemoryMb);
        Assert.False(host.Exposed);
    }

    [Fact]
    public void A_dll_run_by_dotnet_is_the_app_and_sdk_tools_are_not()
    {
        Shop();
        Process(20, Dotnet, @"""C:\dotnet\dotnet.exe"" ""C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.dll""", ports: [7462]);
        Process(21, Dotnet, @"dotnet C:\dotnet\sdk\11.0.100\MSBuild.dll /nodeReuse:true");
        Process(22, Dotnet, "dotnet build");

        RunningHost host = Assert.Single(Discover(all: true));

        Assert.Equal(20, host.Pid);
        Assert.EndsWith("Shop.Web.dll", host.App);
    }

    /// <summary>The SDK's own dotnet, as dotnet watch names it on the command lines it starts.</summary>
    private const string SdkDotnet = @"C:\Program Files\dotnet\dotnet.exe";

    private const string WatchArguments =
        @"--non-interactive run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj --launch-profile https";

    private const string WatchTools = @"C:\Program Files\dotnet\sdk\11.0.100\DotnetTools\dotnet-watch\11.0.100\tools\net11.0\any";

    /// <summary>
    /// The dotnet run that dotnet watch starts for the app: it hands the hot reload agent to the app with -e, so a dll
    /// stands on its command line that it does not run.
    /// </summary>
    private const string WatchedRun =
        $"""
        "{SdkDotnet}" run --no-build -e DOTNET_WATCH=1 -e DOTNET_WATCH_ITERATION=1 -e DOTNET_MODIFIABLE_ASSEMBLIES=debug -e "DOTNET_STARTUP_HOOKS={WatchTools}\hotreload\net6.0\Microsoft.AspNetCore.Watch.BrowserRefresh.dll;{WatchTools}\hotreload\net11.0\Microsoft.Extensions.DotNetDeltaApplier.dll" -e DOTNET_WATCH_HOTRELOAD_NAMEDPIPE_NAME=0123456789abcdef -e ASPNETCORE_AUTO_RELOAD_PROVIDER_ADDRESS=http://127.0.0.1:49999/ -e ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=Microsoft.AspNetCore.Watch.BrowserRefresh --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj --launch-profile https
        """;

    [Fact]
    public void The_dotnet_run_under_dotnet_watch_with_the_hot_reload_agent_is_a_launcher_not_a_host()
    {
        Shop();

        // The text of the -e value, read as a path, lands in the folder the command runs in: make that a root too.
        _config.Roots.Add(Environment.CurrentDirectory);
        Process(120, SdkDotnet, $@"""{SdkDotnet}"" watch {WatchArguments}");
        Process(121, SdkDotnet, $@"""{SdkDotnet}"" ""{WatchTools}\dotnet-watch.dll"" {WatchArguments}", parent: 120);
        Process(122, SdkDotnet, WatchedRun, parent: 121, startedAfterMinutes: 1);
        Process(123, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 122, startedAfterMinutes: 1, ports: [7462]);

        RunningHost host = Assert.Single(Discover());

        Assert.Equal(("shop", 123), (host.Name, host.Pid));
        Assert.Equal(new Launcher(120, Launcher.DotnetWatch), host.Launcher);
        Assert.Null(new DotNetAppIdentifier().AppPath(_processes[122]));
        Assert.Equal(Launcher.DotnetWatch, DotNetAppIdentifier.LauncherKind(_processes[120]));
        Assert.Equal(Launcher.DotnetWatch, DotNetAppIdentifier.LauncherKind(_processes[121]));
        Assert.Equal(Launcher.DotnetRun, DotNetAppIdentifier.LauncherKind(_processes[122]));
        Assert.Null(DotNetAppIdentifier.LauncherKind(_processes[123]));
    }

    [Fact]
    public void A_started_host_whose_watch_has_only_its_dotnet_run_so_far_is_still_pending()
    {
        Shop();
        StartedShop(WatchPhase.Building);
        Process(202, SdkDotnet, $@"""{SdkDotnet}"" ""{WatchTools}\dotnet-watch.dll"" {WatchArguments}", parent: 201);
        Process(203, SdkDotnet, WatchedRun, parent: 202, startedAfterMinutes: 1);

        RunningHost host = Assert.Single(Discover());

        Assert.Equal((201, HostStatus.Building), (host.Pid, host.Status));
        Assert.True(host.Pending);
    }

    [Fact]
    public void A_dll_is_the_app_by_its_place_on_the_command_line_not_by_the_words_after_it()
    {
        Shop();
        Process(130, Dotnet, @"dotnet C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.dll run --watch", ports: [7461]);
        Process(
            131,
            SdkDotnet,
            $@"""{SdkDotnet}"" exec --runtimeconfig C:\Code\Acme\shop\out\Shop.Web.runtimeconfig.json --depsfile C:\Code\Acme\shop\out\Shop.Web.deps.json ""C:\Code\Acme\shop\out\Shop.Web.dll"" --urls http://localhost:7462",
            ports: [7462]);
        Process(132, SdkDotnet, @"C:\Program Files\dotnet\dotnet.exe --roll-forward Major C:\Code\Acme\tools\Importer.dll");

        IReadOnlyList<RunningHost> hosts = Discover();

        Assert.Equal(
            [
                @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.dll",
                @"C:\Code\Acme\shop\out\Shop.Web.dll",
                @"C:\Code\Acme\tools\Importer.dll",
            ],
            hosts.OrderBy(h => h.Pid).Select(h => h.App));
        Assert.Null(DotNetAppIdentifier.LauncherKind(_processes[130]));
    }

    [Fact]
    public void A_worktree_copy_is_named_after_its_project_and_tree()
    {
        Shop();
        Process(30, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", ports: [7462]);
        Process(31, @"C:\Code\Acme\shop\.claude\worktrees\spike\tools\Importer\bin\Debug\net11.0\Importer.exe");

        IReadOnlyList<RunningHost> hosts = Discover();

        RunningHost copy = hosts.Single(h => h.Pid == 30);
        Assert.Equal("shop@fix-cart", copy.Name);
        Assert.Equal(HostKind.Worktree, copy.Kind);
        Assert.True(copy.Listed);
        Assert.Equal("https", copy.Profile);

        // Its entry is the copy's project, not the main checkout's, so a restart or a log goes to the copy.
        Assert.Equal("shop@fix-cart", copy.Entry!.Name);
        Assert.Equal("fix-cart", copy.Entry.Worktree);
        Assert.Equal(@"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\Shop.Web.csproj", copy.Entry.ProjectFile);
        Assert.Equal(@"C:\Code\Acme\shop\.claude\worktrees\fix-cart", copy.Entry.Repo);
        RunningHost unknown = hosts.Single(h => h.Pid == 31);
        Assert.Equal("Importer@spike", unknown.Name);
        Assert.False(unknown.Listed);
    }

    [Fact]
    public void A_worktree_copy_of_a_project_at_the_repository_root_is_not_the_main_host()
    {
        Project("shop", @"C:\Code\Acme\shop", @"C:\Code\Acme\shop", "Shop.Web", "http://localhost:7461");
        Process(32, @"C:\Code\Acme\shop\bin\Debug\net11.0\Shop.Web.exe", ports: [7461]);
        Process(33, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\bin\Debug\net11.0\Shop.Web.exe");

        IReadOnlyList<RunningHost> hosts = Discover();

        RunningHost main = hosts.Single(h => h.Pid == 32);
        Assert.Equal(("shop", HostKind.Dev), (main.Name, main.Kind));
        RunningHost copy = hosts.Single(h => h.Pid == 33);
        Assert.Equal(("shop@fix-cart", HostKind.Worktree), (copy.Name, copy.Kind));
        Assert.Equal(@"C:\Code\Acme\shop\.claude\worktrees\fix-cart", copy.Entry!.ProjectDir);
    }

    [Fact]
    public void A_worktree_host_carries_its_own_project()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("shop", ".git"));
        string mainFile = temp.WriteProject("shop", "Shop.Web", "http://localhost:7461");
        temp.Write(Path.Combine("shop", ".claude", "worktrees", "fix-cart", ".git"), "gitdir: elsewhere");
        string copyFile = temp.WriteProject(Path.Combine("shop", ".claude", "worktrees", "fix-cart"), "Shop.Web", "http://localhost:7521");
        _catalog.Add(ProjectReader.Read(mainFile) with {
            Name = "shop",
            Settings = new HostSettings { Key = "web", ConfigFile = temp.PathTo("shop", RepoConfig.FileName), HealthPath = "/alive" },
        });
        Process(34, temp.PathTo("shop", ".claude", "worktrees", "fix-cart", "bin", "Debug", "net11.0", "Shop.Web.exe"), ports: [7521]);

        RunningHost copy = Assert.Single(Discover(all: true));

        Assert.Equal("shop@fix-cart", copy.Name);
        Assert.Equal(copyFile, copy.Entry!.ProjectFile);
        Assert.Equal(["http://localhost:7521"], copy.Urls);              // its own launch settings
        Assert.Equal("profile1", copy.Profile);
        Assert.Equal("/alive", copy.Entry.Settings!.HealthPath);         // the main checkout's settings
    }

    [Fact]
    public void A_worktree_host_started_before_keeps_the_name_of_its_record()
    {
        Shop();
        string project = @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\Shop.Web.csproj";
        _started.Add(new RunState {
            Id = "Shop.Web",
            Name = "Shop.Web",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Log = "Shop.Web.log",
            ErrorLog = "Shop.Web.err.log",
        });
        Process(35, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe");

        RunningHost copy = Assert.Single(Discover());

        Assert.Equal(("Shop.Web", HostKind.Worktree), (copy.Name, copy.Kind));
    }

    [Fact]
    public void A_host_started_by_path_keeps_the_name_of_its_record_when_the_catalog_names_it_otherwise_since()
    {
        // Started by path as Shop.Web; a root added since makes the catalog call the project shop.
        Shop();
        Process(200, @"C:\Tools\orihosts\orihosts.exe");
        Process(201, Dotnet, @"dotnet run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj", parent: 200);
        Process(202, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 201, ports: [7461]);
        _started.Add(new RunState {
            Id = "Shop.Web",
            Name = "Shop.Web",
            Project = @"C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj",
            WorkingDirectory = @"C:\Code\Acme\shop\src\Shop.Web",
            Log = @"C:\Home\logs\Shop.Web.log",
            ErrorLog = @"C:\Home\logs\Shop.Web.err.log",
            SupervisorPid = 200,
            ChildPid = 201,
        });

        RunningHost host = Assert.Single(Discover());

        Assert.Equal(("Shop.Web", HostKind.Dev, 200), (host.Name, host.Kind, host.SupervisorPid));
        Assert.Equal("shop", host.Entry!.Name);       // the catalog's name, which finds it too
    }

    [Fact]
    public void An_instance_is_named_by_its_port_and_protection_wins_over_everything()
    {
        Shop();
        _config.Instances.Add(new InstanceConfig { Name = "shop-test", Project = @"C:\Code\Acme\shop\src\Shop.Web", Ports = [7472] });
        _config.Protected.Add(new ProtectedHostConfig {
            Name = "shop-prod",
            Path = @"C:\Code\Acme\shop-prod",
            Ports = [7462],
            Urls = ["https://localhost:7462"],
            Note = "Hands off.",
        });
        Process(40, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", ports: [7472]);
        Process(41, @"C:\Code\Acme\shop-prod\Shop.Web.exe", ports: [7461, 7462]);
        Process(42, @"C:\Code\Acme\shop-prod-old\Shop.Web.exe");   // a sibling folder is not protected

        IReadOnlyList<RunningHost> hosts = Discover();

        RunningHost instance = hosts.Single(h => h.Pid == 40);
        Assert.Equal(("shop-test", HostKind.Instance), (instance.Name, instance.Kind));
        RunningHost guarded = hosts.Single(h => h.Pid == 41);
        Assert.Equal(("shop-prod", HostKind.Protected), (guarded.Name, guarded.Kind));
        Assert.True(guarded.Protected);
        Assert.Equal("https://localhost:7462", guarded.Url);
        RunningHost sibling = hosts.Single(h => h.Pid == 42);
        Assert.Equal(HostKind.Published, sibling.Kind);
        Assert.False(sibling.Protected);
    }

    [Fact]
    public void A_protected_host_is_found_by_its_port_wherever_it_runs_from()
    {
        _config.Protected.Add(new ProtectedHostConfig { Name = "shop-prod", Ports = [7462] });
        Process(50, @"D:\Elsewhere\Shop.Web.exe", ports: [7462]);

        Assert.Equal("shop-prod", Assert.Single(Discover()).Name);
    }

    [Fact]
    public void Apps_outside_the_roots_show_only_with_all_and_only_when_they_listen()
    {
        Process(60, @"D:\Tools\Listener\Listener.exe", ports: [9000]);
        Process(61, @"D:\Tools\Quiet\Quiet.exe");

        Assert.Empty(Discover());
        RunningHost host = Assert.Single(Discover(all: true));
        Assert.Equal((60, HostKind.Published, "Listener"), (host.Pid, host.Kind, host.Name));
    }

    [Fact]
    public void Ignored_processes_are_left_out_unless_protected()
    {
        _config.Ignore.Add("testhost");
        _config.Protected.Add(new ProtectedHostConfig { Name = "guarded", Ports = [7000] });
        Process(70, @"C:\Code\Acme\shop\tests\bin\Debug\net11.0\testhost.exe");
        Process(71, @"C:\Code\Acme\tools\testhost.exe", ports: [7000]);

        Assert.Equal(71, Assert.Single(Discover()).Pid);
    }

    [Fact]
    public void A_listener_on_every_interface_is_exposed()
    {
        Shop();
        Process(80, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe");
        _listeners.Add(new Listener(80, 7461, "0.0.0.0"));

        Assert.True(Assert.Single(Discover()).Exposed);
    }

    [Fact]
    public void A_parent_that_started_later_is_not_the_launcher()
    {
        Shop();
        Process(90, Dotnet, "dotnet run", startedAfterMinutes: 30);   // the pid was reused by a newer process
        Process(91, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 90, startedAfterMinutes: 5);

        Assert.Equal(new Launcher(null, "-"), Assert.Single(Discover()).Launcher);
    }

    [Fact]
    public void A_shell_parent_is_named_as_the_launcher()
    {
        Shop();
        Process(95, @"C:\Windows\System32\cmd.exe");
        Process(96, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 95, startedAfterMinutes: 1);

        Assert.Equal(new Launcher(null, "cmd"), Discover().Single(h => h.Pid == 96).Launcher);
    }

    [Fact]
    public void The_command_line_is_redacted_before_it_leaves_discovery()
    {
        Shop();
        Process(100, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", "Shop.Web.exe --api-key made-up-key-123");

        string shown = Assert.Single(Discover()).CommandLine.Value;

        Assert.DoesNotContain("made-up-key-123", shown);
        Assert.Contains("--api-key", shown);
    }

    /// <summary>
    /// A run of shop this tool started: its supervisor (pid 200) and the dotnet watch under it (201), with a record that
    /// says what watch last said.
    /// </summary>
    private RunState StartedShop(string? phase, bool watch = true, bool lastBuildFailed = false)
    {
        Process(200, @"C:\Tools\orihosts\orihosts.exe");
        Process(201, Dotnet, @"dotnet watch --non-interactive run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj", parent: 200);
        var state = new RunState {
            Id = "shop",
            Name = "shop",
            Project = @"C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj",
            WorkingDirectory = @"C:\Code\Acme\shop\src\Shop.Web",
            Profile = "https",
            Watch = watch,
            Log = "shop.log",
            ErrorLog = "shop.err.log",
            SupervisorPid = 200,
            ChildPid = 201,
            Phase = phase,
            PhaseAt = new DateTimeOffset(T0),
            LastBuildFailed = lastBuildFailed,
        };
        _started.Add(state);
        return state;
    }

    [Fact]
    public void A_started_host_with_no_app_yet_is_listed_as_building()
    {
        Shop();
        StartedShop(WatchPhase.Building);

        RunningHost host = Assert.Single(Discover());

        Assert.Equal(("shop", 201, HostKind.Dev, HostStatus.Building), (host.Name, host.Pid, host.Kind, host.Status));
        Assert.True(host.Pending);
        Assert.Equal(200, host.SupervisorPid);
        Assert.Equal(WatchPhase.Building, host.WatchPhase);
        Assert.Equal(Launcher.DotnetWatch, host.Launcher.Kind);
        Assert.Equal("https", host.Profile);
        Assert.Empty(host.Urls);                  // nothing listens yet
        Assert.Equal(@"C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj", host.Entry!.ProjectFile);
    }

    [Fact]
    public void A_watch_whose_build_failed_says_so()
    {
        Shop();
        StartedShop(WatchPhase.BuildFailed);

        RunningHost host = Assert.Single(Discover());

        Assert.Equal((HostStatus.BuildFailed, WatchPhase.BuildFailed), (host.Status, host.WatchPhase));
        Assert.True(host.Pending);
    }

    [Fact]
    public void A_record_from_an_older_supervisor_reads_as_building_never_as_failed()
    {
        Shop();
        StartedShop(phase: null);
        Assert.Equal((HostStatus.Building, WatchPhase.Building), (Discover()[0].Status, Discover()[0].WatchPhase));

        _started.Clear();
        StartedShop(phase: null, watch: false);
        RunningHost run = Assert.Single(Discover());
        Assert.Equal(HostStatus.Building, run.Status);
        Assert.Null(run.WatchPhase);
    }

    [Fact]
    public void An_app_under_its_supervisor_is_no_longer_pending_and_carries_its_watch_phase()
    {
        Shop();
        StartedShop(WatchPhase.Building, lastBuildFailed: true);
        Process(202, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 201, startedAfterMinutes: 1, ports: [7462]);

        RunningHost app = Assert.Single(Discover());

        Assert.Equal(202, app.Pid);
        Assert.False(app.Pending);
        Assert.Equal(200, app.SupervisorPid);

        // The record still says building from before the app started: that build made the app.
        Assert.Equal(WatchPhase.Running, app.WatchPhase);
        Assert.True(app.LastBuildFailed);
    }

    [Fact]
    public void A_helper_process_the_app_starts_is_a_host_of_its_own_that_does_not_carry_the_run()
    {
        Shop();
        StartedShop(WatchPhase.Building, lastBuildFailed: true);

        // The app (202) starts a .NET helper of another project (203), which listens too; the helper's pid is lower,
        // so that an order by pid alone would take it first.
        string helperExe = @"C:\Code\Acme\shop\src\Shop.Helper\bin\Debug\net11.0\Shop.Helper.exe";
        Process(203, helperExe, parent: 202, startedAfterMinutes: 2, ports: [7885]);
        Process(202, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 201, startedAfterMinutes: 1, ports: [7462]);

        IReadOnlyList<RunningHost> hosts = Discover();

        RunningHost app = Assert.Single(hosts, h => h.Run is not null);
        Assert.Equal(("shop", 202, 200, false), (app.Name, app.Pid, app.SupervisorPid, app.Pending));
        Assert.Equal([7462], app.Ports);

        // The helper is described as a process this tool did not start: by its own file name, without the run's
        // record, name, phase or failed build.
        RunningHost helper = Assert.Single(hosts, h => h.Pid == 203);
        Assert.Equal(("Shop.Helper", HostKind.Published, false), (helper.Name, helper.Kind, helper.Pending));
        Assert.Equal([7885], helper.Ports);
        Assert.Equal((null, null, null, false), (helper.Run, helper.SupervisorPid, helper.WatchPhase, helper.LastBuildFailed));

        // With its project in the catalog, by the catalog.
        Project("helper", @"C:\Code\Acme\shop", @"C:\Code\Acme\shop\src\Shop.Helper", "Shop.Helper", "http://localhost:7885");
        helper = Assert.Single(Discover(), h => h.Pid == 203);
        Assert.Equal(("helper", HostKind.Dev, "http://localhost:7885"), (helper.Name, helper.Kind, helper.Url));
        Assert.Null(helper.Run);
    }

    [Fact]
    public void The_port_of_a_helper_process_under_a_run_finds_the_helper()
    {
        Shop();
        StartedShop(WatchPhase.Running);
        Process(202, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 201, startedAfterMinutes: 1, ports: [7462]);
        Process(203, @"D:\Other\Shop.Helper\bin\Shop.Helper.exe", parent: 202, startedAfterMinutes: 2, ports: [7885]);

        // As stop --port and --id look: every .NET app that listens, under the roots or not.
        RunningHost helper = Assert.Single(Discover(all: true), h => h.Ports.Contains(7885));

        Assert.Equal((203, "Shop.Helper"), (helper.Pid, helper.Name));
        Assert.Null(helper.Run);
    }

    [Fact]
    public void A_record_and_an_app_are_compared_in_utc_whatever_kind_of_time_the_app_has()
    {
        Shop();
        RunState state = StartedShop(WatchPhase.Building);

        // The app started a minute after the record says the build began: that build made it. Its start time is in
        // UTC here, and the record's in another offset: the same instants either way.
        var began = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(14));
        _started[0] = state with { PhaseAt = began };
        Process(202, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net11.0\Shop.Web.exe", parent: 201, ports: [7462]);
        _processes[202] = _processes[202] with { Started = began.UtcDateTime.AddMinutes(1) };
        _processes[200] = _processes[200] with { Started = began.UtcDateTime.AddMinutes(-1) };
        _processes[201] = _processes[201] with { Started = began.UtcDateTime.AddMinutes(-1) };

        Assert.Equal(WatchPhase.Running, Assert.Single(Discover()).WatchPhase);

        // One that started before the build began is not what that build made.
        _processes[202] = _processes[202] with { Started = began.UtcDateTime.AddMinutes(-0.5) };
        Assert.Equal(WatchPhase.Building, Assert.Single(Discover()).WatchPhase);
    }

    [Fact]
    public void A_record_whose_supervisor_is_gone_or_whose_pid_was_reused_is_no_host()
    {
        Shop();
        StartedShop(WatchPhase.Building);
        _processes.Remove(200);
        Assert.Empty(Discover());

        // The pid of the dotnet watch went to another process, which the supervisor did not start.
        Process(200, @"C:\Tools\orihosts\orihosts.exe");
        Process(201, Dotnet, "dotnet build", parent: 1);
        Assert.Empty(Discover());
    }

    [Fact]
    public void The_tools_own_processes_are_never_hosts()
    {
        Process(110, @"C:\Code\Acme\orihosts\bin\orihosts.exe", ports: [7390]);
        var input = new DiscoveryInput(_config, _processes, _listeners, _catalog, _started) {
            SelfDirectory = @"C:\Code\Acme\orihosts\bin",
        };

        Assert.Empty(_discovery.Discover(input, all: true));
    }

    [Fact]
    public void Another_copy_of_the_tool_is_not_a_host_either()
    {
        Process(111, @"C:\Tools\other\orihosts.exe", ports: [7391]);

        Assert.Empty(_discovery.Discover(new DiscoveryInput(_config, _processes, _listeners, _catalog, _started), all: true));
    }
}
