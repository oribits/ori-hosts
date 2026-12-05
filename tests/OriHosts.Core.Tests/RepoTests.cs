using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Groups;
using OriHosts.Health;
using OriHosts.Init;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Tools;

namespace OriHosts.Core.Tests;

public class RepoConfigTests
{
    private const string Shop = """
        {
          // comments and trailing commas are fine
          "version": 1,
          "defaults": { "env": { "DOTNET_ENVIRONMENT": "Development", "Shop__Mode": "default" }, "health": { "path": "/alive" } },
          "hosts": {
            "api": { "project": "src/Shop.Api", "env": { "Shop__Mode": "api", "Shop__ApiKey": "${SHOP_API_KEY}" }, "health": { "timeoutMs": 3000 } },
            "web": { "project": "src/Shop.Web/Shop.Web.csproj", "watch": true, "profile": "profile2", "dependsOn": [ "api" ] },
            "worker": { "project": "src/Shop.Worker", "health": { "type": "process" }, "dependsOn": [ "api" ] },
          },
          "groups": { "backend": [ "api", "worker" ] },
        }
        """;

    [Fact]
    public void A_file_is_read_with_its_hosts_and_groups()
    {
        RepoConfig config = RepoConfigLoader.Parse(Shop, "orihosts.json");

        Assert.Equal(["api", "web", "worker"], config.Hosts.Keys);
        Assert.True(config.Hosts["web"].Watch);
        Assert.Equal(["api", "worker"], config.Groups["backend"]);
    }

    [Theory]
    [InlineData("""{ "hosts": { "api": { "project": "a", "command": "rm" } } }""", "command")]
    [InlineData("""{ "hosts": { "api": { "project": "C:\\Elsewhere\\a" } } }""", "inside the repository")]
    [InlineData("""{ "hosts": { "api": { "project": "../other/a" } } }""", "inside the repository")]
    [InlineData("""{ "hosts": { "a b": { "project": "a" } } }""", "may hold only")]
    [InlineData("""{ "hosts": { "api": { "project": "a", "dependsOn": [ "db" ] } } }""", "not a host in this file")]
    [InlineData("""{ "hosts": { "api": { "project": "a" } }, "groups": { "all": [ "web" ] } }""", "not a host in this file")]
    [InlineData("""{ "hosts": { "api": { "project": "a", "health": { "path": "//elsewhere.example/x" } } } }""", "health.path")]
    [InlineData("""{ "hosts": { "api": { "project": "a", "health": { "type": "tcp" } } } }""", "health.type")]
    [InlineData("""{ "version": 2, "hosts": {} }""", "newer")]
    public void What_is_wrong_is_said(string json, string expected)
    {
        ConfigException e = Assert.Throws<ConfigException>(() => RepoConfigLoader.Parse(json, "orihosts.json"));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void A_repository_cannot_set_machine_policy()
    {
        ConfigException e = Assert.Throws<ConfigException>(
            () => RepoConfigLoader.Parse("""{ "protected": [], "hosts": {} }""", "orihosts.json"));
        Assert.Contains("machine-wide", e.Message);
    }

    [Fact]
    public void Hosts_that_depend_on_each_other_in_a_circle_are_refused()
    {
        ConfigException e = Assert.Throws<ConfigException>(() => RepoConfigLoader.Parse(
            """{ "hosts": { "a": { "project": "a", "dependsOn": [ "b" ] },""" +
            """ "b": { "project": "b", "dependsOn": [ "c" ] },""" +
            """ "c": { "project": "c", "dependsOn": [ "a" ] } } }""",
            "orihosts.json"));
        Assert.Contains("a → b → c → a", e.Message);
    }

    [Fact]
    public void The_schemas_in_the_repository_are_the_ones_the_code_makes()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "OriHosts.slnx"))) {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        string OnDisk(string name) => File.ReadAllText(Path.Combine(folder.FullName, "schemas", name)).ReplaceLineEndings("\n");

        // After a change to the config classes: 'orihosts config schema [--user] --out schemas/<name>'.
        Assert.Equal(ConfigSchema.Repo(), OnDisk(ConfigSchema.RepoFileName));
        Assert.Equal(ConfigSchema.User(), OnDisk(ConfigSchema.UserFileName));
        Assert.Contains("\"additionalProperties\": false", ConfigSchema.Repo());
        Assert.Contains("must be up before this one starts", ConfigSchema.Repo());
    }

    [Fact]
    public void The_sample_file_is_valid()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "OriHosts.slnx"))) {
            folder = folder.Parent;
        }

        string file = Path.Combine(folder!.FullName, "samples", RepoConfig.FileName);
        (IReadOnlyList<CatalogEntry> _, IReadOnlyList<RepoView>? repos) = RepoOverlay.Apply([], [file], []);
        Assert.Empty(Assert.Single(repos).Problems);
    }
}

