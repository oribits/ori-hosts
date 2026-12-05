namespace OriHosts.Launch;

/// <summary>What a line of <c>dotnet watch</c>'s own output says has happened.</summary>
public enum WatchEvent
{
    /// <summary>A file changed, or the app is being restarted: what comes next belongs to the change.</summary>
    RebuildStarted,

    /// <summary>The code does not build; it waits for a fix.</summary>
    BuildFailed,

    /// <summary>The app has ended and it waits for a file to change before it starts it again.</summary>
    Waiting,

    /// <summary>The app was started again, or the change was applied to it while it runs.</summary>
    Started,
}

/// <summary>
/// Reads <c>dotnet watch</c>'s own lines in a host's output: "dotnet watch", an emoji, then the message. The messages
/// are the English ones of the SDK's dotnet-watch, checked against 11.0.100, each matched on its stable beginning so
/// that a count or a time after it does not matter. Lines that say nothing about a build or a restart give nothing.
/// An SDK that words a message otherwise (an older one, or in another language) may leave a phase at building after a
/// change: <see cref="WatchPhaseTracker"/> gives such a phase up when watch falls quiet.
/// </summary>
public static class WatchOutput
{
    private const string Prefix = "dotnet watch";

    // "Waiting for changes" comes once the app was launched, at the first start and after every restart (after the app
    // ended watch says "Waiting for a file to change" instead). A change applied ends in "... changes applied in
    // 377ms.": C# and Razor, or static assets.
    private const string Applied = "changes applied";

    // Watch names the file or files it saw change: "File updated: .\Program.cs", "Files updated: .\a.cs, .\b.cs".
    private static readonly string[] FileChanges = [
        "File changed:",
        "File updated:",
        "File added:",
        "File deleted:",
        "Files changed:",
        "Files updated:",
        "Files added:",
        "Files deleted:",
    ];
    private static readonly string[] Rebuilds = [.. FileChanges, "Building ", "Restarting", "Relaunching"];
    private static readonly string[] Failures = [
        "Build failed",
        "Restore failed",
        "Fix the error to continue",
        "Unable to apply changes due to compilation errors",
    ];
    private static readonly string[] Waits = ["Waiting for a file to change", "Process crashed and will be relaunched on file change"];
    private static readonly string[] Starts = [
        "Started",
        "Restarted",
        "Projects restarted",
        "Hot reload session started",
        "No managed code changes to apply",
        "Waiting for changes",
    ];

    // The app is stopped to be started again, or it ended: the next app is a new process.
    private static readonly string[] Restarts = ["Restart is needed", "Restarting", "Relaunching", "Exited"];

    // How MSBuild's output begins, or (with nothing to restore) soon goes on.
    private static readonly string[] BuildStarts = [
        "Determining projects to restore",
        "All projects are up-to-date for restore",
        "Restored ",
        "MSBuild version",
        "Build started",
        "Build succeeded",
        "Build FAILED",
    ];

    /// <summary>What the line says has happened; null for a line of the app's or the build's, or one that says nothing of it.</summary>
    public static WatchEvent? Classify(string line)
    {
        if (Message(line) is not { } message) {
            return null;
        }

        return StartsWithAny(message, Rebuilds) ? WatchEvent.RebuildStarted :
            StartsWithAny(message, Failures) ? WatchEvent.BuildFailed :
            StartsWithAny(message, Waits) ? WatchEvent.Waiting :
            StartsWithAny(message, Starts) || message.Contains(Applied, StringComparison.Ordinal) ? WatchEvent.Started :
            null;
    }

    /// <summary>True for a line where watch says it saw a file change: what it does next belongs to that change.</summary>
    public static bool IsFileChange(string line) => Message(line) is { } message && StartsWithAny(message, FileChanges);

    /// <summary>True for a line where watch says it stops the app to start it again, or that the app ended.</summary>
    public static bool IsRestart(string line) => Message(line) is { } message && StartsWithAny(message, Restarts);

    /// <summary>
    /// True for a line of MSBuild's that a build begins with, or soon writes when there is nothing to restore: the
    /// restore, a project built ("  Shop.Web -> D:\x\Shop.Web.dll"), the result, an error. Watch starts the build
    /// after a wait for a change with no line of its own, and a stray line of an app's (the end of a stack trace on
    /// the other stream, a child process left behind) is none of these.
    /// </summary>
    public static bool BeginsBuild(string line)
    {
        if (IsWatchLine(line)) {
            return false;
        }

        ReadOnlySpan<char> text = line.AsSpan().Trim();
        foreach (string start in BuildStarts) {
            if (text.StartsWith(start, StringComparison.Ordinal)) {
                return true;
            }
        }

        // Indented, one word (the project), an arrow, where its output went.
        int arrow = line.IndexOf(" -> ", StringComparison.Ordinal);
        bool built = line.StartsWith("  ", StringComparison.Ordinal) && arrow > 2 && !line.AsSpan(2, arrow - 2).Trim().Contains(' ');
        return built || line.Contains(": error ", StringComparison.Ordinal);
    }

