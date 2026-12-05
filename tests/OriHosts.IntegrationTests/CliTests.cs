using System.IO.Pipes;
using System.Text.Json;
using OriHosts.Cli;
using OriHosts.Config;
using OriHosts.Core.Tests;
using OriHosts.Health;
using OriHosts.Launch;
using OriHosts.Logs;
using OriHosts.Platform;
using OriHosts.State;
using Spectre.Console;

namespace OriHosts.IntegrationTests;

/// <summary>The command line run in-process against a made-up machine: no real process is looked at or touched.</summary>
public sealed class CliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeProcessInspector _processes = new();
    private readonly FakePortInspector _ports = new();
    private readonly FakeProcessKiller _killer = new();
    private readonly FakeDetachedSpawner _spawner = new();
    private readonly StringWriter _screen = new();
    private readonly StringWriter _output = new();
    private readonly ConsoleCapture _consoles;
    private readonly AppPaths _paths;
    private readonly string _shopApp;
    private IHealthProbe? _probe;

    public CliTests()
    {
        _consoles = new ConsoleCapture(_screen);
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7811");
        _shopApp = _temp.PathTo("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.exe");

        // A .NET app is an executable with its runtimeconfig beside it.
        _temp.Write(Path.Combine("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.runtimeconfig.json"), "{}");
        _temp.Write(Path.Combine("prod", "Shop.Web.runtimeconfig.json"), "{}");

        var config = new UserConfig { Roots = [_temp.PathTo("code")] };
        config.Protected.Add(new ProtectedHostConfig { Name = "shop-prod", Path = _temp.PathTo("prod"), Note = "Hands off." });
        UserConfigLoader.Save(config, _paths.UserConfigFile);
    }

    /// <summary>
    /// Runs a command line in-process. <see cref="_screen"/> gets both consoles in order; <see cref="_consoles"/> keeps
    /// them apart, so that a test can see what went to the standard output and what to the error stream.
    /// </summary>
    private async Task<int> RunAsync(params string[] args) =>
        await CliApp.RunAsync(
            args,
            () => _probe is null ?
                new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer) :
                new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer) { Probe = _probe },
            _consoles.Console(),
            _output,
            _spawner,
            _consoles.ErrorConsole());

    /// <summary>
    /// The whole standard output read as one JSON document: anything else there fails the parse. Every --json test
    /// reads its document here, and so also checks that nothing went to the normal console, which in a real run is the
    /// standard output too.
    /// </summary>
    private JsonElement Document()
    {
        Assert.True(_consoles.Normal.ToString().Length == 0, $"In JSON mode the standard output got text: {_consoles.Normal}");
        using JsonDocument document = JsonDocument.Parse(_output.ToString());
        return document.RootElement.Clone();
    }

    private static JsonElement OnlyResult(JsonElement document) => Assert.Single(document.GetProperty("results").EnumerateArray());

    /// <summary>A start that comes up: the supervisor runs, the app appears on its port and answers 200.</summary>
    private void StartsAndAnswers()
    {
        _probe = new FakeHealthProbe();
        _spawner.OnSpawn = () => {
            _processes.Add(41, _shopApp, "Shop.Web.exe", started: DateTime.Now);
            _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));
            _killer.Running.Add(41);
            _killer.Running.Add(_spawner.Pid);
        };
    }

    private void RunShop(int pid = 41, string commandLine = "Shop.Web.exe")
    {
        _processes.Add(pid, _shopApp, commandLine);
        _killer.Running.Add(pid);
    }

    [Fact]
    public async Task No_arguments_lists_the_running_hosts()
    {
        RunShop();

        Assert.Equal(ExitCodes.Ok, await RunAsync());

        Assert.Contains("shop", _screen.ToString());
        Assert.Contains("41", _screen.ToString());
    }

    [Fact]
    public async Task List_as_json_is_redacted()
    {
        RunShop(commandLine: "Shop.Web.exe --api-key made-up-key-123");

        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "--all", "--no-health", "--json"));

        string json = _output.ToString();
        Assert.Contains("\"name\": \"shop\"", json);
        Assert.Contains("\"kind\": \"dev\"", json);
        Assert.DoesNotContain("made-up-key-123", json);
    }

    [Fact]
    public async Task A_host_name_alone_means_info()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("shop"));

        string screen = _screen.ToString();
        Assert.Contains("○ down", screen);
        Assert.Contains("Shop.Web.csproj", screen);
        Assert.Contains("profile1: http://localhost:7811", screen);
    }

    [Fact]
    public async Task A_protected_host_is_not_stopped_without_force()
    {
        _processes.Add(50, _temp.PathTo("prod", "Shop.Web.exe"));
        _killer.Running.Add(50);

        Assert.Equal(ExitCodes.Refused, await RunAsync("stop", "shop-prod"));

        Assert.Empty(_killer.Killed);
        Assert.Contains("shop-prod (pid 50) is protected: add --force to stop it anyway. Hands off.", _screen.ToString());
    }

    private void ProtectWithTenantGuard(string? server = null)
    {
        _temp.Write(Path.Combine("prod", "Shop.Web.exe"), "");
        var config = new UserConfig { Roots = [_temp.PathTo("code")] };
        config.Protected.Add(new ProtectedHostConfig {
            Name = "shop-prod",
            Path = _temp.PathTo("prod"),
            Start = new ProtectedStartConfig { Exe = "Shop.Web.exe" },
            Guards = [new GuardConfig { Type = UserConfigLoader.OrchardTenantsGuard, Database = "ShopCopy", Server = server }],
        });
        UserConfigLoader.Save(config, _paths.UserConfigFile);
    }

    private void Tenant(string name, string? settings)
    {
        _temp.CreateFolder(Path.Combine("prod", "App_Data", "Sites", name));
        if (settings is not null) {
            _temp.Write(Path.Combine("prod", "App_Data", "Sites", name, "appsettings.json"), settings);
        }
    }

    [Fact]
    public async Task The_tenant_guard_passes_only_when_every_tenant_is_read_and_is_on_the_named_database()
    {
        ProtectWithTenantGuard();
        Tenant("Default", """{ "ConnectionString": "Server=.;Database=ShopCopy;Trusted_Connection=True" }""");
        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop-prod", "--force", "--dry-run"));

        // Settings that cannot be read, or are not there, are a tenant on a database nobody can name: refused.
        Tenant("Broken", """{ "ConnectionString": "Server=.;Database=ShopProd" """);
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod", "--force", "--dry-run"));
        Assert.Contains("the settings of Broken are missing or cannot be read", _screen.ToString());

        Directory.Delete(_temp.PathTo("prod", "App_Data", "Sites", "Broken"), recursive: true);
        Tenant("Empty", null);
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod", "--force", "--dry-run"));

        Directory.Delete(_temp.PathTo("prod", "App_Data", "Sites", "Empty"), recursive: true);
        Tenant("Other", """{ "ConnectionString": "Server=.;Database=ShopProd" }""");
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod", "--force", "--dry-run"));
        Assert.Contains("they are on ShopCopy, ShopProd", _screen.ToString());
    }

    [Fact]
    public async Task The_tenant_guard_checks_the_server_too_when_it_names_one()
    {
        ProtectWithTenantGuard(server: @"(localdb)\MSSQLLocalDB");
        Tenant("Default", """{ "ConnectionString": "Server=(LocalDb)\\MSSQLLocalDB;Database=ShopCopy;Trusted_Connection=True" }""");
        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop-prod", "--force", "--dry-run"));

        // The same database name on another server is another database.
        Tenant("Other", """{ "ConnectionString": "Data Source=db.example.test;Initial Catalog=ShopCopy" }""");
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod", "--force", "--dry-run"));
        Assert.Contains(@"must be on server (localdb)\MSSQLLocalDB", _screen.ToString());
        Assert.Contains("db.example.test", _screen.ToString());
    }

    [Fact]
    public async Task A_host_that_orihosts_already_started_is_not_started_a_second_time()
    {
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = RunStateStore.IdFor("shop"),
            Name = "shop",
            WorkingDirectory = _temp.PathTo("code"),
            Log = "shop.log",
            ErrorLog = "shop.err.log",
            SupervisorPid = 77,
        });
        _killer.Running.Add(77);   // still building: no app to see yet

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop", "--dry-run"));
        Assert.Contains("already started by orihosts", _screen.ToString());
    }

    [Fact]
    public async Task Newport_wants_at_least_one_block()
    {
        Assert.Equal(ExitCodes.Usage, await RunAsync("newport", "--count", "0"));
    }

    [Fact]
    public async Task Part_of_a_protected_host_s_name_never_picks_it()
    {
        ProtectWithTenantGuard();
        Tenant("Default", """{ "ConnectionString": "Server=.;Database=ShopCopy" }""");

        // "prod" is no host: it must not be read as shop-prod, least of all with --force.
        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "prod", "--force", "--dry-run"));
        Assert.DoesNotContain("Would start", _screen.ToString());
    }

    [Fact]
    public async Task A_command_line_that_does_not_parse_is_a_usage_error()
    {
        Assert.Equal(ExitCodes.Usage, await RunAsync("list", "--bogus"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("port", "not-a-number"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("start"));
    }

    [Fact]
    public async Task Clean_of_a_folder_that_is_not_there_says_so()
    {
        Assert.Equal(ExitCodes.Failed, await RunAsync("clean", _temp.PathTo("nowhere"), "--dry-run"));
        Assert.Contains("is not a folder", _screen.ToString());
    }

    [Fact]
    public async Task Stop_ends_the_host_and_dry_run_does_not()
    {
        RunShop();

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop", "--dry-run"));
        Assert.Empty(_killer.Killed);
        Assert.Contains("Would stop shop (pid 41)", _screen.ToString());

        Assert.Equal(ExitCodes.Ok, await RunAsync("kill", "41"));
        Assert.Equal([41], _killer.Killed);
    }

    [Fact]
    public async Task Start_refuses_a_taken_port_and_a_dry_run_starts_nothing()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop", "--watch", "--dry-run"));
        Assert.Contains("Would start shop (profile1): dotnet watch --non-interactive run --project", _screen.ToString());
        Assert.False(Directory.Exists(_paths.StateDir));
        Assert.False(Directory.Exists(_paths.LogDir));

        _processes.Add(60, @"C:\Tools\squatter.exe");
        _ports.Open.Add(new Listener(60, 7811, "127.0.0.1"));
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop"));
        Assert.Contains("Port 7811 is taken by pid 60 (squatter)", _screen.ToString());
    }

    [Fact]
    public async Task Start_says_when_it_is_already_running_and_names_a_missing_profile()
    {
        RunShop();
        _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));

        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop"));
        Assert.Contains("shop is already running (pid 41)", _screen.ToString());

        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "shop", "--launch-profile", "nope"));
        Assert.Contains("has no launch profile 'nope'. It has: profile1.", _screen.ToString());
    }

    [Fact]
    public async Task Protected_hosts_need_force_and_a_recipe_to_start()
    {
        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod"));
        Assert.Contains("shop-prod is protected: add --force", _screen.ToString());

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop-prod", "--force"));
        Assert.Contains("has no start recipe", _screen.ToString());
    }

    [Fact]
    public async Task Port_and_newport_report_as_json()
    {
        RunShop();
        _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));

        Assert.Equal(ExitCodes.Ok, await RunAsync("port", "7811", "--json"));
        Assert.Contains("\"free\": false", _output.ToString());
        Assert.Contains("\"host\": \"shop\"", _output.ToString());

        Assert.Equal(ExitCodes.Ok, await RunAsync("free", "--from", "7810", "--json"));
        Assert.Contains("\"first\": 7820", _output.ToString());
    }

    [Fact]
    public async Task Completion_offers_commands_and_names()
    {
        await RunAsync("scan");
        _output.GetStringBuilder().Clear();

        await RunAsync("__complete", "orihosts sto");
        Assert.Equal(
            ["stop", "stopall"],
            _output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        _output.GetStringBuilder().Clear();
        await RunAsync("__complete", "orihosts start sh");
        Assert.Equal(
            ["shop", "shop-prod"],
            _output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task A_broken_config_is_a_clear_error_not_a_stack_trace()
    {
        File.WriteAllText(_paths.UserConfigFile, """{ "rots": [] }""");

        Assert.Equal(ExitCodes.Usage, await RunAsync("list"));
        Assert.Contains("error:", _screen.ToString());
        Assert.Contains("rots", _screen.ToString());
    }

    [Fact]
    public async Task Start_as_json_writes_one_document_and_nothing_else()
    {
        StartsAndAnswers();

        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop", "--json"));

        JsonElement document = Document();
        Assert.Equal(0, document.GetProperty("exitCode").GetInt32());
        Assert.False(document.TryGetProperty("error", out _));
        JsonElement result = OnlyResult(document);
        Assert.Equal("shop", result.GetProperty("name").GetString());
        Assert.Equal("start", result.GetProperty("action").GetString());
        Assert.Equal("started", result.GetProperty("outcome").GetString());
        Assert.False(result.GetProperty("dryRun").GetBoolean());
        Assert.Equal(41, result.GetProperty("pid").GetInt32());
        Assert.Equal(200, result.GetProperty("healthCode").GetInt32());
        Assert.Equal("profile1", result.GetProperty("profile").GetString());
        Assert.EndsWith(".log", result.GetProperty("log").GetString());

        // What a person would read went to the error stream, which in these tests is the screen.
        Assert.Contains("Starting shop (profile1)", _screen.ToString());
        Assert.Contains("shop is up at", _screen.ToString());
    }

    [Fact]
    public async Task A_failed_start_as_json_lists_the_build_errors()
    {
        string log = Path.Combine(_paths.LogDir, RunStateStore.IdFor("shop") + ".log");
        string[] lines = [
            "Building...",
            @"D:\x\shop\Program.cs(3,14): error CS1002: ; expected [D:\x\shop\Shop.Web.csproj]",
            "",
            "The build failed. Fix the build errors and run again.",
        ];
        _spawner.OnSpawn = () => File.WriteAllLines(log, lines);   // and the supervisor is gone before any app appears

        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "shop", "--json"));

        JsonElement document = Document();
        Assert.Equal(1, document.GetProperty("exitCode").GetInt32());
        JsonElement result = OnlyResult(document);
        Assert.Equal("build-failed", result.GetProperty("outcome").GetString());
        Assert.Equal(log, result.GetProperty("log").GetString());
        JsonElement error = Assert.Single(result.GetProperty("errors").EnumerateArray());
        Assert.Equal(@"D:\x\shop\Program.cs", error.GetProperty("file").GetString());
        Assert.Equal(3, error.GetProperty("line").GetInt32());
        Assert.Equal(14, error.GetProperty("column").GetInt32());
        Assert.Equal("CS1002", error.GetProperty("code").GetString());
        Assert.Equal("; expected", error.GetProperty("message").GetString());
        Assert.Equal(
            "The build failed. Fix the build errors and run again.",
            result.GetProperty("logTail").EnumerateArray().Last().GetString());
        Assert.Contains("without starting", _screen.ToString());
    }

    [Fact]
    public async Task A_refused_port_as_json_says_refused()
    {
        _processes.Add(60, @"C:\Tools\squatter.exe");
        _ports.Open.Add(new Listener(60, 7811, "127.0.0.1"));

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop", "--json"));

        JsonElement document = Document();
        Assert.Equal(3, document.GetProperty("exitCode").GetInt32());
        JsonElement result = OnlyResult(document);
        Assert.Equal("refused", result.GetProperty("outcome").GetString());
        Assert.Contains("Port 7811 is taken by pid 60 (squatter)", result.GetProperty("message").GetString());
        Assert.False(Directory.Exists(_paths.StateDir));
    }

    [Fact]
    public async Task Stop_as_json_of_nothing_is_not_running()
    {
        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("stop", result.GetProperty("action").GetString());
        Assert.Equal("not-running", result.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task An_unknown_name_as_json_is_an_error_document()
    {
        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "nowhere", "--json"));

        JsonElement document = Document();
        Assert.Equal(1, document.GetProperty("exitCode").GetInt32());
        Assert.Empty(document.GetProperty("results").EnumerateArray());
        Assert.Equal("not-found", document.GetProperty("error").GetProperty("kind").GetString());
        Assert.Contains("nowhere", document.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_dry_run_as_json_says_what_would_be_done_and_does_nothing()
    {
        RunShop();
        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop", "--dry-run", "--json"));
        JsonElement stop = OnlyResult(Document());
        Assert.Equal("stopped", stop.GetProperty("outcome").GetString());
        Assert.True(stop.GetProperty("dryRun").GetBoolean());
        Assert.Equal(41, stop.GetProperty("pid").GetInt32());
        Assert.Empty(_killer.Killed);

        _processes.Processes.Clear();
        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await RunAsync("start", "shop", "--dry-run", "--json"));
        JsonElement start = OnlyResult(Document());
        Assert.Equal("started", start.GetProperty("outcome").GetString());
        Assert.True(start.GetProperty("dryRun").GetBoolean());
        Assert.StartsWith("Would start shop (profile1)", start.GetProperty("message").GetString());
        Assert.False(Directory.Exists(_paths.StateDir));
    }

    /// <summary>A worktree copy of shop, the way a coding agent makes one; returns the copy's app.</summary>
    private string WorktreeCopy(string url)
    {
        string tree = Path.Combine("code", "shop", ".claude", "worktrees", "fix-cart");
        _temp.Write(Path.Combine(tree, ".git"), "gitdir: elsewhere");
        _temp.WriteProject(tree, "Shop.Web", url);
        _temp.Write(Path.Combine(tree, "bin", "Debug", "net11.0", "Shop.Web.runtimeconfig.json"), "{}");
        return _temp.PathTo(tree, "bin", "Debug", "net11.0", "Shop.Web.exe");
    }

    [Fact]
    public async Task Stop_by_the_exact_name_leaves_the_worktree_copy()
    {
        RunShop();
        _processes.Add(42, WorktreeCopy("http://localhost:7821"), "Shop.Web.exe");
        _killer.Running.Add(42);

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop"));
        Assert.Equal([41], _killer.Killed);

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop@fix-cart"));
        Assert.Equal([41, 42], _killer.Killed);
    }

    [Fact]
    public async Task Restart_of_a_worktree_host_starts_the_worktree_project()
    {
        string copy = WorktreeCopy("http://localhost:7821");
        _processes.Add(42, copy, "Shop.Web.exe");
        _killer.Running.Add(42);
        string? started = null;
        _probe = new FakeHealthProbe();
        _spawner.OnSpawn = () => {
            started = LaunchPlanFile.Read(Path.Combine(_paths.StateDir, "shop_fix-cart.plan")).Project;
            _processes.Add(43, copy, "Shop.Web.exe", started: DateTime.Now);
            _ports.Open.Add(new Listener(43, 7821, "127.0.0.1"));
            _killer.Running.Add(43);
            _killer.Running.Add(_spawner.Pid);
        };

        Assert.Equal(ExitCodes.Ok, await RunAsync("restart", "shop@fix-cart", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("shop@fix-cart", result.GetProperty("name").GetString());
        Assert.Equal("restart", result.GetProperty("action").GetString());
        Assert.Equal("started", result.GetProperty("outcome").GetString());
        Assert.Equal(43, result.GetProperty("pid").GetInt32());
        Assert.Equal(_temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart", "Shop.Web.csproj"), started);
        Assert.Equal([42], _killer.Killed);
    }

    [Fact]
    public async Task A_taken_port_names_its_holder_and_newport()
    {
        RunShop();
        _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));
        WorktreeCopy("http://localhost:7811");   // the copy still has the main checkout's ports
        string tree = _temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart");

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", tree));
        Assert.Contains(
            "Port 7811 is taken by shop (pid 41, dev). In a worktree, give this copy its own ports: 'orihosts newport' " +
            "proposes free ones; put them in the copy's launchSettings.json or pick another profile with --launch-profile.",
            _screen.ToString());

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", tree, "--json"));
        JsonElement result = OnlyResult(Document());
        Assert.Equal("refused", result.GetProperty("outcome").GetString());
        JsonElement port = result.GetProperty("port");
        Assert.Equal(7811, port.GetProperty("port").GetInt32());
        Assert.Equal(41, port.GetProperty("holderPid").GetInt32());
        Assert.Equal("shop", port.GetProperty("holderName").GetString());
        Assert.Equal("dev", port.GetProperty("holderKind").GetString());
        Assert.Contains("'orihosts newport'", result.GetProperty("hint").GetString());
    }

    /// <summary>The captured log of shop, written the way the supervisor writes it: each line with its time.</summary>
    private string ShopLog(params string[] lines)
    {
        string log = Path.Combine(_paths.LogDir, RunStateStore.IdFor("shop") + ".log");
        Directory.CreateDirectory(_paths.LogDir);
        File.WriteAllLines(log, lines);
        return log;
    }

    private static string Stamped(DateTimeOffset at, string text) => LogLine.Stamp(at) + text;

    private string[] OutputLines() => _output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task Logs_show_lines_without_their_times_and_name_the_file_on_the_error_stream()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string log = ShopLog(Stamped(now, "orihosts: start shop"), Stamped(now, "info: Shop.Web started"), "an old line");

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop"));

        Assert.Equal(["orihosts: start shop", "info: Shop.Web started", "an old line"], OutputLines());
        Assert.Contains(log, _screen.ToString());

        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--timestamps", "--tail", "2"));
        string time = now.ToLocalTime().ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([$"{time} info: Shop.Web started", $"{time} an old line"], OutputLines());   // the old line takes the time before it
    }

    [Fact]
    public async Task Logs_as_json_holds_the_path_and_no_path_line()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string log = ShopLog(
            Stamped(now.AddMinutes(-10), "info: an hour of work"),
            Stamped(now.AddSeconds(-2), "orihosts: start shop"),
            Stamped(now.AddSeconds(-1), "info: Shop.Web started with --api-key made-up-key-123"));

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--since", "5m", "--json"));

        JsonElement document = Document();
        Assert.Equal(log, document.GetProperty("path").GetString());
        Assert.Equal("output", document.GetProperty("source").GetString());
        string[] lines = [.. document.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!)];
        Assert.Equal(2, lines.Length);
        Assert.Equal("orihosts: start shop", lines[0]);
        Assert.DoesNotContain("made-up-key-123", lines[1]);
        Assert.False(document.GetProperty("truncated").GetBoolean());
        Assert.True(document.GetProperty("timed").GetBoolean());
        Assert.Equal(
            now.AddSeconds(-2).ToUnixTimeMilliseconds(),
            document.GetProperty("from").GetDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.False(document.TryGetProperty("matched", out _));
        Assert.Contains(log, _screen.ToString());
    }

    [Fact]
    public async Task Until_match_ends_with_zero_and_for_ends_with_four_only_when_a_match_was_awaited()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string log = ShopLog(
            Stamped(now.AddSeconds(-5), "orihosts: start shop"),
            Stamped(now.AddSeconds(-4), "Now listening on: http://localhost:7811"));

        // From --since on, a line that is there already is a match.
        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--since", "start", "--until-match", "Now listening", "--json"));
        Assert.True(Document().GetProperty("matched").GetBoolean());

        // Without --since, only what comes after the end counts. The command offers no sign that it has read the end
        // and follows: the line is written again until it ends, so a line written before then (shown, but no match)
        // does not leave it waiting out its time on a loaded machine.
        _output.GetStringBuilder().Clear();
        Task<int> waiting = RunAsync("logs", "shop", "--until-match", "Application started", "--for", "20");
        while (!waiting.IsCompleted) {
            await File.AppendAllTextAsync(log, Stamped(DateTimeOffset.UtcNow, "info: Application started.") + Environment.NewLine);
            for (int i = 0; i < 6 && !waiting.IsCompleted; i++) {
                await Task.Delay(50);
            }
        }

        Assert.Equal(ExitCodes.Ok, await waiting);
        Assert.Equal("info: Application started.", OutputLines()[^1]);

        Assert.Equal(ExitCodes.StillStarting, await RunAsync("logs", "shop", "--until-match", "Now listening", "--for", "1"));
        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--for", "1"));
    }

    [Fact]
    public async Task A_follow_ends_with_one_when_the_host_ends_before_a_match()
    {
        ShopLog(Stamped(DateTimeOffset.UtcNow, "orihosts: start shop"));
        var states = new RunStateStore(_paths.StateDir);
        var state = new RunState {
            Id = RunStateStore.IdFor("shop"),
            Name = "shop",
            WorkingDirectory = _temp.PathTo("code"),
            Log = Path.Combine(_paths.LogDir, "shop.log"),
            ErrorLog = Path.Combine(_paths.LogDir, "shop.err.log"),
            SupervisorPid = 77,
        };
        states.Save(state);
        _killer.Running.Add(77);

        // Safe whenever the command gets to its follow: a run seen to end while it follows and one that had ended when
        // it began both end it with 1 and the same words; only how soon differs.
        Task<int> following = RunAsync("logs", "shop", "--until-match", "never shown", "--for", "30");
        await Task.Delay(300);
        states.Save(state with { Exited = true, ExitCode = 1 });

        Assert.Equal(ExitCodes.Failed, await following);
        Assert.Contains("shop ended before a line matched", _screen.ToString());
    }

    /// <summary>A record of shop's run, which ended.</summary>
    private void ShopRunEnded() => new RunStateStore(_paths.StateDir).Save(new RunState {
        Id = RunStateStore.IdFor("shop"),
        Name = "shop",
        WorkingDirectory = _temp.PathTo("code"),
        Log = Path.Combine(_paths.LogDir, "shop.log"),
        ErrorLog = Path.Combine(_paths.LogDir, "shop.err.log"),
        SupervisorPid = 77,
        Exited = true,
        ExitCode = 1,
    });

    [Fact]
    public async Task Until_match_on_a_run_that_has_ended_ends_at_once_with_one()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ShopLog(Stamped(now.AddSeconds(-5), "orihosts: start shop"), Stamped(now.AddSeconds(-4), "error: the build failed"));
        ShopRunEnded();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        // No --for: the limit would be start.timeoutSec, minutes.
        Assert.Equal(ExitCodes.Failed, await RunAsync("logs", "shop", "--until-match", "Now listening"));

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        Assert.Contains("shop ended before a line matched", _screen.ToString());

        // The lines from the --since point are tried first.
        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--since", "start", "--until-match", "build failed"));
    }

    [Fact]
    public async Task Until_match_on_an_app_s_own_log_waits_its_time_whatever_the_run_did()
    {
        AppLog("info: no listening yet");
        ShopRunEnded();

        Assert.Equal(ExitCodes.StillStarting, await RunAsync("logs", "shop", "--app", "--until-match", "Now listening", "--for", "1"));
    }

    /// <summary>shop's own log, in its App_Data/logs folder: lines as the app writes them.</summary>
    private string AppLog(params string[] lines)
    {
        string log = _temp.Write(Path.Combine("code", "shop", "App_Data", "logs", "shop-20261205.log"), "");
        File.WriteAllLines(log, lines);
        return log;
    }

    [Fact]
    public async Task An_app_s_own_log_is_shown_with_the_times_it_wrote()
    {
        string[] lines = ["2026-12-05T10:00:00.000Z info: Shop.Web started", "2026-12-05T10:00:01.250Z warn: slow request"];
        AppLog(lines);

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--app"));
        Assert.Equal(lines, OutputLines());

        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--app", "--since", "5m", "--json"));
        JsonElement document = Document();
        Assert.Equal("app", document.GetProperty("source").GetString());
        Assert.Equal(lines, document.GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
        Assert.False(document.GetProperty("timed").GetBoolean());
    }

    [Theory]
    [InlineData("logs", "shop", "--for", "4294968")]
    [InlineData("logs", "shop", "--for", "-5")]
    [InlineData("logs", "shop", "--tail", "-1")]
    [InlineData("logs", "shop", "--tail", "4294968000")]
    [InlineData("start", "shop", "--timeout", "-1", "--json")]
    [InlineData("restart", "shop", "--timeout", "86401", "--json")]
    [InlineData("up", "shop", "--timeout", "2147483647", "--json")]
    [InlineData("wait", "shop", "--timeout", "-30", "--json")]
    public async Task A_number_out_of_range_is_a_usage_error_before_anything_runs(params string[] args)
    {
        ShopLog(Stamped(DateTimeOffset.UtcNow, "info: Shop.Web started"));

        Assert.Equal(ExitCodes.Usage, await RunAsync(args));

        // Said by the parser, on the real error stream: what it says is read from the parse.
        Assert.Empty(_output.ToString());
        using var context = new CliContext(() => throw new InvalidOperationException("Not run."), _consoles.Console(), _output);
        Assert.Contains(CliApp.Build(context).Parse(args).Errors, e => e.Message.Contains(args[2], StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_command_that_ends_with_130_of_its_own_is_not_taken_for_one_still_at_work()
    {
        using var context = new CliContext(() => throw new InvalidOperationException("Not run."), _consoles.Console(), _output);
        bool during = false;

        // A tool's exit code passed on, the one Ctrl+C gives.
        int code = await context.RunAsync(() => {
            during = context.StillRunning;
            return Task.FromResult(130);
        });

        Assert.Equal(130, code);
        Assert.True(during);
        Assert.False(context.StillRunning);
    }

    [Fact]
    public async Task Since_on_a_log_without_times_warns()
    {
        ShopLog("info: written by an older orihosts", "info: no times here");

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--since", "5m", "--json"));

        JsonElement document = Document();
        Assert.False(document.GetProperty("timed").GetBoolean());
        Assert.Equal(2, document.GetProperty("lines").GetArrayLength());
        Assert.Contains("warning:", _screen.ToString());
        Assert.Contains("has no times", _screen.ToString());
    }

    [Fact]
    public async Task A_bad_pattern_is_a_usage_error()
    {
        ShopLog(Stamped(DateTimeOffset.UtcNow, "info: Shop.Web started"));

        Assert.Equal(ExitCodes.Usage, await RunAsync("logs", "shop", "--until-match", "(unclosed"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("logs", "shop", "--since", "soon"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("logs", "shop", "--follow", "--json"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("logs", "shop", "--for", "0"));
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task A_failed_start_with_a_stamped_log_still_lists_the_build_errors()
    {
        string log = Path.Combine(_paths.LogDir, RunStateStore.IdFor("shop") + ".log");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string[] lines = [
            Stamped(now, "orihosts: start shop"),
            Stamped(now, @"D:\x\shop\Program.cs(3,14): error CS1002: ; expected [D:\x\shop\Shop.Web.csproj]"),
            Stamped(now, "The build failed. Fix the build errors and run again."),
        ];
        _spawner.OnSpawn = () => File.WriteAllLines(log, lines);

        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "shop", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("build-failed", result.GetProperty("outcome").GetString());
        JsonElement error = Assert.Single(result.GetProperty("errors").EnumerateArray());
        Assert.Equal(@"D:\x\shop\Program.cs", error.GetProperty("file").GetString());
        Assert.Equal(3, error.GetProperty("line").GetInt32());
        Assert.Equal(
            ["orihosts: start shop", lines[1][(LogLine.Stamp(now).Length)..], "The build failed. Fix the build errors and run again."],
            result.GetProperty("logTail").EnumerateArray().Select(l => l.GetString()));

        // In text mode the same lines are printed, without their times too.
        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Failed, await RunAsync("start", "shop"));
        Assert.Equal("The build failed. Fix the build errors and run again.", OutputLines()[^1]);
    }

    /// <summary>
    /// shop started by orihosts and not up yet: its supervisor (90), the dotnet watch under it (91) and its record,
    /// which says what watch last said. Returns the record.
    /// </summary>
    private RunState StartedShop(string phase)
    {
        _processes.Add(90, _temp.PathTo("tools", "orihosts.exe"));
        string project = _temp.PathTo("code", "shop", "Shop.Web.csproj");
        _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet watch --non-interactive run --project {project}", parent: 90);
        _killer.Running.UnionWith([90, 91]);
        var state = new RunState {
            Id = RunStateStore.IdFor("shop"),
            Name = "shop",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Profile = "profile1",
            Watch = true,
            Log = Path.Combine(_paths.LogDir, "shop.log"),
            ErrorLog = Path.Combine(_paths.LogDir, "shop.err.log"),
            SupervisorPid = 90,
            ChildPid = 91,
            Pipe = Supervisor.PipeNameFor(RunStateStore.IdFor("shop"), 90) + "-" + Guid.NewGuid().ToString("N"),
            Phase = phase,
            PhaseAt = DateTimeOffset.Now,
        };
        new RunStateStore(_paths.StateDir).Save(state);
        return state;
    }

    [Fact]
    public async Task Wait_for_something_not_running_fails_at_once()
    {
        Assert.Equal(ExitCodes.Failed, await RunAsync("wait", "shop", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("wait", result.GetProperty("action").GetString());
        Assert.Equal("not-running", result.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Wait_as_json_says_ready()
    {
        RunShop();
        _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));
        _probe = new FakeHealthProbe();

        Assert.Equal(ExitCodes.Ok, await RunAsync("wait", "shop", "--json", "--healthy"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("shop", result.GetProperty("name").GetString());
        Assert.Equal("wait", result.GetProperty("action").GetString());
        Assert.Equal("ready", result.GetProperty("outcome").GetString());
        Assert.Equal(41, result.GetProperty("pid").GetInt32());
        Assert.Equal(200, result.GetProperty("healthCode").GetInt32());
        Assert.Equal("up", result.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Wait_for_a_watch_build_that_failed_ends_at_once_with_its_errors()
    {
        RunState state = StartedShop(WatchPhase.BuildFailed);
        Directory.CreateDirectory(_paths.LogDir);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string[] lines = [
            Stamped(now, "orihosts: start shop"),
            Stamped(now, @"D:\x\shop\Program.cs(1,9): error CS0103: an error fixed since [D:\x\shop\Shop.Web.csproj]"),
            Stamped(now, "orihosts: rebuild"),
            Stamped(now, @"D:\x\shop\Program.cs(3,14): error CS1002: ; expected [D:\x\shop\Shop.Web.csproj]"),
            Stamped(now, "dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit."),
        ];
        File.WriteAllLines(state.Log, lines);

        Assert.Equal(ExitCodes.Failed, await RunAsync("wait", "shop", "--json", "--timeout", "120"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal("build-failed", result.GetProperty("outcome").GetString());
        Assert.Equal(91, result.GetProperty("pid").GetInt32());
        Assert.Equal("build failed", result.GetProperty("status").GetString());
        JsonElement error = Assert.Single(result.GetProperty("errors").EnumerateArray());   // only since the last rebuild
        Assert.Equal(3, error.GetProperty("line").GetInt32());
        Assert.Contains("dotnet watch waits for a fix", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Restart_takes_a_timeout()
    {
        RunShop();
        _spawner.OnSpawn = () => _killer.Running.Add(_spawner.Pid);   // the supervisor runs; no app comes

        Assert.Equal(ExitCodes.StillStarting, await RunAsync("restart", "shop", "--timeout", "0", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal(("restart", "timed-out"), (result.GetProperty("action").GetString(), result.GetProperty("outcome").GetString()));
        Assert.Contains("after 0 s", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Tidy_counts_a_record_whose_supervisor_s_pid_another_process_took_as_gone()
    {
        // The record's supervisor was 77; a process started an hour after it has that pid now.
        DateTime then = DateTime.Now.AddHours(-2);
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = RunStateStore.IdFor("shop"),
            Name = "shop",
            WorkingDirectory = _temp.PathTo("code"),
            Log = Path.Combine(_paths.LogDir, "shop.log"),
            ErrorLog = Path.Combine(_paths.LogDir, "shop.err.log"),
            SupervisorPid = 77,
            Started = then,
        });
        _processes.Add(77, @"C:\Windows\notepad.exe", "notepad.exe", started: then.AddHours(1));
        _killer.Running.Add(77);

        Assert.Equal(ExitCodes.Ok, await RunAsync("tidy", "--dry-run"));

        Assert.Contains("Would remove 1 record of hosts that are no longer running.", _screen.ToString());
    }

    [Fact]
    public async Task A_restart_whose_stop_failed_reports_still_running_as_stop_does()
    {
        RunShop();
        _killer.Unkillable.Add(41);

        Assert.Equal(ExitCodes.Failed, await RunAsync("restart", "shop", "--json"));

        JsonElement result = OnlyResult(Document());
        Assert.Equal(("restart", "still-running"), (result.GetProperty("action").GetString(), result.GetProperty("outcome").GetString()));
        Assert.Equal(41, result.GetProperty("pid").GetInt32());
        Assert.False(Document().TryGetProperty("error", out _));
        Assert.DoesNotContain("Starting shop", _screen.ToString());   // not started again

        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Failed, await RunAsync("stop", "shop", "--json"));
        Assert.Equal("still-running", OnlyResult(Document()).GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("Shop.Web")]        // the name it was started under
    [InlineData("shop/Shop.Web")]   // the catalog's name for its project
    [InlineData("Shop.W")]          // the start of a name, as stop takes it
    public async Task Wait_for_a_run_on_its_way_finds_it_by_any_name_stop_would_take(string name)
    {
        // Its supervisor runs and has written its record; its dotnet run and app come a moment later.
        RunState state = StartedByPathAndNamedOtherwiseSince(app: false);
        _processes.Processes.Remove(91);
        _killer.Running.Remove(91);
        _probe = new FakeHealthProbe();
        Task arriving = Task.Run(async () => {
            await Task.Delay(1000);
            _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet run --project {state.Project}", parent: 90);
            _processes.Add(92, _shopApp, "Shop.Web.exe", parent: 91);
            _ports.Open.Add(new Listener(92, 7811, "127.0.0.1"));
            _killer.Running.UnionWith([91, 92]);
        });

        Assert.Equal(ExitCodes.Ok, await RunAsync("wait", name, "--json"));
        await arriving;

        JsonElement result = OnlyResult(Document());
        Assert.Equal(("Shop.Web", "ready"), (result.GetProperty("name").GetString(), result.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Healthy_with_no_wait_is_a_usage_error()
    {
        Assert.Equal(ExitCodes.Usage, await RunAsync("start", "shop", "--healthy", "--no-wait"));
        Assert.Equal(ExitCodes.Usage, await RunAsync("up", "shop", "--healthy", "--no-wait"));
        Assert.Contains("--healthy", _screen.ToString());
        Assert.False(Directory.Exists(_paths.LogDir));
    }

    [Fact]
    public async Task A_host_still_building_is_listed_as_pending_with_its_status()
    {
        StartedShop(WatchPhase.BuildFailed);

        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "--json"));

        using JsonDocument document = JsonDocument.Parse(_output.ToString());
        JsonElement host = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(("shop", 91), (host.GetProperty("name").GetString(), host.GetProperty("pid").GetInt32()));
        Assert.True(host.GetProperty("pending").GetBoolean());
        Assert.Equal("build failed", host.GetProperty("status").GetString());
        Assert.Equal("build-failed", host.GetProperty("watch").GetString());
        Assert.Equal("dotnet watch", host.GetProperty("launcher").GetString());
        Assert.False(host.TryGetProperty("health", out _));     // never asked: there is no app

        // A running host is no pending one, and says nothing of watch when it runs without.
        _output.GetStringBuilder().Clear();
        _processes.Processes.Clear();
        RunShop();
        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "--json", "--no-health"));
        string json = _output.ToString();
        Assert.DoesNotContain("\"pending\"", json);
        Assert.DoesNotContain("\"watch\"", json);
    }

    [Fact]
    public async Task Stop_of_a_pending_host_goes_through_its_supervisor()
    {
        RunState state = StartedShop(WatchPhase.Building);

        // The supervisor's side of the pipe: it takes the stop request, ends its dotnet watch, then itself.
        using var pipe = new NamedPipeServerStream(
            state.Pipe!,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Task supervisor = Task.Run(async () => {
            await pipe.WaitForConnectionAsync();
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            string? request = await reader.ReadLineAsync();
            _killer.Running.ExceptWith([90, 91]);   // gone before the reply, so nothing reads the set meanwhile
            await writer.WriteLineAsync(request == Supervisor.StopRequest ? "stopping" : "unknown");
        });

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop"));
        await supervisor;

        Assert.Empty(_killer.Killed);                                  // asked, not killed
        Assert.Contains("Stopped shop (pid 91)", _screen.ToString());
    }

    /// <summary>
    /// Shop.Web started by path before the catalog knew it, so its run, record and log go by Shop.Web; since then a
    /// second project in its repository has the catalog call it shop/Shop.Web. Its supervisor (90), the dotnet run under
    /// it (91) and, with <paramref name="app"/>, its app (92) on its port. Returns the record.
    /// </summary>
    private RunState StartedByPathAndNamedOtherwiseSince(bool app = true)
    {
        _temp.WriteProject(Path.Combine("code", "shop", "Shop.Api"), "Shop.Api", "http://localhost:7821");
        string project = _temp.PathTo("code", "shop", "Shop.Web.csproj");
        _processes.Add(90, _temp.PathTo("tools", "orihosts.exe"));
        _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet run --project {project}", parent: 90);
        _killer.Running.UnionWith([90, 91]);
        if (app) {
            _processes.Add(92, _shopApp, "Shop.Web.exe", parent: 91);
            _ports.Open.Add(new Listener(92, 7811, "127.0.0.1"));
            _killer.Running.Add(92);
        }

        string id = RunStateStore.IdFor("Shop.Web");
        var state = new RunState {
            Id = id,
            Name = "Shop.Web",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Profile = "profile1",
            Log = Path.Combine(_paths.LogDir, id + ".log"),
            ErrorLog = Path.Combine(_paths.LogDir, id + ".err.log"),
            SupervisorPid = 90,
            ChildPid = 91,
            Pipe = Supervisor.PipeNameFor(id, 90) + "-" + Guid.NewGuid().ToString("N"),
        };
        new RunStateStore(_paths.StateDir).Save(state);
        Directory.CreateDirectory(_paths.LogDir);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        File.WriteAllLines(state.Log, [Stamped(now, "orihosts: start Shop.Web"), Stamped(now, "info: Shop.Web started")]);
        return state;
    }

    /// <summary>The supervisor's side of the pipe: it takes the stop request and ends with what it started.</summary>
    private Task SupervisorTakesTheStop(RunState state, NamedPipeServerStream pipe) => Task.Run(async () => {
        await pipe.WaitForConnectionAsync();
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        string? request = await reader.ReadLineAsync();

        // Gone before the reply, so nothing reads the process table meanwhile.
        foreach (int pid in new[] { state.SupervisorPid, state.ChildPid, 92 }) {
            _killer.Running.Remove(pid);
            _processes.Processes.Remove(pid);
            _ports.Open.RemoveAll(l => l.Pid == pid);
        }

        await writer.WriteLineAsync(request == Supervisor.StopRequest ? "stopping" : "unknown");
    });

    private static NamedPipeServerStream SupervisorPipe(RunState state) => new(
        state.Pipe!,
        PipeDirection.InOut,
        1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    [Fact]
    public async Task Logs_of_a_host_the_catalog_names_otherwise_since_it_started_are_its_run_s_by_either_name()
    {
        RunState state = StartedByPathAndNamedOtherwiseSince();

        foreach (string name in new[] { "Shop.Web", "shop/Shop.Web" }) {
            _output.GetStringBuilder().Clear();
            Assert.Equal(ExitCodes.Ok, await RunAsync("logs", name));
            Assert.Equal(["orihosts: start Shop.Web", "info: Shop.Web started"], OutputLines());

            _output.GetStringBuilder().Clear();
            Assert.Equal(ExitCodes.Ok, await RunAsync("logs", name, "--since", "start", "--json"));
            JsonElement document = Document();
            Assert.Equal(state.Log, document.GetProperty("path").GetString());
            Assert.Equal(2, document.GetProperty("lines").GetArrayLength());

            _screen.GetStringBuilder().Clear();
            Assert.Equal(ExitCodes.Ok, await RunAsync("info", name));
            Assert.Contains($"Log            {state.Log}", _screen.ToString());
        }

        // Listed by the name it was started under, which its record and logs keep.
        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "--json", "--no-health"));
        using JsonDocument list = JsonDocument.Parse(_output.ToString());
        Assert.Equal("Shop.Web", Assert.Single(list.RootElement.EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Logs_by_the_name_a_run_was_started_under_are_its_own_after_it_ended()
    {
        RunState state = StartedByPathAndNamedOtherwiseSince();
        _processes.Processes.Clear();
        _killer.Running.Clear();
        new RunStateStore(_paths.StateDir).Save(state with { Exited = true, ExitCode = 1 });

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "Shop.Web", "--json"));

        Assert.Equal(state.Log, Document().GetProperty("path").GetString());
    }

    [Fact]
    public async Task Stop_of_a_host_the_catalog_names_otherwise_since_it_started_goes_through_its_supervisor()
    {
        RunState state = StartedByPathAndNamedOtherwiseSince();
        using NamedPipeServerStream pipe = SupervisorPipe(state);
        Task supervisor = SupervisorTakesTheStop(state, pipe);

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop/Shop.Web"));
        await supervisor;

        Assert.Empty(_killer.Killed);                                  // asked, not killed
        Assert.Contains("Stopped Shop.Web (pid 92", _screen.ToString());
    }

    [Fact]
    public async Task Restart_of_a_host_the_catalog_names_otherwise_since_it_started_keeps_its_name_and_logs()
    {
        RunState state = StartedByPathAndNamedOtherwiseSince();
        using NamedPipeServerStream pipe = SupervisorPipe(state);
        Task supervisor = SupervisorTakesTheStop(state, pipe);
        _spawner.Pid = 95;
        _spawner.OnSpawn = () => _killer.Running.Add(95);   // the new supervisor runs; no app comes

        Assert.Equal(ExitCodes.StillStarting, await RunAsync("restart", "shop/Shop.Web", "--timeout", "0", "--json"));
        await supervisor;

        JsonElement result = OnlyResult(Document());
        Assert.Equal(("Shop.Web", "restart"), (result.GetProperty("name").GetString(), result.GetProperty("action").GetString()));
        Assert.Equal(state.Log, result.GetProperty("log").GetString());
        Assert.Empty(_killer.Killed);
    }

    [Fact]
    public async Task A_start_by_the_catalog_s_name_is_refused_while_the_run_started_by_path_still_builds()
    {
        StartedByPathAndNamedOtherwiseSince(app: false);

        Assert.Equal(ExitCodes.Refused, await RunAsync("start", "shop/Shop.Web", "--dry-run"));

        Assert.Contains("shop/Shop.Web is already started by orihosts as Shop.Web", _screen.ToString());
        Assert.DoesNotContain("Would start", _screen.ToString());
    }

    [Fact]
    public async Task A_host_started_by_the_catalog_s_name_keeps_it_and_its_logs_when_its_root_is_taken_away()
    {
        // Started as shop, the catalog's name then; the root is gone since, so the catalog no longer has the project.
        string project = _temp.PathTo("code", "shop", "Shop.Web.csproj");
        _processes.Add(90, _temp.PathTo("tools", "orihosts.exe"));
        _processes.Add(91, @"C:\dotnet\dotnet.exe", $"dotnet run --project {project}", parent: 90);
        _processes.Add(92, _shopApp, "Shop.Web.exe", parent: 91);
        _killer.Running.UnionWith([90, 91, 92]);
        string log = ShopLog(Stamped(DateTimeOffset.UtcNow, "orihosts: start shop"));
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = RunStateStore.IdFor("shop"),
            Name = "shop",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Log = log,
            ErrorLog = Path.Combine(_paths.LogDir, "shop.err.log"),
            SupervisorPid = 90,
            ChildPid = 91,
        });
        UserConfigLoader.Save(new UserConfig(), _paths.UserConfigFile);

        Assert.Equal(ExitCodes.Ok, await RunAsync("logs", "shop", "--json"));
        Assert.Equal(log, Document().GetProperty("path").GetString());

        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "--json", "--no-health"));
        using JsonDocument list = JsonDocument.Parse(_output.ToString());
        Assert.Equal("shop", Assert.Single(list.RootElement.EnumerateArray()).GetProperty("name").GetString());
    }

    public void Dispose()
    {
        _screen.Dispose();
        _output.Dispose();
        _temp.Dispose();
    }
}
