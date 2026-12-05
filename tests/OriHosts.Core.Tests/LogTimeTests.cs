using OriHosts.Launch;
using OriHosts.Logs;
using OriHosts.Tools;

namespace OriHosts.Core.Tests;

public class LogLineTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_stamped_line_gives_its_time_and_an_old_line_none()
    {
        LogLine stamped = LogLine.Parse("2026-12-05T12:00:01.250Z info: Shop.Web started");
        Assert.Equal(Noon.AddSeconds(1.25), stamped.Time);
        Assert.Equal("info: Shop.Web started", stamped.Text);
        Assert.Equal(LogMarker.None, stamped.Marker);

        Assert.Equal(new LogLine(null, "info: Shop.Web started", LogMarker.None), LogLine.Parse("info: Shop.Web started"));
        Assert.Equal("", LogLine.Parse("2026-12-05T12:00:01.250Z ").Text);

        // Something like a time that is not the stamp stays part of the text.
        Assert.Null(LogLine.Parse("2026-12-05 12:00:01 info: Shop.Web started").Time);
        Assert.Null(LogLine.Parse("2026-13-05T12:00:01.250Z month thirteen").Time);
        Assert.Null(LogLine.Parse("2026-12-05T12:00:01.250Zno space").Time);
    }

    [Fact]
    public void Marker_lines_parse()
    {
        Assert.Equal(LogMarker.Start, LogLine.Parse(LogLine.Stamp(Noon) + LogLine.MarkerText(LogMarker.Start, "shop")).Marker);
        Assert.Equal("orihosts: start shop", LogLine.Parse(LogLine.Stamp(Noon) + "orihosts: start shop").Text);
        Assert.Equal(LogMarker.Rebuild, LogLine.Parse(LogLine.Stamp(Noon) + LogLine.MarkerText(LogMarker.Rebuild)).Marker);

        // Only the supervisor writes marks, and it stamps them: the same words in an old log, or said otherwise, are none.
        Assert.Equal(LogMarker.None, LogLine.Parse("orihosts: rebuild").Marker);
        Assert.Equal(LogMarker.None, LogLine.Parse(LogLine.Stamp(Noon) + "orihosts: could not start dotnet").Marker);
    }

    [Fact]
    public void A_line_without_a_stamp_takes_the_time_before_it()
    {
        Assert.Equal(
            [null, Noon, Noon, Noon.AddSeconds(1)],
            LogLine.ParseAll(["old", LogLine.Stamp(Noon) + "one", "two", LogLine.Stamp(Noon.AddSeconds(1)) + "three"]).Select(l => l.Time));
    }
}

public class LineStamperTests
{
    [Fact]
    public void A_stamp_begins_every_line_however_the_text_is_split()
    {
        var at = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        string one = LogLine.Stamp(at);
        string two = LogLine.Stamp(at.AddSeconds(1));
        var stamper = new LineStamper();

        Assert.Equal($"{one}first\r\n{one}sec", stamper.Apply("first\r\nsec", at));
        Assert.Equal("ond\n", stamper.Apply("ond\n", at.AddSeconds(1)));            // the rest of a line: no stamp
        Assert.Equal("", stamper.Apply("", at.AddSeconds(1)));
        Assert.Equal($"{two}\n{two}third\n", stamper.Apply("\nthird\n", at.AddSeconds(1)));   // an empty line is a line
        Assert.Equal($"{two}x", stamper.Apply("x", at.AddSeconds(1)));
    }
}

