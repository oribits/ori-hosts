using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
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
            @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe",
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
        Process(20, Dotnet, @"""C:\dotnet\dotnet.exe"" ""C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.dll""", ports: [7462]);
        Process(21, Dotnet, @"dotnet C:\dotnet\sdk\11.0.100\MSBuild.dll /nodeReuse:true");
        Process(22, Dotnet, "dotnet build");

        RunningHost host = Assert.Single(Discover(all: true));

        Assert.Equal(20, host.Pid);
        Assert.EndsWith("Shop.Web.dll", host.App);
    }

    [Fact]
    public void A_worktree_copy_is_named_after_its_project_and_tree()
    {
        Shop();
        Process(30, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe", ports: [7462]);
        Process(31, @"C:\Code\Acme\shop\.claude\worktrees\spike\tools\Importer\bin\Debug\net10.0\Importer.exe");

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
        Process(32, @"C:\Code\Acme\shop\bin\Debug\net10.0\Shop.Web.exe", ports: [7461]);
        Process(33, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\bin\Debug\net10.0\Shop.Web.exe");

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
        Process(34, temp.PathTo("shop", ".claude", "worktrees", "fix-cart", "bin", "Debug", "net10.0", "Shop.Web.exe"), ports: [7521]);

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
        Process(35, @"C:\Code\Acme\shop\.claude\worktrees\fix-cart\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe");

        RunningHost copy = Assert.Single(Discover());

        Assert.Equal(("Shop.Web", HostKind.Worktree), (copy.Name, copy.Kind));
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
        Process(40, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe", ports: [7472]);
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
        Process(70, @"C:\Code\Acme\shop\tests\bin\Debug\net10.0\testhost.exe");
        Process(71, @"C:\Code\Acme\tools\testhost.exe", ports: [7000]);

        Assert.Equal(71, Assert.Single(Discover()).Pid);
    }

    [Fact]
    public void A_listener_on_every_interface_is_exposed()
    {
        Shop();
        Process(80, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe");
        _listeners.Add(new Listener(80, 7461, "0.0.0.0"));

        Assert.True(Assert.Single(Discover()).Exposed);
    }

    [Fact]
    public void A_parent_that_started_later_is_not_the_launcher()
    {
        Shop();
        Process(90, Dotnet, "dotnet run", startedAfterMinutes: 30);   // the pid was reused by a newer process
        Process(91, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe", parent: 90, startedAfterMinutes: 5);

        Assert.Equal(new Launcher(null, "-"), Assert.Single(Discover()).Launcher);
    }

    [Fact]
    public void A_shell_parent_is_named_as_the_launcher()
    {
        Shop();
        Process(95, @"C:\Windows\System32\cmd.exe");
        Process(96, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe", parent: 95, startedAfterMinutes: 1);

        Assert.Equal(new Launcher(null, "cmd"), Discover().Single(h => h.Pid == 96).Launcher);
    }

    [Fact]
    public void The_command_line_is_redacted_before_it_leaves_discovery()
    {
        Shop();
        Process(100, @"C:\Code\Acme\shop\src\Shop.Web\bin\Debug\net10.0\Shop.Web.exe", "Shop.Web.exe --api-key made-up-key-123");

        string shown = Assert.Single(Discover()).CommandLine.Value;

        Assert.DoesNotContain("made-up-key-123", shown);
        Assert.Contains("--api-key", shown);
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
