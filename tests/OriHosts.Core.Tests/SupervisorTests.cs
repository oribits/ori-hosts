using OriHosts.Launch;
using OriHosts.State;

namespace OriHosts.Core.Tests;

/// <summary>A supervisor keeps its host whatever happens to the files it writes.</summary>
public sealed class SupervisorTests : IDisposable
{
    private readonly TempFolder _temp = new();

    [Fact]
    public async Task A_record_that_cannot_be_written_costs_that_update_not_the_host()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        // A made-up host under "watch": it says a file changed, then two seconds later that the change applied.
        string states = _temp.CreateFolder("state");
        string record = _temp.Write(Path.Combine("state", "shop.json"), "{}");
        string log = _temp.PathTo("logs", "shop.log");
        var plan = new LaunchPlan {
            Id = "shop",
            Name = "shop",
            File = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = [
                "/c",
                "echo dotnet watch : File updated: Program.cs& ping -n 3 127.0.0.1 >nul& " +
                "echo dotnet watch : No managed code changes to apply.& ping -n 2 127.0.0.1 >nul",
            ],
            WorkingDirectory = _temp.Root,
            Log = log,
            ErrorLog = _temp.PathTo("logs", "shop.err.log"),
            StateDirectory = states,
            Watch = true,
            GraceSeconds = 0,
        };

        // A reader holds the record (an indexer, a virus scanner) past every try of the first writes and of the change.
        Task<int> run;
        using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            run = Task.Run(() => new Supervisor(plan).RunAsync());
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!(File.Exists(log) && Read(log).Contains("File updated", StringComparison.Ordinal)) && DateTime.UtcNow < deadline) {
                await Task.Delay(50);
            }

            await Task.Delay(1000);
            Assert.Equal("{}", Read(record));   // nothing could be written so far
        }

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(60)));

        // The next change and the end of the run wrote the whole record again.
        RunState written = new RunStateStore(states).Get("shop")!;
        Assert.Equal((true, 0, WatchPhase.Running), (written.Exited, written.ExitCode, written.Phase));
        Assert.Contains("No managed code changes to apply", Read(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_watch_a_record_that_could_not_be_written_is_written_once_it_can_be_while_the_host_runs()
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        // A made-up host without watch that says it started and runs for about six seconds.
        string states = _temp.CreateFolder("state");
        string record = _temp.Write(Path.Combine("state", "shop.json"), "{}");
        string log = _temp.PathTo("logs", "shop.log");
        var plan = new LaunchPlan {
            Id = "shop",
            Name = "shop",
            File = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = ["/c", "echo Shop.Web started.& ping -n 7 127.0.0.1 >nul"],
            WorkingDirectory = _temp.Root,
            Log = log,
            ErrorLog = _temp.PathTo("logs", "shop.err.log"),
            StateDirectory = states,
            Watch = false,
            GraceSeconds = 0,
        };

        // A reader holds the record when the supervisor saves the host's pid and its pipe.
        Task<int> run;
        using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            run = Task.Run(() => new Supervisor(plan).RunAsync());
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!(File.Exists(log) && Read(log).Contains("Shop.Web started", StringComparison.Ordinal)) && DateTime.UtcNow < deadline) {
                await Task.Delay(50);
            }

            await Task.Delay(500);
            Assert.Equal("{}", Read(record));
        }

        // Once the reader lets go, the next second writes the whole record, while the host still runs.
        RunState? written = null;
        DateTime until = DateTime.UtcNow.AddSeconds(3);
        while (written is not { ChildPid: > 0 } && DateTime.UtcNow < until) {
            await Task.Delay(100);
            written = new RunStateStore(states).Get("shop");
        }

        Assert.False(run.IsCompleted);
        Assert.NotNull(written);
        Assert.True(written.ChildPid > 0);
        Assert.Equal(Supervisor.PipeNameFor("shop", written.SupervisorPid), written.Pipe);
        Assert.False(written.Exited);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void A_log_that_cannot_be_opened_again_after_it_was_moved_aside_is_tried_again_with_the_next_line()
    {
        string log = _temp.PathTo("logs", "shop.log");
        using (var sink = new Supervisor.LogSink(log, _temp.PathTo("logs", "shop.err.log"), maxBytes: 10, onWatch: null)) {
            sink.Write("the first line, longer than the limit", error: false);

            // The log is full, cannot be moved aside (a folder holds its place), nor opened again (read-only).
            Directory.CreateDirectory(LogNames.Previous(log));
            File.SetAttributes(log, FileAttributes.ReadOnly);
            sink.Write("a line that is lost", error: false);

            File.SetAttributes(log, FileAttributes.Normal);
            sink.Write("a line that is kept", error: false);
        }

        string text = Read(log);
        Assert.Contains("the first line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("a line that is lost", text, StringComparison.Ordinal);
        Assert.Contains("a line that is kept", text, StringComparison.Ordinal);
    }

    private static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public void Dispose() => _temp.Dispose();
}