public class LogSinceTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static string At(int second, string text) => LogLine.Stamp(Noon.AddSeconds(second)) + text;

    private static string Write(TempFolder temp, string name, params string[] lines) =>
        temp.Write(Path.Combine("logs", name), string.Join("\n", lines) + "\n");

    [Fact]
    public void Since_spans_the_previous_log()
    {
        using var temp = new TempFolder();
        Write(temp, "shop.previous.log", At(1, "old one"), At(5, "old two"), "  at Shop.Web.Program.Main()");
        string log = Write(temp, "shop.log", At(10, "orihosts: start shop"), At(11, "new one"));

        IReadOnlyList<LogLine> lines = LogTailer.Since(log, Noon.AddSeconds(4), 100, out bool truncated);

        Assert.Equal(["old two", "  at Shop.Web.Program.Main()", "orihosts: start shop", "new one"], lines.Select(l => l.Text));
        Assert.Equal(Noon.AddSeconds(5), lines[1].Time);   // the stack trace line took the time of the line before it
        Assert.False(truncated);

        // A log that begins before the time asked for is enough by itself.
        Assert.Equal(["new one"], LogTailer.Since(log, Noon.AddSeconds(11), 100, out _).Select(l => l.Text));
        Assert.Empty(LogTailer.Since(log, Noon.AddSeconds(12), 100, out _));
    }

    [Fact]
    public void Since_the_last_rebuild_marker()
    {
        using var temp = new TempFolder();
        string log = Write(
            temp,
            "shop.log",
            At(0, "orihosts: start shop"),
            At(1, "orihosts: rebuild"),
            At(2, "dotnet watch ⌚ File updated: .\\Program.cs"),
            At(3, "orihosts: rebuild"),
            At(4, "dotnet watch ⌚ File updated: .\\Cart.cs"),
            At(5, "Now listening on: http://localhost:7811"));

        IReadOnlyList<LogLine>? lines = LogTailer.SinceMarker(log, LogMarker.Rebuild, 100, out bool truncated);

        Assert.NotNull(lines);
        Assert.Equal(
            ["orihosts: rebuild", "dotnet watch ⌚ File updated: .\\Cart.cs", "Now listening on: http://localhost:7811"],
            lines.Select(l => l.Text));
        Assert.False(truncated);
        Assert.Equal(6, LogTailer.SinceMarker(log, LogMarker.Start, 100, out _)!.Count);
        Assert.Equal(Noon.AddSeconds(3), LogTailer.MarkerTime(log, LogMarker.Rebuild));

        string plain = Write(temp, "plain.log", At(0, "orihosts: start shop"), At(1, "no rebuild yet"));
        Assert.Null(LogTailer.SinceMarker(plain, LogMarker.Rebuild, 100, out _));
        Assert.Null(LogTailer.MarkerTime(plain, LogMarker.Rebuild));
    }

    [Fact]
    public void Truncation_keeps_the_newest_and_says_so()
    {
        using var temp = new TempFolder();
        string log = Write(temp, "shop.log", [.. Enumerable.Range(1, 10).Select(i => At(i, $"line {i}"))]);

        IReadOnlyList<LogLine> lines = LogTailer.Since(log, Noon, 3, out bool truncated);
        Assert.Equal(["line 8", "line 9", "line 10"], lines.Select(l => l.Text));
        Assert.True(truncated);

        Assert.Equal(2, LogTailer.Since(log, Noon.AddSeconds(9), 3, out bool whole).Count);
        Assert.False(whole);
    }

    [Fact]
    public void A_log_without_times_says_so()
    {
        using var temp = new TempFolder();
        Assert.False(LogTailer.IsTimed(Write(temp, "old.log", "info: Shop.Web started", "info: listening")));
        Assert.True(LogTailer.IsTimed(Write(temp, "new.log", At(0, "info: Shop.Web started"))));
        Assert.False(LogTailer.IsTimed(temp.PathTo("logs", "missing.log")));
    }

    [Theory]
    [InlineData("start", null, LogMarker.Start)]
    [InlineData("rebuild", null, LogMarker.Rebuild)]
    [InlineData("90s", -90, LogMarker.None)]
    [InlineData("2h", -7200, LogMarker.None)]
    [InlineData("2026-12-05T11:59:00Z", -60, LogMarker.None)]
    public void Since_reads_a_length_of_time_a_date_or_a_mark(string text, int? secondsFromNow, LogMarker marker)
    {
        Assert.True(LogSince.TryParse(text, Noon, out LogSince since));

        Assert.Equal(secondsFromNow is { } s ? Noon.AddSeconds(s) : null, since.Time);
        Assert.Equal(marker, since.Marker);
    }

    [Fact]
    public void Since_reads_a_time_of_today_as_local()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        Assert.True(LogSince.TryParse("07:05", now, out LogSince since));
        Assert.Equal(now.LocalDateTime.Date.AddHours(7).AddMinutes(5), since.Time!.Value.LocalDateTime);
        Assert.True(LogSince.TryParse("07:05:30", now, out _));

        Assert.False(LogSince.TryParse("soon", now, out _));
        Assert.False(LogSince.TryParse("25:00", now, out _));
        Assert.False(LogSince.TryParse("", now, out _));
    }
}