    /// <summary>
    /// True for a line where watch says it loads the projects again (after a project file changed, or a file was added
    /// or deleted): it writes nothing more until "Loaded 1 project(s) in 25.7s.", however long a restore takes.
    /// </summary>
    public static bool IsLoadingProjects(string line) =>
        Message(line) is { } message && message.StartsWith("Loading projects", StringComparison.Ordinal);

    /// <summary>True for the line where watch says it has loaded the projects again.</summary>
    public static bool HasLoadedProjects(string line) =>
        Message(line) is { } message && message.StartsWith("Loaded ", StringComparison.Ordinal);

    /// <summary>True for a line <c>dotnet watch</c> wrote itself.</summary>
    public static bool IsWatchLine(string line) => Message(line) is not null;

    /// <summary>
    /// True when the line says nothing runs until a file changes: the app ended, or the code did not build. The build
    /// that follows then begins with no line of its own to say so.
    /// </summary>
    public static bool AwaitsChange(string line) =>
        Classify(line) is WatchEvent.Waiting ||
        Message(line) is { } message && message.StartsWith("Fix the error to continue", StringComparison.Ordinal);

    /// <summary>
    /// True for a build failure that leaves the app running: a change hot reload could not apply because it does not
    /// compile. The app goes on with the code from before it.
    /// </summary>
    public static bool KeepsApp(string line) =>
        Message(line) is { } message && message.StartsWith("Unable to apply changes due to compilation errors", StringComparison.Ordinal);

    /// <summary>
    /// The message after "dotnet watch", its emoji and any "[project]" before it; null for another line. A compiler
    /// error watch reports itself ("dotnet watch ❌ D:\x\Program.cs(1,44): error CS1002: ; expected") gives the error
    /// as MSBuild would write it.
    /// </summary>
    public static string? Message(string line)
    {
        if (!line.StartsWith(Prefix, StringComparison.Ordinal) || line.Length == Prefix.Length || line[Prefix.Length] != ' ') {
            return null;
        }

        int at = Prefix.Length;
        while (at < line.Length && !char.IsAsciiLetterOrDigit(line[at]) && line[at] != '[') {
            at++;   // the emoji (or a colon when emojis are off) and the spaces around it
        }

        // "[Shop.Web (net11.0)] Exited": the message begins after the brackets. Counted, not cut, so that a line of
        // many brackets is read once.
        while (at < line.Length && line[at] == '[' && line.IndexOf(']', at) is var end and > 0) {
            at = end + 1;
            while (at < line.Length && char.IsWhiteSpace(line[at])) {
                at++;
            }
        }

        return line[at..];
    }

    private static bool StartsWithAny(string message, string[] starts) =>
        starts.Any(start => message.StartsWith(start, StringComparison.Ordinal));
}

/// <summary>
/// Tells, line by line through a host's output, where a <c>dotnet watch</c> rebuild begins: at a line that says a file
/// changed or the app restarts, and after it waited for a change at the first line of MSBuild's
/// (<see cref="WatchOutput.BeginsBuild"/>), since that build begins without a line of its own. Any other line while it
/// waits is the app's (the end of its output on the other stream, a child process it left behind) and begins nothing.
/// Not thread-safe: one caller at a time.
/// </summary>
public sealed class RebuildDetector
{
    private bool _awaitingChange;

    /// <summary>True when a rebuild begins with this line, so that its mark goes before it.</summary>
    public bool BeginsRebuild(string line)
    {
        if (WatchOutput.IsWatchLine(line)) {
            WatchEvent? said = WatchOutput.Classify(line);
            if (said is WatchEvent.RebuildStarted or WatchEvent.Started) {
                _awaitingChange = false;
            }

            if (WatchOutput.AwaitsChange(line)) {
                _awaitingChange = true;
            }

            return said is WatchEvent.RebuildStarted;
        }

        if (!_awaitingChange || !WatchOutput.BeginsBuild(line)) {
            return false;
        }

        _awaitingChange = false;
        return true;
    }
}

/// <summary>What a host under <c>dotnet watch</c> is doing, as its record keeps it (<see cref="State.RunState.Phase"/>).</summary>
public static class WatchPhase
{
    /// <summary>A build runs: the first one, or one after a change. The app may still run the code from before it.</summary>
    public const string Building = "building";

    /// <summary>The app was started, or a change was applied to it.</summary>
    public const string Running = "running";

    /// <summary>The code does not build and no app runs: watch waits for a fix.</summary>
    public const string BuildFailed = "build-failed";

