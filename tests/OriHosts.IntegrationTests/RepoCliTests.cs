using System.Text;
using System.Text.Json;
using OriHosts.Cli;
using OriHosts.Config;
using OriHosts.Core.Tests;
using OriHosts.Tools;
using Spectre.Console;

namespace OriHosts.IntegrationTests;

/// <summary>The commands that work from a repository's orihosts.json, run in-process against a made-up machine.</summary>
public sealed class RepoCliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeProcessInspector _processes = new();
    private readonly FakePortInspector _ports = new();
    private readonly FakeProcessKiller _killer = new();
    private readonly FakeCommandRunner _runner = new();
    private readonly FakeDetachedSpawner _spawner = new();
    private readonly StringWriter _screen = new();
    private readonly StringWriter _output = new();
    private readonly ConsoleCapture _consoles;
    private readonly AppPaths _paths;
    private readonly string _repo;
    private string _directory;

    public RepoCliTests()
    {
        _consoles = new ConsoleCapture(_screen);
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _repo = _temp.CreateFolder("shop");
        _directory = _repo;
        _temp.CreateFolder(Path.Combine("shop", ".git"));
        _temp.WriteProject(Path.Combine("shop", "src", "Shop.Api"), "Shop.Api", "http://localhost:7401");
        _temp.WriteProject(Path.Combine("shop", "src", "Shop.Web"), "Shop.Web", "http://localhost:7411");
        foreach (string? project in new[] { "Shop.Api", "Shop.Web" }) {
            _temp.Write(Path.Combine("shop", "src", project, "bin", "Debug", "net11.0", project + ".runtimeconfig.json"), "{}");
        }

        WriteRepoFile("""
            {
              "hosts": {
                "web": { "project": "src/Shop.Web", "dependsOn": [ "api" ] },
                "api": { "project": "src/Shop.Api", "env": { "Shop__ApiKey": "made-up-key-123", "Shop__Token": "${SHOP_TOKEN}", "Shop__Mode": "plain" } }
              },
              "groups": { "backend": [ "api" ] }
            }
            """);
    }

    private void WriteRepoFile(string json) => File.WriteAllText(Path.Combine(_repo, RepoConfig.FileName), json);

    /// <summary>
    /// Runs a command line in-process. <see cref="_screen"/> gets both consoles in order; <see cref="_consoles"/> keeps
    /// them apart.
    /// </summary>
    private async Task<int> RunAsync(params string[] args) =>
        await CliApp.RunAsync(
            args,
            () => new HostWorkspace(_paths, _processes, _ports, _runner, _killer, _directory) {
                EnvironmentVariable = name => name == "SHOP_TOKEN" ? "made-up-token" : null,
            },
            _consoles.Console(),
            _output,
            _spawner,
            _consoles.ErrorConsole());

    /// <summary>
    /// The results of the one JSON document the standard output holds. Every --json test reads them here, and so also
    /// checks that nothing went to the normal console, which in a real run is the standard output too.
    /// </summary>
    private List<JsonElement> Results(out int exitCode)
    {
        Assert.True(_consoles.Normal.ToString().Length == 0, $"In JSON mode the standard output got text: {_consoles.Normal}");
        using JsonDocument document = JsonDocument.Parse(_output.ToString());
        exitCode = document.RootElement.GetProperty("exitCode").GetInt32();
        return [.. document.RootElement.GetProperty("results").EnumerateArray().Select(r => r.Clone())];
    }

    private void Run(string project, int pid)
    {
        _processes.Add(pid, _temp.PathTo("shop", "src", project, "bin", "Debug", "net11.0", project + ".exe"), project + ".exe");
        _killer.Running.Add(pid);
    }

    [Fact]
    public async Task Up_plans_every_host_with_dependencies_first()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("up", "--dry-run"));

        string screen = _screen.ToString();
        Assert.True(
            screen.IndexOf("Would start shop/api", StringComparison.Ordinal) <
            screen.IndexOf("Would start shop/web", StringComparison.Ordinal));
        Assert.Contains("Would start shop/api", screen);
    }

    [Fact]
    public async Task Up_for_a_group_starts_only_what_it_needs()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("up", "backend", "--dry-run"));

        Assert.Contains("Would start shop/api", _screen.ToString());
        Assert.DoesNotContain("shop/web", _screen.ToString());
    }

    [Fact]
    public async Task Up_outside_a_repository_asks_for_init_or_a_name()
    {
        _directory = _temp.Root;

        Assert.Equal(ExitCodes.Usage, await RunAsync("up"));

        Assert.Contains("orihosts init", _screen.ToString());
    }

    [Fact]
    public async Task Up_with_one_name_from_elsewhere_still_means_start()
    {
        _directory = _temp.Root;
        UserConfigLoader.Save(new UserConfig { Roots = [_temp.Root] }, _paths.UserConfigFile);

        Assert.Equal(ExitCodes.Ok, await RunAsync("up", "shop/web", "--dry-run"));

        Assert.Contains("Would start shop/web", _screen.ToString());
    }

    [Fact]
    public async Task Down_stops_the_repository_s_hosts_dependants_first()
    {
        Run("Shop.Api", 51);
        Run("Shop.Web", 52);

        Assert.Equal(ExitCodes.Ok, await RunAsync("down"));

        Assert.Equal([52, 51], _killer.Killed);
    }

    [Fact]
    public async Task Down_for_one_host_leaves_the_others()
    {
        Run("Shop.Api", 51);
        Run("Shop.Web", 52);

        Assert.Equal(ExitCodes.Ok, await RunAsync("down", "web"));

        Assert.Equal([52], _killer.Killed);
    }

    [Fact]
    public async Task Down_inside_a_worktree_stops_its_own_hosts()
    {
        // A coding agent's copy of the repository, with its own orihosts.json, run next to the main checkout.
        string tree = Path.Combine("shop", ".claude", "worktrees", "fix-cart");
        _temp.Write(Path.Combine(tree, ".git"), "gitdir: elsewhere");
        File.Copy(Path.Combine(_repo, RepoConfig.FileName), _temp.PathTo(tree, RepoConfig.FileName));
        var copies = new Dictionary<string, int> { ["Shop.Api"] = 61, ["Shop.Web"] = 62 };
        foreach ((string project, int pid) in copies) {
            _temp.WriteProject(Path.Combine(tree, "src", project), project, "http://localhost:7501");
            _temp.Write(Path.Combine(tree, "src", project, "bin", "Debug", "net11.0", project + ".runtimeconfig.json"), "{}");
            _processes.Add(pid, _temp.PathTo(tree, "src", project, "bin", "Debug", "net11.0", project + ".exe"), project + ".exe");
            _killer.Running.Add(pid);
        }

        Run("Shop.Api", 51);
        Run("Shop.Web", 52);
        _directory = _temp.PathTo(tree);

        Assert.Equal(ExitCodes.Ok, await RunAsync("down", "--json"));

        Assert.Equal([62, 61], _killer.Killed);
        List<JsonElement> results = Results(out _);
        Assert.Equal(["shop/web@fix-cart", "shop/api@fix-cart"], results.Select(r => r.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Wait_for_a_group_waits_for_its_hosts()
    {
        Run("Shop.Api", 51);   // listens on no port: running is ready

        Assert.Equal(ExitCodes.Ok, await RunAsync("wait", "backend", "--json"));

        JsonElement result = Assert.Single(Results(out int exitCode));
        Assert.Equal(0, exitCode);
        Assert.Equal("shop/api", result.GetProperty("name").GetString());
        Assert.Equal("wait", result.GetProperty("action").GetString());
        Assert.Equal("ready", result.GetProperty("outcome").GetString());
        Assert.Equal(51, result.GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Wait_for_a_host_that_is_not_running_fails()
    {
        Run("Shop.Api", 51);

        Assert.Equal(ExitCodes.Failed, await RunAsync("wait", "web", "--json"));

        JsonElement result = Assert.Single(Results(out _));
        Assert.Equal(("shop/web", "not-running"), (result.GetProperty("name").GetString(), result.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Build_runs_dotnet_build_for_each_project_and_stops_at_a_failure()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("build"));
        Assert.Equal(2, _runner.Calls.Count(c => c.Contains(" build ")));
        Assert.Contains("Shop.Api.csproj", _runner.Calls[0]);

        _runner.Calls.Clear();
        _runner.AttachedExitCode = 1;
        Assert.Equal(ExitCodes.Failed, await RunAsync("build"));
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Up_as_json_marks_what_was_skipped()
    {
        // The api's supervisor ends at once with no app: it failed, so the web that needs it is not tried.
        Assert.Equal(ExitCodes.Failed, await RunAsync("up", "--json"));

        List<JsonElement> results = Results(out int exitCode);
        Assert.Equal(1, exitCode);
        Assert.Equal(["shop/api", "shop/web"], results.Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(["failed", "skipped"], results.Select(r => r.GetProperty("outcome").GetString()));
        Assert.Equal("Not started, because api is not up.", results[1].GetProperty("message").GetString());
        Assert.Contains("Not started, because api is not up: web.", _screen.ToString());
    }

    [Fact]
    public async Task Build_as_json_interrupted_writes_its_one_document_with_what_was_built()
    {
        // The second build is where Ctrl+C lands: the runner ends it and says so.
        _runner.Answer = call => call.Contains("Shop.Web.csproj", StringComparison.Ordinal) ?
            throw new OperationCanceledException() :
            new CommandResult(0, "Build succeeded.", "");

        Assert.Equal(ExitCodes.Failed, await RunAsync("build", "--json"));

        using JsonDocument document = JsonDocument.Parse(_output.ToString());
        Assert.Equal("interrupted", document.RootElement.GetProperty("error").GetProperty("kind").GetString());
        Assert.Equal(["built"], Results(out _).Select(r => r.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Build_as_json_parses_errors()
    {
        const string Error =
            @"D:\x\shop\src\Shop.Web\Program.cs(7,5): error CS0103: The name 'Cart' does not exist in the current context " +
            @"[D:\x\shop\src\Shop.Web\Shop.Web.csproj]";
        string output = string.Join(
            '\n',
            @"  Shop.Api -> D:\x\shop\src\Shop.Api\bin\Debug\net11.0\Shop.Api.dll",
            Error,
            "",
            "Build FAILED.",
            "",
            Error,   // the summary repeats it
            "    0 Warning(s)",
            "    1 Error(s)");
        _runner.Answer = call => call.Contains("Shop.Web.csproj", StringComparison.Ordinal) ?
            new CommandResult(1, output, "") :
            new CommandResult(0, "Build succeeded.", "");

        Assert.Equal(ExitCodes.Failed, await RunAsync("build", "--json"));

        List<JsonElement> results = Results(out int exitCode);
        Assert.Equal(1, exitCode);
        Assert.Equal(["built", "failed"], results.Select(r => r.GetProperty("outcome").GetString()));
        Assert.All(results, r => Assert.Equal("build", r.GetProperty("action").GetString()));
        JsonElement error = Assert.Single(results[1].GetProperty("errors").EnumerateArray());
        Assert.Equal(@"D:\x\shop\src\Shop.Web\Program.cs", error.GetProperty("file").GetString());
        Assert.Equal(7, error.GetProperty("line").GetInt32());
        Assert.Equal("CS0103", error.GetProperty("code").GetString());
        Assert.Equal(@"D:\x\shop\src\Shop.Web\Shop.Web.csproj", error.GetProperty("project").GetString());
    }

    [Theory]
    [InlineData("up")]
    [InlineData("down")]
    [InlineData("build")]
    public async Task A_mistyped_option_is_not_taken_for_a_host_or_group(string command)
    {
        Run("Shop.Api", 51);

        // Without the check, "--nope" would be one name from outside the repository and fail as "no host matches".
        Assert.Equal(ExitCodes.Usage, await RunAsync(command, "--nope"));

        Assert.Empty(_runner.Calls);
        Assert.Empty(_killer.Killed);
    }

    [Fact]
    public async Task Config_validate_says_what_is_wrong()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("config", "validate"));

        WriteRepoFile("""{ "hosts": { "api": { "project": "src/Nowhere" } }, "roots": [ "C:\\" ] }""");
        Assert.Equal(ExitCodes.Usage, await RunAsync("config", "validate"));
        Assert.Contains("machine-wide", _screen.ToString());
    }

    [Fact]
    public async Task Config_show_masks_what_looks_like_a_secret()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("config", "show", "--repo"));

        string json = _output.ToString();
        Assert.DoesNotContain("made-up-key-123", json);
        Assert.Contains("${SHOP_TOKEN}", json);   // a reference is not a secret
        Assert.Contains("plain", json);
    }

    [Fact]
    public async Task Init_proposes_a_file_and_refuses_to_replace_one()
    {
        _temp.Write(Path.Combine("shop", "Shop.slnx"), "<Solution />");
        _runner.Answer = call => call.Contains(" sln ") ?
            new CommandResult(0, "src\\Shop.Api\\Shop.Api.csproj\nsrc\\Shop.Web\\Shop.Web.csproj\n", "") :
            new CommandResult(
                0,
                """{ "Properties": { "OutputType": "Exe", "UsingMicrosoftNETSdkWeb": "true" }, "Items": { "PackageReference": [] } }""",
                "");

        Assert.Equal(ExitCodes.Refused, await RunAsync("init"));
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--dry-run"));

        string json = _output.ToString();
        Assert.Contains("\"api\"", json);
        Assert.Contains("\"project\": \"src/Shop.Web/Shop.Web.csproj\"", json);
        Assert.False(File.Exists(Path.Combine(_repo, ConfigSchema.RepoFileName)));   // a dry run writes nothing

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--force"));
        Assert.True(File.Exists(Path.Combine(_repo, ConfigSchema.RepoFileName)));
        Assert.Equal(["api", "web"], RepoConfigLoader.Load(Path.Combine(_repo, RepoConfig.FileName)).Hosts.Keys);
    }

    [Fact]
    public async Task Init_global_writes_the_user_config_once()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--global", "--root", _temp.Root));
        Assert.Equal([_temp.Root], UserConfigLoader.Load(_paths.UserConfigFile).Roots);
        Assert.Equal(ExitCodes.Refused, await RunAsync("init", "--global", "--root", _temp.Root));
    }

    [Fact]
    public async Task Init_agent_writes_both_files_once_and_a_dry_run_writes_nothing()
    {
        _directory = _temp.PathTo("shop", "src");   // the repository's root is found from below it
        string claude = Path.Combine(_repo, "CLAUDE.md");
        string agents = Path.Combine(_repo, "AGENTS.md");

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent", "--dry-run"));
        Assert.False(File.Exists(claude));
        Assert.False(File.Exists(agents));
        Assert.Contains("Would write " + claude, _screen.ToString());
        Assert.Contains("orihosts agent", _output.ToString());

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        string written = File.ReadAllText(claude);
        Assert.Contains("<!-- orihosts:begin sha=", written);
        Assert.Contains("`orihosts agent`", written);
        Assert.Equal(written, File.ReadAllText(agents));

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        Assert.Equal(written, File.ReadAllText(claude));
        Assert.Contains($"{agents} already has the orihosts section", _screen.ToString());
    }

    [Fact]
    public async Task Init_agent_writes_only_AGENTS_md_when_CLAUDE_md_imports_it()
    {
        string claude = _temp.Write(Path.Combine("shop", "CLAUDE.md"), "# Shop\n\n@AGENTS.md\n");

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));

        Assert.Equal("# Shop\n\n@AGENTS.md\n", File.ReadAllText(claude));
        Assert.Contains("orihosts agent", File.ReadAllText(Path.Combine(_repo, "AGENTS.md")));
    }

    [Fact]
    public async Task Init_agent_refuses_a_section_edited_by_hand_unless_forced()
    {
        string agents = _temp.Write(Path.Combine("shop", "AGENTS.md"), "# Shop\n");
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        Assert.False(File.Exists(Path.Combine(_repo, "CLAUDE.md")));   // only the file there was
        string edited = File.ReadAllText(agents).Replace("orihosts agent", "orihosts agent, please", StringComparison.Ordinal);
        File.WriteAllText(agents, edited);

        Assert.Equal(ExitCodes.Refused, await RunAsync("init", "--agent"));
        Assert.Contains(agents, _screen.ToString());
        Assert.Equal(edited, File.ReadAllText(agents));

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent", "--force"));
        Assert.DoesNotContain("please", File.ReadAllText(agents));
        Assert.StartsWith("# Shop\n", File.ReadAllText(agents), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_agent_changes_neither_file_when_one_of_them_was_edited_by_hand()
    {
        string claude = _temp.Write(Path.Combine("shop", "CLAUDE.md"), "# Shop\n");
        string agents = _temp.Write(Path.Combine("shop", "AGENTS.md"), "# Shop for agents\n");
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        string edited = File.ReadAllText(agents).Replace("orihosts agent", "orihosts agent, please", StringComparison.Ordinal);
        File.WriteAllText(agents, edited);
        File.WriteAllText(claude, "# Shop, renamed\n");   // fine: it has no section, and would get one

        Assert.Equal(ExitCodes.Refused, await RunAsync("init", "--agent"));

        Assert.Equal("# Shop, renamed\n", File.ReadAllText(claude));
        Assert.Equal(edited, File.ReadAllText(agents));
    }

    [Fact]
    public async Task Init_agent_dry_run_shows_what_a_section_edited_by_hand_would_get()
    {
        string agents = _temp.Write(Path.Combine("shop", "AGENTS.md"), "# Shop\n");
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        string edited = File.ReadAllText(agents).Replace("orihosts agent", "orihosts agent, please", StringComparison.Ordinal);
        File.WriteAllText(agents, edited);

        // Without --force: the refusal the real run would meet, after what it would do.
        Assert.Equal(ExitCodes.Refused, await RunAsync("init", "--agent", "--dry-run"));
        Assert.Contains($"Would refuse {agents}", _screen.ToString());
        Assert.Contains("--dry-run as well", _screen.ToString());
        Assert.Contains("<!-- orihosts:begin sha=", _output.ToString());

        // With it: what would be written, and nothing written.
        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent", "--force", "--dry-run"));
        Assert.Contains($"Would write {agents}: the orihosts section, which was edited by hand, replaced (--force).", _screen.ToString());
        Assert.Equal(edited, File.ReadAllText(agents));
    }

    [Fact]
    public async Task Init_agent_refuses_a_file_that_is_not_UTF_8_and_writes_neither()
    {
        string claude = _temp.Write(Path.Combine("shop", "CLAUDE.md"), "# Shop\n");
        string agents = Path.Combine(_repo, "AGENTS.md");
        byte[] ansi = [.. "# Caf"u8, 0xE9, (byte)'\n'];   // an e with an acute accent, as Windows-1252 saves it
        File.WriteAllBytes(agents, ansi);

        Assert.Equal(ExitCodes.Refused, await RunAsync("init", "--agent"));

        Assert.Contains($"{agents} is not UTF-8", _screen.ToString());
        Assert.Equal(ansi, File.ReadAllBytes(agents));
        Assert.Equal("# Shop\n", File.ReadAllText(claude));
    }

    [Fact]
    public async Task Init_agent_keeps_a_UTF_16_file_in_UTF_16_and_a_UTF_8_one_with_its_byte_order_mark()
    {
        string claude = Path.Combine(_repo, "CLAUDE.md");
        string agents = Path.Combine(_repo, "AGENTS.md");
        File.WriteAllText(claude, "# Shop\r\n", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));   // as PowerShell 5 saves it
        File.WriteAllText(agents, "# Shop\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));

        byte[] utf16 = File.ReadAllBytes(claude);
        Assert.Equal([0xFF, 0xFE], utf16[..2]);
        Assert.Contains("`orihosts agent`", Encoding.Unicode.GetString(utf16[2..]));
        byte[] utf8 = File.ReadAllBytes(agents);
        Assert.Equal([0xEF, 0xBB, 0xBF], utf8[..3]);
        Assert.Contains("`orihosts agent`", Encoding.UTF8.GetString(utf8[3..]));

        Assert.Equal(ExitCodes.Ok, await RunAsync("init", "--agent"));
        Assert.Contains($"{claude} already has the orihosts section", _screen.ToString());
    }

    [Fact]
    public async Task Init_agent_writes_no_file_when_one_cannot_be_written()
    {
        string claude = _temp.Write(Path.Combine("shop", "CLAUDE.md"), "# Shop\n");
        string agents = _temp.Write(Path.Combine("shop", "AGENTS.md"), "# Shop for agents\n");
        File.SetAttributes(agents, FileAttributes.ReadOnly);
        try {
            Assert.Equal(ExitCodes.Failed, await RunAsync("init", "--agent"));

            Assert.Contains($"{agents} cannot be written", _screen.ToString());
            Assert.Equal("# Shop\n", File.ReadAllText(claude));
            Assert.Equal("# Shop for agents\n", File.ReadAllText(agents));
        }
        finally {
            File.SetAttributes(agents, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData("--global")]
    [InlineData("--no-schema")]
    [InlineData("--root", "made-up")]
    [InlineData("--solution", "Shop.slnx")]
    public async Task Init_agent_with_an_option_for_orihosts_json_is_a_usage_error(params string[] other)
    {
        Assert.Equal(ExitCodes.Usage, await RunAsync(["init", "--agent", .. other]));

        Assert.Contains("--agent", _screen.ToString());
        Assert.False(File.Exists(Path.Combine(_repo, "AGENTS.md")));
    }

    public void Dispose() => _temp.Dispose();
}

/// <summary>The ef command against a made-up machine: dotnet ef itself is never run.</summary>
public sealed class EfCliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeCommandRunner _runner = new();
    private readonly StringWriter _screen = new();
    private readonly AppPaths _paths;
    private readonly string _repo;

    public EfCliTests()
    {
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _repo = _temp.CreateFolder("shop");
        _temp.CreateFolder(Path.Combine("shop", ".git"));
        _temp.WriteProject(Path.Combine("shop", "src", "Shop.Api"), "Shop.Api", "http://localhost:7401");
        _temp.WriteProject(Path.Combine("shop", "src", "Shop.Web"), "Shop.Web", "http://localhost:7411");
        File.WriteAllText(
            Path.Combine(_repo, RepoConfig.FileName),
            """
            {
              "hosts": {
                "api": { "project": "src/Shop.Api", "ef": { "context": "ShopDbContext", "migrationsProject": "src/Shop.Data", "guard": { "database": "ShopDev", "requireFile": "data/ShopDev.mdf" } } },
                "web": { "project": "src/Shop.Web" }
              }
            }
            """);
        _temp.Write(Path.Combine("shop", "data", "ShopDev.mdf"), "");
    }

    private async Task<int> RunAsync(params string[] args)
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_screen),
        });
        console.Profile.Width = 500;
        return await CliApp.RunAsync(
            args,
            () => new HostWorkspace(_paths, new FakeProcessInspector(), new FakePortInspector(), _runner, new FakeProcessKiller(), _repo),
            console,
            new StringWriter());
    }

    private void InfoSays(string database) =>
        _runner.Answer = _ => new CommandResult(
            0,
            $$"""
            Build started...
            Build succeeded.
            { "providerName": "Microsoft.EntityFrameworkCore.SqlServer", "databaseName": "{{database}}", "dataSource": "localhost", "options": "None" }
            """,
            "");

    [Fact]
    public async Task Migrations_add_fills_in_the_projects_and_the_context()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("ef", "api", "migrations", "add", "AddOrders", "--", "--output-dir", "Migrations"));

        string call = Assert.Single(_runner.Calls);
        Assert.Contains("ef migrations add AddOrders --startup-project", call);
        Assert.Contains(Path.Combine("src", "Shop.Data"), call);

        // The tool's own options first, what was passed after '--' last.
        Assert.EndsWith("--context ShopDbContext --output-dir Migrations", call);
    }

    [Theory]
    [InlineData("--connection", "Server=.;Database=ShopProd")]
    [InlineData("--connection=Server=.;Database=ShopProd", null)]
    [InlineData("--context", "OtherContext")]
    [InlineData("-c", "OtherContext")]
    [InlineData("--project", "elsewhere")]
    [InlineData("--startup-project", "elsewhere")]
    [InlineData("--", "--environment=Production")]
    public async Task Update_refuses_an_option_that_would_point_it_at_another_database(string option, string? value)
    {
        InfoSays("ShopDev");
        string[] passed = value is null ? [option] : [option, value];

        Assert.Equal(ExitCodes.Refused, await RunAsync(["ef", "api", "update", "--", .. passed]));
        Assert.Equal(ExitCodes.Refused, await RunAsync(["ef", "api", "migrations", "remove", "--", .. passed]));
        Assert.Equal(ExitCodes.Refused, await RunAsync(["ef", "api", "update", "--dry-run", "--", .. passed]));

        Assert.Empty(_runner.Calls);   // neither the question nor the update ran
        Assert.Contains("Not run:", _screen.ToString());
    }

    [Fact]
    public async Task Update_checks_the_server_too_when_the_guard_names_one()
    {
        string file = Path.Combine(_repo, RepoConfig.FileName);
        string text = File.ReadAllText(file);

        File.WriteAllText(file, text.Replace("\"database\": \"ShopDev\",", "\"database\": \"ShopDev\", \"server\": \"db.example.test\","));
        InfoSays("ShopDev");   // the right name, on localhost
        Assert.Equal(ExitCodes.Refused, await RunAsync("ef", "api", "update"));
        Assert.Contains("points at server 'localhost'", _screen.ToString());
        Assert.Single(_runner.Calls);   // the question only

        File.WriteAllText(file, text.Replace("\"database\": \"ShopDev\",", "\"database\": \"ShopDev\", \"server\": \"LOCALHOST\","));
        Assert.Equal(ExitCodes.Ok, await RunAsync("ef", "api", "update"));
    }

    [Fact]
    public async Task Update_still_takes_a_migration_name_and_harmless_options()
    {
        InfoSays("ShopDev");

        Assert.Equal(ExitCodes.Ok, await RunAsync("ef", "api", "update", "AddOrders", "--", "--verbose"));

        Assert.EndsWith("--context ShopDbContext AddOrders --verbose", _runner.Calls[1]);
    }

    [Fact]
    public async Task Update_runs_when_the_context_points_at_the_named_database()
    {
        InfoSays("shopdev");

        Assert.Equal(ExitCodes.Ok, await RunAsync("ef", "api", "update"));

        Assert.Equal(2, _runner.Calls.Count);
        Assert.Contains("ef dbcontext info --json", _runner.Calls[0]);
        Assert.Contains("ef database update", _runner.Calls[1]);
    }

    [Fact]
    public async Task Update_is_refused_for_any_other_database()
    {
        InfoSays("ShopProd");

        Assert.Equal(ExitCodes.Refused, await RunAsync("ef", "api", "update"));

        Assert.Single(_runner.Calls);   // the question was asked; the update never ran
        Assert.Contains("allows only 'ShopDev'", _screen.ToString());
    }

    [Fact]
    public async Task Update_is_refused_when_the_database_cannot_be_read_or_its_file_is_missing()
    {
        _runner.Answer = _ => new CommandResult(0, "Build succeeded.", "");
        Assert.Equal(ExitCodes.Refused, await RunAsync("ef", "api", "update"));

        File.Delete(Path.Combine(_repo, "data", "ShopDev.mdf"));
        _runner.Calls.Clear();
        Assert.Equal(ExitCodes.Refused, await RunAsync("ef", "api", "update"));
        Assert.Empty(_runner.Calls);
        Assert.Contains("does not let an update create a database", _screen.ToString());
    }

    [Fact]
    public async Task Update_is_refused_for_a_host_that_names_no_database()
    {
        Assert.Equal(ExitCodes.Refused, await RunAsync("ef", "web", "update"));

        Assert.Empty(_runner.Calls);
        Assert.Contains("\"guard\"", _screen.ToString());
    }

    [Fact]
    public async Task A_command_ef_does_not_have_and_a_name_that_fits_two_hosts_are_usage_errors()
    {
        Assert.Equal(ExitCodes.Usage, await RunAsync("ef", "api", "scaffold"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("ef", "Shop", "migrations", "list"));

        Assert.Empty(_runner.Calls);
        Assert.Contains("matches several projects", _screen.ToString());
    }

    [Fact]
    public async Task A_repository_file_that_cannot_be_read_is_named_when_its_host_is_asked_for()
    {
        File.WriteAllText(
            Path.Combine(_repo, RepoConfig.FileName),
            "{ \"hosts\": { \"api\": { \"project\": \"src/Shop.Api\", \"port\": 1 } } }");

        Assert.Equal(ExitCodes.Usage, await RunAsync("ef", "api", "update"));

        Assert.Contains("orihosts.json cannot be used", _screen.ToString());
        Assert.Contains("port", _screen.ToString());
    }

    [Fact]
    public async Task A_dry_run_shows_the_command_and_runs_nothing()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("ef", "api", "update", "--dry-run"));

        Assert.Empty(_runner.Calls);
        Assert.Contains("Would run: dotnet ef database update", _screen.ToString());
    }

    public void Dispose() => _temp.Dispose();
}
