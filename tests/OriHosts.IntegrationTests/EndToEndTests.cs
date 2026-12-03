using System.Diagnostics;
using OriHosts.Core.Tests;

namespace OriHosts.IntegrationTests;

/// <summary>
/// The built tool run for real against the sample apps: it starts processes, so these tests are slower and
/// Windows-only for now. Everything the tool writes goes to a temporary home.
/// </summary>
[Trait("Category", "EndToEnd")]
public sealed class EndToEndTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _repo;
    private readonly string _tool;

    public EndToEndTests()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "OriHosts.slnx"))) {
            folder = folder.Parent;
        }

        _repo = folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
        string release = $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}";
        string configuration = AppContext.BaseDirectory.Contains(release, StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        _tool = Path.Combine(
            _repo,
            "src",
            "OriHosts",
            "bin",
            configuration,
            "net10.0",
            OperatingSystem.IsWindows() ? "orihosts.exe" : "orihosts");
    }

    private (int ExitCode, string Output) Tool(params string[] args)
    {
        var start = new ProcessStartInfo(_tool) {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment[AppPaths.HomeVariable] = _temp.PathTo("home");
        foreach (string arg in args) {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(3))) {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"orihosts {string.Join(' ', args)} did not finish.");
        }

        return (process.ExitCode, output.Result + error.Result);
    }

    [Fact]
    public void A_worker_starts_is_listed_and_stops_gracefully()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        string project = Path.Combine(_repo, "samples", "Sample.Worker");
        try {
            (int ExitCode, string Output) started = Tool("start", project, "--no-build", "--timeout", "90");
            Assert.True(started.ExitCode == 0, started.Output);
            Assert.Contains("Sample.Worker is running", started.Output);

            (int ExitCode, string Output) listed = Tool("list", "Sample.Worker", "--json");
            Assert.Contains("\"name\": \"Sample.Worker\"", listed.Output);
            Assert.Contains("\"launcher\": \"dotnet run\"", listed.Output);

            (int ExitCode, string Output) again = Tool("start", project, "--no-build");
            Assert.Contains("already running", again.Output);

            (int ExitCode, string Output) stopped = Tool("stop", "Sample.Worker");
            Assert.True(stopped.ExitCode == 0, stopped.Output);
            Assert.Contains("Stopped Sample.Worker", stopped.Output);

            // Asked to finish, not killed: the app got to write its last line.
            (int ExitCode, string Output) log = Tool("logs", "Sample.Worker", "--tail", "20");
            Assert.Contains("Sample.Worker is stopping gracefully.", log.Output);
            Assert.DoesNotContain("Sample.Worker", Tool("list", "--no-health", "--json").Output);
            Assert.Empty(Directory.GetFiles(_temp.PathTo("home", "state")));
        }
        finally {
            Tool("stop", "Sample.Worker", "--now");
        }
    }

    [Fact]
    public void A_project_that_cannot_start_fails_with_its_output()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        _temp.Write(
            Path.Combine("broken", "Properties", "launchSettings.json"),
            """{ "profiles": { "run": { "commandName": "Project" } } }""");
        string project = _temp.Write(Path.Combine("broken", "Broken.csproj"), "<Project>this is not a project</Project>");

        (int ExitCode, string Output) started = Tool("start", project, "--timeout", "90");

        Assert.Equal(1, started.ExitCode);
        Assert.Contains("stopped after", started.Output);
        Assert.Contains("without starting", started.Output);
    }

    public void Dispose() => _temp.Dispose();
}