    /// <summary>The app ended (or crashed) and watch waits for a file to change before it starts it again.</summary>
    public const string Waiting = "waiting";
}

/// <summary>
/// Follows a host's output under <c>dotnet watch</c> line by line and says what phase it is in. A change hot reload
/// could not apply leaves the phase at running and sets <see cref="LastBuildFailed"/>: the app goes on with the code
/// from before.
/// <para>
/// A change hot reload takes in ends with a line of watch's that says how it went. Should that line be one this does
/// not know (an SDK that words it otherwise), the phase would stay at building for ever, and every wait with it: so a
/// building phase that began with a file change, while the app was not stopped (no restart, no exit), is taken as
/// running once watch has said nothing for <see cref="QuietTime"/>, and <see cref="Assumed"/> says so. Work that is
/// visibly going on holds that off: a line of MSBuild's counts as watch saying something (the app's own lines do not),
/// and while watch loads the projects again (between "Loading projects" and "Loaded") it is never taken as quiet.
/// </para>
/// Not thread-safe: one caller at a time.
/// </summary>
public sealed class WatchPhaseTracker
{
    /// <summary>
    /// How long watch may say nothing after a change it applies to the running app before the change counts as done.
    /// Measured on SDK 11.0.100, a change took 0.03 to 1.8 s from its "File updated" line to the line that ends it
    /// (2.1 s with watch loading the projects again for an added file); this is many times that. A restart is never
    /// cut short: its new app is a new process, which readers tell by its start time.
    /// </summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(20);

    private readonly RebuildDetector _rebuilds = new();

    // When watch (or MSBuild) last wrote a line during a change it applies to the running app; null at any other time.
    private DateTimeOffset? _quietSince;

    // During such a change, watch said it loads the projects and has not yet said it loaded them: a project file was
    // saved, and a restore may take long with nothing written (measured: 25.7 s, the old app answering throughout).
    private bool _loading;

    public string Phase { get; private set; } = WatchPhase.Building;

    /// <summary>The last change did not build, and the app goes on running the code from before it.</summary>
    public bool LastBuildFailed { get; private set; }

    /// <summary>
    /// The phase is running because watch fell quiet during a change (see <see cref="Settle"/>), not because it said
    /// so. Cleared by the next line that says what phase it is.
    /// </summary>
    public bool Assumed { get; private set; }

    /// <summary>Reads one line of the host's output. True when the phase, or whether the last change built, changed.</summary>
    public bool Read(string line) => Read(line, DateTimeOffset.UtcNow);

    /// <summary>The same, for a line that came at <paramref name="now"/>.</summary>
    public bool Read(string line, DateTimeOffset now)
    {
        bool rebuild = _rebuilds.BeginsRebuild(line);
        WatchEvent? said = WatchOutput.Classify(line);
        (string phase, bool failed) = said switch {
            WatchEvent.Started => (WatchPhase.Running, false),
            WatchEvent.Waiting => (WatchPhase.Waiting, false),
            WatchEvent.BuildFailed when WatchOutput.KeepsApp(line) => (WatchPhase.Running, true),
            WatchEvent.BuildFailed => (WatchPhase.BuildFailed, false),
            _ when rebuild => (WatchPhase.Building, false),
            _ => (Phase, LastBuildFailed),
        };

        if (WatchOutput.IsWatchLine(line)) {
            // A change applied to the running app: its file-change line, then watch's own lines until the one that
            // ends it. A restart or an exit takes the app away, and the build that follows may well be quiet for long.
            bool applying = phase == WatchPhase.Building && (WatchOutput.IsFileChange(line) || _quietSince is not null);
            _quietSince = applying && !WatchOutput.IsRestart(line) ? now : null;
            _loading = _quietSince is not null &&
                (WatchOutput.IsLoadingProjects(line) || (_loading && !WatchOutput.HasLoadedProjects(line)));
        }
        else if (_quietSince is not null && WatchOutput.BeginsBuild(line)) {
            _quietSince = now;   // a build at work, not the app
        }

        bool assumed = Assumed && said is null && !rebuild;
        if (phase == Phase && failed == LastBuildFailed && assumed == Assumed) {
            return false;
        }

        Phase = phase;
        LastBuildFailed = failed;
        Assumed = assumed;
        return true;
    }

    /// <summary>
    /// Takes a change applied to the running app as done when watch has said nothing of it for
    /// <see cref="QuietTime"/> up to <paramref name="now"/>, and is not loading the projects. True when that changed
    /// the phase.
    /// </summary>
    public bool Settle(DateTimeOffset now)
    {
        if (_quietSince is not { } since || _loading || Phase != WatchPhase.Building || now - since < QuietTime) {
            return false;
        }

        _quietSince = null;
        Phase = WatchPhase.Running;
        Assumed = true;
        return true;
    }
}