public class DurationsTests
{
    [Theory]
    [InlineData("90s", 90)]
    [InlineData("5m", 300)]
    [InlineData("2h", 7200)]
    [InlineData("0s", 0)]
    [InlineData("5M", 300)]
    [InlineData("", null)]
    [InlineData("5", null)]
    [InlineData("m", null)]
    [InlineData("-5m", null)]
    [InlineData("1.5h", null)]
    [InlineData("5 m", null)]
    [InlineData("5d", null)]
    [InlineData("99999999999h", null)]
    public void Durations_parse(string text, int? seconds)
    {
        Assert.Equal(seconds is not null, Durations.TryParse(text, out TimeSpan span));
        Assert.Equal(TimeSpan.FromSeconds(seconds ?? 0), span);
    }
}

public class WatchOutputTests
{
    // The messages of dotnet watch in SDK 11.0.100; the emoji before a message varies with its kind.
    [Theory]
    [InlineData("dotnet watch ⌚ File updated: .\\Program.cs", WatchEvent.RebuildStarted)]
    [InlineData("dotnet watch ⌚ File changed: .\\Program.cs", WatchEvent.RebuildStarted)]
    [InlineData("dotnet watch ⌚ File added: .\\Cart.cs", WatchEvent.RebuildStarted)]
    [InlineData("dotnet watch 🔄 Restarting application ...", WatchEvent.RebuildStarted)]
    [InlineData("dotnet watch 🔨 Building Shop.Web ...", WatchEvent.RebuildStarted)]
    [InlineData("dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit.", WatchEvent.BuildFailed)]
    [InlineData("dotnet watch 🔥 Unable to apply changes due to compilation errors.", WatchEvent.BuildFailed)]
    [InlineData("dotnet watch ❌ Build failed: Shop.Web", WatchEvent.BuildFailed)]
    [InlineData("dotnet watch ⏳ Waiting for a file to change before restarting ...", WatchEvent.Waiting)]
    [InlineData("dotnet watch ⌚ Process crashed and will be relaunched on file change", WatchEvent.Waiting)]
    [InlineData("dotnet watch 🔥 C# and Razor changes applied in 1799ms.", WatchEvent.Started)]
    [InlineData("dotnet watch 🔥 Hot reload session started.", WatchEvent.Started)]
    [InlineData("dotnet watch ⌚ [Shop.Web (net11.0)] Restarted", WatchEvent.Started)]
    [InlineData("dotnet watch : Started", WatchEvent.Started)]
    [InlineData("dotnet watch ⌚ No managed code changes to apply.", WatchEvent.Started)]
    [InlineData("dotnet watch ⌚ Waiting for changes", null)]
    [InlineData("dotnet watch ⌚ [Shop.Web (net11.0)] Exited", null)]
    [InlineData("dotnet watch 🔥 Restart is needed to apply the changes.", null)]
    [InlineData("dotnet watch ❌ D:\\x\\shop\\Program.cs(1,44): error CS1002: ; expected", null)]
    [InlineData("dotnet watch 🔥 Hot reload enabled. For a list of supported edits, see https://aka.ms/dotnet/hot-reload.", null)]
    [InlineData("  Determining projects to restore...", null)]
    [InlineData("File updated: not from dotnet watch", null)]
    [InlineData("dotnet watchers File updated: x", null)]
    public void Classify_reads_what_dotnet_watch_says(string line, WatchEvent? expected)
    {
        Assert.Equal(expected, WatchOutput.Classify(line));
    }

