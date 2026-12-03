using OriHosts.Cli;
using OriHosts.Config;
using OriHosts.Core.Tests;
using OriHosts.Platform;
using Spectre.Console;

namespace OriHosts.IntegrationTests;

/// <summary>The command line run in-process against a made-up machine: no real process is looked at or touched.</summary>
public sealed class CliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeProcessInspector _processes = new();
    private readonly FakePortInspector _ports = new();
    private readonly FakeProcessKiller _killer = new();
    private readonly StringWriter _screen = new();
    private readonly StringWriter _output = new();
    private readonly AppPaths _paths;
    private readonly string _shopApp;

    public CliTests()
    {
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7811");
        _shopApp = _temp.PathTo("code", "shop", "bin", "Debug", "net10.0", "Shop.Web.exe");

        // A .NET app is an executable with its runtimeconfig beside it.
        _temp.Write(Path.Combine("code", "shop", "bin", "Debug", "net10.0", "Shop.Web.runtimeconfig.json"), "{}");
        _temp.Write(Path.Combine("prod", "Shop.Web.runtimeconfig.json"), "{}");

        var config = new UserConfig { Roots = [_temp.PathTo("code")] };
        config.Protected.Add(new ProtectedHostConfig { Name = "shop-prod", Path = _temp.PathTo("prod"), Note = "Hands off." });
        UserConfigLoader.Save(config, _paths.UserConfigFile);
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
            () => new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer),
            console,
            _output);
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
    public async Task List_as_json_is_redacted_and_accepts_the_old_spellings()
    {
        RunShop(commandLine: "Shop.Web.exe --api-key made-up-key-123");

        Assert.Equal(ExitCodes.Ok, await RunAsync("list", "-All", "-NoHealth", "--json"));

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

    [Fact]
    public async Task Stop_ends_the_host_and_dry_run_does_not()
    {
        RunShop();

        Assert.Equal(ExitCodes.Ok, await RunAsync("stop", "shop", "-WhatIf"));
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
    public async Task Migrate_writes_the_config_once()
    {
        string old = _temp.Write("hosts.json", """{ "roots": [ "C:\\Code" ], "healthTimeoutMs": 900 }""");
        File.Delete(_paths.UserConfigFile);

        Assert.Equal(ExitCodes.Ok, await RunAsync("migrate", "--from", old, "--dry-run"));
        Assert.False(File.Exists(_paths.UserConfigFile));

        Assert.Equal(ExitCodes.Ok, await RunAsync("migrate", "--from", old));
        Assert.Equal(900, UserConfigLoader.Load(_paths.UserConfigFile).Health.TimeoutMs);

        Assert.Equal(ExitCodes.Refused, await RunAsync("migrate", "--from", old));
    }

    [Fact]
    public async Task A_broken_config_is_a_clear_error_not_a_stack_trace()
    {
        File.WriteAllText(_paths.UserConfigFile, """{ "rots": [] }""");

        Assert.Equal(ExitCodes.Usage, await RunAsync("list"));
        Assert.Contains("error:", _screen.ToString());
        Assert.Contains("rots", _screen.ToString());
    }

    [Theory]
    [InlineData(new[] { "list", "-All", "-NoHealth" }, new[] { "list", "--all", "--no-health" })]
    [InlineData(
        new[] { "start", "shop", "-LaunchProfile", "https", "-WhatIf" },
        new[] { "start", "shop", "--launch-profile", "https", "--dry-run" })]
    [InlineData(new[] { "logs", "shop", "-Tail:20", "-f" }, new[] { "logs", "shop", "--tail", "20", "-f" })]
    [InlineData(new[] { "start", "shop", "-TimeoutSec", "30" }, new[] { "start", "shop", "--timeout", "30" })]
    [InlineData(new[] { "port", "-1", "--", "-Force" }, new[] { "port", "-1", "--", "-Force" })]
    public void Old_spellings_become_new_ones(string[] typed, string[] expected) =>
        Assert.Equal(expected, LegacyArgs.Normalize(typed));

    public void Dispose()
    {
        _screen.Dispose();
        _output.Dispose();
        _temp.Dispose();
    }
}