public sealed class RepoOverlayTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _file;

    public RepoOverlayTests()
    {
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _temp.WriteProject(Path.Combine("code", "shop", "src", "Shop.Api"), "Shop.Api", "http://localhost:7401");
        _temp.WriteProject(Path.Combine("code", "shop", "src", "Shop.Web"), "Shop.Web", "http://localhost:7411", "http://localhost:7412");
        _temp.Write(Path.Combine("code", "shop", "src", "Shop.Worker", "Shop.Worker.csproj"), "<Project />");   // no launch settings
        _file = _temp.Write(
            Path.Combine("code", "shop", RepoConfig.FileName),
            """
            {
              "defaults": { "env": { "DOTNET_ENVIRONMENT": "Development", "Shop__Mode": "default" }, "health": { "path": "/alive" } },
              "hosts": {
                "api": { "project": "src/Shop.Api", "env": { "Shop__Mode": "api", "Shop__ApiKey": "${SHOP_API_KEY}" }, "health": { "timeoutMs": 3000 } },
                "web": { "project": "src/Shop.Web/Shop.Web.csproj", "watch": true, "profile": "profile2", "dependsOn": [ "api" ] },
                "worker": { "project": "src/Shop.Worker", "health": { "type": "process" }, "dependsOn": [ "api" ] }
              },
              "groups": { "backend": [ "api", "worker" ] }
            }
            """);
    }

    private UserConfig Config => new() { Roots = [_temp.PathTo("code")] };

    private HostWorkspace Workspace(
        string? currentDirectory,
        FakeProcessInspector? processes = null,
        FakePortInspector? ports = null,
        FakeProcessKiller? killer = null) =>
        new(
            AppPaths.UnderHome(_temp.PathTo("home")),
            processes ?? new FakeProcessInspector(),
            ports ?? new FakePortInspector(),
            new FakeCommandRunner(),
            killer ?? new FakeProcessKiller(),
            currentDirectory) {
                EnvironmentVariable = name => name == "SHOP_API_KEY" ? "made-up-key" : null,
        };

    [Fact]
    public void The_scan_finds_the_file_and_the_overlay_names_its_hosts()
    {
        UserConfigLoader.Save(Config, AppPaths.UnderHome(_temp.PathTo("home")).UserConfigFile);
        using HostWorkspace workspace = Workspace(null);

        IReadOnlyList<CatalogEntry> entries = workspace.Entries;

        Assert.Equal(["shop/api", "shop/web", "shop/worker"], entries.Select(e => e.Name));
        HostSettings api = entries[0].Settings!;
        Assert.Equal("api", api.Env["Shop__Mode"]);                 // the host's own value wins
        Assert.Equal("Development", api.Env["DOTNET_ENVIRONMENT"]);  // the default is kept
        Assert.Equal("/alive", api.HealthPath);
        Assert.Equal(3000, api.HealthTimeoutMs);
        Assert.True(entries[2].Settings!.ProcessHealth);            // a worker the scan alone could not see
        Assert.Empty(Assert.Single(workspace.Catalog.Get(workspace.Config).Repos).Problems);
    }

    [Fact]
    public void An_edit_to_the_file_shows_without_a_new_scan()
    {
        UserConfigLoader.Save(Config, AppPaths.UnderHome(_temp.PathTo("home")).UserConfigFile);
        using (HostWorkspace first = Workspace(null)) {
            Assert.Equal(3, first.Entries.Count);
        }

        File.WriteAllText(
            _file,
            """{ "hosts": { "api": { "project": "src/Shop.Api", "health": { "path": "/changed" } },""" +
            """ "gone": { "project": "src/Nowhere" } } }""");
        using HostWorkspace second = Workspace(null);

        Assert.Equal("/changed", second.Entries.Single(e => e.Settings is not null).Settings!.HealthPath);
        Assert.Contains("'gone'", Assert.Single(Assert.Single(second.Catalog.Get(second.Config).Repos).Problems));
    }

    [Fact]
    public void A_broken_file_is_a_problem_for_the_doctor_and_not_a_crash()
    {
        UserConfigLoader.Save(Config, AppPaths.UnderHome(_temp.PathTo("home")).UserConfigFile);
        File.WriteAllText(_file, """{ "hosts": { "api": { "project": "src/Shop.Api", "port": 1 } } }""");
        using HostWorkspace workspace = Workspace(null);

        CatalogSnapshot snapshot = workspace.Catalog.Get(workspace.Config);
        var context = new DoctorContext(
            workspace.Config,
            snapshot,
            [],
            new Dictionary<int, Platform.ProcessInfo>(),
            [],
            [],
            new FakeCommandRunner(),
            new FakeProcessKiller(),
            DateTime.Now);

        Assert.Equal(2, snapshot.Entries.Count);   // what the scan found still works
        Finding finding = Assert.Single(DoctorRunner.Run(context, [new RepoConfigCheck()]));
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("port", finding.Message);
    }

    [Fact]
    public void Inside_the_repository_a_short_name_means_its_host()
    {
        UserConfigLoader.Save(Config, AppPaths.UnderHome(_temp.PathTo("home")).UserConfigFile);
        using HostWorkspace inside = Workspace(_temp.PathTo("code", "shop", "src"));
        using HostWorkspace outside = Workspace(_temp.Root);

        Assert.Equal("shop/web", inside.ResolveEntry("web").Name);
        Assert.Equal(_file, inside.CurrentRepo!.File);
        Assert.Null(outside.CurrentRepo);
        Assert.Equal("shop/web", outside.ResolveEntry("shop/web").Name);
    }

    [Fact]
    public void A_file_outside_the_roots_counts_when_the_command_runs_inside_it()
    {
        using HostWorkspace workspace = Workspace(_temp.PathTo("code", "shop"));   // no user config: no roots, nothing scanned

        Assert.Equal(3, workspace.Entries.Count);
        Assert.Equal("api", workspace.ResolveEntry("api").Settings!.Key);
    }

    [Fact]
    public void Start_uses_the_profile_watch_and_environment_from_the_file()
    {
        using HostWorkspace workspace = Workspace(_temp.PathTo("code", "shop"));
        var lifecycle = new HostLifecycle(workspace, new FakeSpawner(), new SelfCommand("orihosts", []));

        LaunchPlan web = lifecycle.Prepare("web", new StartOptions()).Plan!;
        LaunchPlan api = lifecycle.Prepare("api", new StartOptions()).Plan!;
        LaunchPlan overridden = lifecycle.Prepare("web", new StartOptions { LaunchProfile = "profile1", Watch = false }).Plan!;

        Assert.Equal("profile2", web.Profile);
        Assert.True(web.Watch);
        Assert.StartsWith("watch --non-interactive run", string.Join(' ', web.Arguments));
        Assert.Equal("made-up-key", api.Environment["Shop__ApiKey"]);
        Assert.Equal("api", api.Environment["Shop__Mode"]);
        Assert.Equal("profile1", overridden.Profile);
        Assert.False(overridden.Watch);
    }

    [Fact]
    public void Start_is_refused_when_a_variable_the_file_needs_is_missing()
    {
        using var workspace = new HostWorkspace(
            AppPaths.UnderHome(_temp.PathTo("home")),
            new FakeProcessInspector(),
            new FakePortInspector(),
            new FakeCommandRunner(),
            new FakeProcessKiller(),
            _temp.PathTo("code", "shop")) {
                EnvironmentVariable = _ => null,
        };
        var lifecycle = new HostLifecycle(workspace, new FakeSpawner(), new SelfCommand("orihosts", []));

        ConfigException e = Assert.Throws<ConfigException>(() => lifecycle.Prepare("api", new StartOptions()));

        Assert.Contains("${SHOP_API_KEY}", e.Message);
    }

    [Fact]
    public void A_worker_expects_no_port()
    {
        using HostWorkspace workspace = Workspace(_temp.PathTo("code", "shop"));
        var lifecycle = new HostLifecycle(workspace, new FakeSpawner(), new SelfCommand("orihosts", []));

        Assert.False(lifecycle.Prepare("worker", new StartOptions()).ExpectsPort);
        Assert.True(lifecycle.Prepare("web", new StartOptions()).ExpectsPort);
    }

    public void Dispose() => _temp.Dispose();

    private sealed class FakeSpawner : Launch.IDetachedSpawner
    {
        public int Spawn(string file, IReadOnlyList<string> arguments, string workingDirectory, bool userEnvironment) => 1;
    }
}