    [Fact]
    public void A_rebuild_begins_at_a_change_and_after_a_wait_at_the_first_build_line()
    {
        var detector = new RebuildDetector();
        string[] lines = [
            "dotnet watch ⌚ Waiting for changes",
            "info: Shop.Web started",
            "dotnet watch ⌚ File updated: .\\Program.cs",                       // 2
            "dotnet watch 🔥 Restart is needed to apply the changes.",
            "dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit.",
            "",
            "  Determining projects to restore...",                              // 6: the build after the fix
            "  All projects are up-to-date for restore.",
            "dotnet watch ⌚ [Shop.Web (net11.0)] Exited",
            "dotnet watch ⏳ Waiting for a file to change before restarting ...",
            "  Determining projects to restore...",                              // 10
            "dotnet watch 🔥 Unable to apply changes due to compilation errors.",
            "info: the app still runs and writes",
        ];

        Assert.Equal([2, 6, 10], lines.Index().Where(l => detector.BeginsRebuild(l.Item)).Select(l => l.Index));
    }

    [Fact]
    public void The_phase_follows_what_dotnet_watch_says()
    {
        // As SDK 11.0.100 writes it: the build's own output, then watch's lines; a successful start says nothing.
        (string Line, string Phase, bool Failed)[] steps = [
            ("dotnet watch 🔥 Hot reload enabled. For a list of supported edits, see https://aka.ms/dotnet/hot-reload.", "building", false),
            ("  Determining projects to restore...", "building", false),
            (@"D:\x\shop\Program.cs(1,38): error CS1003: Syntax error, ',' expected [D:\x\shop\Shop.Web.csproj]", "building", false),
            ("dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit.", "build-failed", false),
            ("  Determining projects to restore...", "building", false),            // the fix: a build with no line of its own
            ("dotnet watch ⌚ Waiting for changes", "building", false),
            ("dotnet watch ⌚ File updated: .\\Program.cs", "building", false),
            ("dotnet watch 🔥 C# and Razor changes applied in 377ms.", "running", false),
            ("dotnet watch ⌚ File updated: .\\Program.cs", "building", false),
            ("dotnet watch 🔥 Unable to apply changes due to compilation errors.", "running", true),   // the app goes on
            (@"dotnet watch ❌ D:\x\shop\Program.cs(2,28): error CS1002: ; expected", "running", true),
            ("dotnet watch ⌚ File updated: .\\Program.cs", "building", false),
            ("dotnet watch ⌚ No managed code changes to apply.", "running", false),
            ("dotnet watch ⌚ [Shop.Web (net11.0)] Exited", "running", false),
            ("dotnet watch ⏳ Waiting for a file to change before restarting ...", "waiting", false),
        ];
        var tracker = new WatchPhaseTracker();
        var changes = new List<int>();

        foreach (((string line, string phase, bool failed), int index) in steps.Select((s, i) => (s, i))) {
            if (tracker.Read(line)) {
                changes.Add(index);
            }

            Assert.Equal((phase, failed), (tracker.Phase, tracker.LastBuildFailed));
        }

        // The record is written again only when something changed, not for every line.
        Assert.Equal([3, 4, 7, 8, 9, 11, 12, 14], changes);
    }

    [Fact]
    public void An_error_dotnet_watch_reports_itself_is_read_as_a_build_error()
    {
        BuildDiagnostic error = Assert.Single(
            BuildDiagnostics.Errors([@"dotnet watch ❌ D:\x\shop\Program.cs(2,28): error CS1002: ; expected"]));

        Assert.Equal((@"D:\x\shop\Program.cs", 2, 28, "CS1002"), (error.File, error.Line, error.Column, error.Code));
    }
}
