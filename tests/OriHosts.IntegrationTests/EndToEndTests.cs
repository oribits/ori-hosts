using System.Diagnostics;
using System.Text.Json;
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
        (int exitCode, string output, string error) = ToolApart(args);
        return (exitCode, output + error);
    }

    /// <summary>Runs the tool and keeps what it wrote to its standard output apart from its error stream.</summary>
    private (int ExitCode, string Output, string Error) ToolApart(params string[] args)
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

        return (process.ExitCode, output.Result, error.Result);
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
            // The standard output is the log lines alone, without their times; the file is named on the error stream.
            (int ExitCode, string Output, string Error) log = ToolApart("logs", "Sample.Worker", "--tail", "20");
            Assert.Contains("Sample.Worker is stopping gracefully.", log.Output);
            Assert.Contains("sample.worker.log", log.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".log", log.Output.Split('\n')[0]);
            Assert.DoesNotMatch(@"(?m)^\d{4}-\d\d-\d\dT", log.Output);

            // The supervisor marked where the run began and put a time before every line.
            (int ExitCode, string Output, string Error) since = ToolApart("logs", "Sample.Worker", "--since", "start", "--timestamps");
            Assert.True(since.ExitCode == 0, since.Error);
            Assert.Contains("orihosts: start Sample.Worker", since.Output);
            Assert.Contains("Sample.Worker is stopping gracefully.", since.Output);
            Assert.All(
                since.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                line => Assert.Matches(@"^\d\d:\d\d:\d\d\.\d{3} ", line));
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

    [Fact]
    public void A_project_that_cannot_start_reports_one_json_document()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        _temp.Write(
            Path.Combine("broken", "Properties", "launchSettings.json"),
            """{ "profiles": { "run": { "commandName": "Project" } } }""");
        string project = _temp.Write(Path.Combine("broken", "Broken.csproj"), "<Project>this is not a project</Project>");

        (int ExitCode, string Output, string Error) started = ToolApart("start", project, "--timeout", "90", "--json");

        // The standard output is the document alone; what a person would read went to the error stream.
        Assert.Equal(1, started.ExitCode);
        using JsonDocument document = JsonDocument.Parse(started.Output);
        Assert.Equal(1, document.RootElement.GetProperty("exitCode").GetInt32());
        JsonElement result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.True(result.GetProperty("outcome").GetString() is "build-failed" or "failed", started.Output);
        Assert.NotEmpty(result.GetProperty("logTail").EnumerateArray());
        Assert.Contains("without starting", started.Error);
    }

    public void Dispose() => _temp.Dispose();
}