/// <summary>Starting a worktree copy (&lt;repo&gt;\.claude\worktrees\&lt;tree&gt;) of a project at its repository's root.</summary>
public sealed class WorktreeStartTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly AppPaths _paths;
    private readonly FakeProcessKiller _killer = new();

    public WorktreeStartTests()
    {
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7401");
        foreach (string tree in new[] { "fix-cart", "spike" }) {
            _temp.Write(Path.Combine("code", "shop", ".claude", "worktrees", tree, ".git"), "gitdir: elsewhere");
            _temp.WriteProject(Path.Combine("code", "shop", ".claude", "worktrees", tree), "Shop.Web", "http://localhost:7401");
        }

        UserConfigLoader.Save(new UserConfig { Roots = [_temp.PathTo("code")] }, _paths.UserConfigFile);
    }

    private string Tree(string tree) => _temp.PathTo("code", "shop", ".claude", "worktrees", tree);

    private static HostLifecycle Lifecycle(HostWorkspace workspace) =>
        new(workspace, new FakeDetachedSpawner(), new SelfCommand("orihosts", []));

    private HostWorkspace Workspace() =>
        new(_paths, new FakeProcessInspector(), new FakePortInspector(), new FakeCommandRunner(), _killer);

    [Fact]
    public void A_path_inside_a_worktree_is_named_after_its_tree()
    {
        using HostWorkspace workspace = Workspace();

        LaunchPlan plan = Lifecycle(workspace).Prepare(Tree("fix-cart"), new StartOptions()).Plan!;

        Assert.Equal("shop@fix-cart", plan.Name);
        Assert.Equal("shop_fix-cart", plan.Id);
        Assert.Equal(Path.Combine(_paths.LogDir, "shop_fix-cart.log"), plan.Log);
        Assert.Equal(Path.Combine(Tree("fix-cart"), "Shop.Web.csproj"), plan.Project);
    }

    [Fact]
    public void Two_trees_of_one_project_do_not_share_a_record()
    {
        using HostWorkspace workspace = Workspace();
        HostLifecycle lifecycle = Lifecycle(workspace);

        LaunchPlan main = lifecycle.Prepare("shop", new StartOptions()).Plan!;
        LaunchPlan fixCart = lifecycle.Prepare(Tree("fix-cart"), new StartOptions()).Plan!;
        LaunchPlan spike = lifecycle.Prepare(Tree("spike"), new StartOptions()).Plan!;

        Assert.Equal(["shop", "shop_fix-cart", "shop_spike"], new[] { main.Id, fixCart.Id, spike.Id });
        Assert.Equal(3, new[] { main.Log, fixCart.Log, spike.Log }.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void A_name_that_makes_the_same_record_as_a_running_host_is_refused()
    {
        // shop/fix-cart (a host of another repository file) and shop@fix-cart fold to the same file name.
        new State.RunStateStore(_paths.StateDir).Save(new State.RunState {
            Id = State.RunStateStore.IdFor("shop/fix-cart"),
            Name = "shop/fix-cart",
            WorkingDirectory = _temp.Root,
            Log = "shop_fix-cart.log",
            ErrorLog = "shop_fix-cart.err.log",
            SupervisorPid = 77,
        });
        _killer.Running.Add(77);
        using HostWorkspace workspace = Workspace();

        HostRefusedException refused =
            Assert.Throws<HostRefusedException>(() => Lifecycle(workspace).Prepare(Tree("fix-cart"), new StartOptions()));

        Assert.Contains("shop@fix-cart would share its record and logs (shop_fix-cart) with shop/fix-cart", refused.Message);
    }

    public void Dispose() => _temp.Dispose();
}

public class GroupPlannerTests
{
    private static readonly RepoConfig Config = RepoConfigLoader.Parse(
        """
        {
          "hosts": {
            "web": { "project": "web", "dependsOn": [ "api" ] },
            "api": { "project": "api", "dependsOn": [ "db" ] },
            "db": { "project": "db" },
            "worker": { "project": "worker", "dependsOn": [ "db" ] }
          },
          "groups": { "background": [ "worker" ], "front": [ "web" ] }
        }
        """,
        "orihosts.json");

    [Fact]
    public void Up_starts_everything_with_dependencies_first() =>
        Assert.Equal(["db", "api", "web", "worker"], GroupPlanner.Up(Config, []));

    [Fact]
    public void Up_for_a_group_brings_what_it_needs() =>
        Assert.Equal(["db", "worker"], GroupPlanner.Up(Config, ["Background"]));

    [Fact]
    public void Up_for_a_host_and_a_group_starts_each_once() =>
        Assert.Equal(["db", "api", "web", "worker"], GroupPlanner.Up(Config, ["front", "worker", "api"]));

    [Fact]
    public void Down_stops_dependants_first_and_only_what_was_named()
    {
        Assert.Equal(["worker", "web", "api", "db"], GroupPlanner.Down(Config, []));
        Assert.Equal(["web"], GroupPlanner.Down(Config, ["front"]));
        Assert.Equal(["api", "db"], GroupPlanner.Down(Config, ["db", "api"]));
    }

    [Fact]
    public void An_unknown_word_names_what_there_is()
    {
        HostNotFoundException e = Assert.Throws<HostNotFoundException>(() => GroupPlanner.Up(Config, ["cache"]));
        Assert.Contains("background, front, web, api, db, worker", e.Message);
    }
}

public class EnvironmentInterpolationTests
{
    [Fact]
    public void References_are_filled_and_plain_values_kept()
    {
        Dictionary<string, string> resolved = EnvironmentInterpolation.Resolve(
            new Dictionary<string, string> { ["A"] = "plain", ["B"] = "x-${ONE}-${TWO}", ["C"] = "$notareference" },
            "shop",
            name => name == "ONE" ? "1" : name == "TWO" ? "2" : null);

        Assert.Equal("plain", resolved["A"]);
        Assert.Equal("x-1-2", resolved["B"]);
        Assert.Equal("$notareference", resolved["C"]);
    }
}

public class HealthSettingsTests
{
    private static RunningHost HostWith(HostSettings settings, string? url, params int[] ports)
    {
        RunningHost host = Make.Host(
            "shop",
            1,
            entry: Make.Entry("shop", @"C:\Code\shop", ports) with { Settings = settings },
            ports: ports);
        host.Url = url;
        return host;
    }

    [Fact]
    public void The_health_path_from_the_file_is_asked_on_localhost()
    {
        var settings = new HostSettings { Key = "api", ConfigFile = "orihosts.json", HealthPath = "/health" };

        Assert.Equal(
            "http://localhost:7401/health",
            HttpHealthProbe.ProbeAddress(HostWith(settings, "http://localhost:7401", 7401))!.ToString());
        Assert.Equal("https://localhost:7401/health", HttpHealthProbe.ProbeAddress(HostWith(settings, null, 7401))!.ToString());
    }

    [Fact]
    public async Task A_process_health_host_is_running_without_a_request()
    {
        RunningHost host = HostWith(new HostSettings { Key = "worker", ConfigFile = "orihosts.json", ProcessHealth = true }, null, 7401);
        using var probe = new HttpHealthProbe();

        await probe.CheckAsync([host], TimeSpan.FromMilliseconds(50));

        Assert.Equal(HostStatus.Running, host.Status);
        Assert.Null(host.Health);
    }
}

public sealed class RepoInitializerTests : IDisposable
{
    private readonly TempFolder _temp = new();

    private static string Evaluation(string outputType, bool web = false, bool test = false, params string[] packages)
    {
        string isTest = test ? "true" : "";
        string isWeb = web ? "true" : "";
        return $$"""
            {
              "Properties": { "OutputType": "{{outputType}}", "IsTestProject": "{{isTest}}", "UsingMicrosoftNETSdkWeb": "{{isWeb}}" },
              "Items": { "PackageReference": [ {{string.Join(", ", packages.Select(p => $$"""{ "Identity": "{{p}}" }"""))}} ] }
            }
            """;
    }

    [Fact]
    public void A_file_is_proposed_from_the_solution()
    {
        _temp.CreateFolder(".git");
        string solution = _temp.Write("Shop.slnx", "<Solution />");
        _temp.WriteProject(Path.Combine("src", "Shop.Api"), "Shop.Api", "http://localhost:7401");
        _temp.Write(
            Path.Combine("src", "Shop.Api", "Data", "ShopDbContext.cs"),
            "public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options) { }");
        _temp.WriteProject(Path.Combine("src", "Shop.Web"), "Shop.Web");
        _temp.Write(Path.Combine("src", "Shop.Web", "appsettings.json"), """{ "Api": "http://localhost:7401/" }""");
        _temp.Write(Path.Combine("src", "Shop.Worker", "Shop.Worker.csproj"), "<Project />");
        _temp.Write(Path.Combine("src", "Shop.Core", "Shop.Core.csproj"), "<Project />");
        _temp.Write(Path.Combine("tests", "Shop.Tests", "Shop.Tests.csproj"), "<Project />");
        var runner = new FakeCommandRunner {
            Answer = call => call switch {
                _ when call.Contains(" sln ") => new CommandResult(
                    0,
                    "Project(s)\n----------\nsrc\\Shop.Api\\Shop.Api.csproj\nsrc\\Shop.Web\\Shop.Web.csproj\n" +
                    "src\\Shop.Worker\\Shop.Worker.csproj\nsrc\\Shop.Core\\Shop.Core.csproj\ntests\\Shop.Tests\\Shop.Tests.csproj\n",
                    ""),
                _ when call.Contains("Shop.Api.csproj") => new CommandResult(
                    0,
                    Evaluation("Exe", web: true, packages: "Microsoft.EntityFrameworkCore.SqlServer"),
                    ""),
                _ when call.Contains("Shop.Web.csproj") => new CommandResult(0, Evaluation("Exe", web: true), ""),
                _ when call.Contains("Shop.Worker.csproj") => new CommandResult(0, Evaluation("Exe"), ""),
                _ when call.Contains("Shop.Tests.csproj") => new CommandResult(0, Evaluation("Exe", test: true, packages: "xunit"), ""),
                _ => new CommandResult(0, Evaluation("Library"), ""),
            },
        };

        InitProposal proposal = new RepoInitializer(runner, "dotnet").Propose(_temp.PathTo("src"), null, new UserConfig(), [], []);

        Assert.Equal(solution, proposal.Solution);
        Assert.Equal(_temp.PathTo(RepoConfig.FileName), proposal.File);
        Assert.Equal(["api", "web", "worker"], proposal.Config.Hosts.Keys);
        Assert.Equal("src/Shop.Api/Shop.Api.csproj", proposal.Config.Hosts["api"].Project);
        Assert.Equal("ShopDbContext", proposal.Config.Hosts["api"].Ef!.Context);
        Assert.Equal(RepoHealth.Process, proposal.Config.Hosts["worker"].Health!.Type);
        Assert.Contains(
            proposal.Notes,
            n => n.Contains("web is a web app with no address") && n.Contains("https://localhost:7412;http://localhost:7411"));
        Assert.Contains(proposal.Notes, n => n.Contains("\"dependsOn\": [ \"api\" ] to web"));
        Assert.Contains(proposal.Notes, n => n.Contains("1 libraries and 1 test projects"));

        // What init writes is a file the loader accepts, and it names nothing it did not decide.
        string json = proposal.ToJson("./orihosts.schema.json");
        RepoConfig read = RepoConfigLoader.Parse(json, "orihosts.json");
        Assert.Equal(["api", "web", "worker"], read.Hosts.Keys);
        Assert.DoesNotContain("dependsOn", json);
        Assert.DoesNotContain("guard", json);
    }

    [Fact]
    public void Nothing_runnable_is_said_plainly()
    {
        _temp.Write("Lib.slnx", "<Solution />");
        _temp.Write(Path.Combine("Lib", "Lib.csproj"), "<Project />");
        var runner = new FakeCommandRunner {
            Answer = call => call.Contains(" sln ") ?
                new CommandResult(0, "Lib\\Lib.csproj\n", "") :
                new CommandResult(0, Evaluation("Library"), ""),
        };

        ConfigException e = Assert.Throws<ConfigException>(
            () => new RepoInitializer(runner, "dotnet").Propose(_temp.Root, null, new UserConfig(), [], []));

        Assert.Contains("no app", e.Message);
    }

    [Theory]
    [InlineData(new[] { "Shop.Api", "Shop.Web" }, new[] { "api", "web" })]
    [InlineData(new[] { "Shop.Web" }, new[] { "web" })]
    [InlineData(new[] { "Shop.Api", "Billing.Api" }, new[] { "shop.api", "billing.api" })]
    [InlineData(new[] { "Acme.Shop.Api", "Acme.Billing.Api" }, new[] { "shop.api", "billing.api" })]
    public void Short_names_come_from_project_names(string[] projects, string[] expected) =>
        Assert.Equal(expected, RepoInitializer.Keys(projects));

    public void Dispose() => _temp.Dispose();
}
