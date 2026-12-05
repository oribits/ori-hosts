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
/// are those of the SDK's dotnet-watch (checked against 11.0.100). Lines that say nothing about a build or a restart,
/// such as "Waiting for changes" (written both after a start and after the app ended), give nothing.
/// </summary>
public static class WatchOutput
{
    private const string Prefix = "dotnet watch";

    private static readonly string[] Rebuilds = [
        "File changed:",
        "File updated:",
        "File added:",
        "File deleted:",
        "Building ",
        "Restarting",
    ];
    private static readonly string[] Failures = [
        "Build failed",
        "Restore failed",
        "Fix the error to continue",
        "Unable to apply changes due to compilation errors",
    ];
    private static readonly string[] Waits = ["Waiting for a file to change", "Process crashed and will be relaunched on file change"];
    private static readonly string[] Starts = ["Started", "Restarted", "Hot reload session started", "C# and Razor changes applied"];

    /// <summary>What the line says has happened; null for a line of the app's or the build's, or one that says nothing of it.</summary>
    public static WatchEvent? Classify(string line)
    {
        if (Message(line) is not { } message) {
            return null;
        }

        return StartsWithAny(message, Rebuilds) ? WatchEvent.RebuildStarted :
            StartsWithAny(message, Failures) ? WatchEvent.BuildFailed :
            StartsWithAny(message, Waits) ? WatchEvent.Waiting :
            StartsWithAny(message, Starts) ? WatchEvent.Started :
            null;
    }

    /// <summary>True for a line <c>dotnet watch</c> wrote itself.</summary>
    public static bool IsWatchLine(string line) => Message(line) is not null;

    /// <summary>
    /// True when the line says nothing runs until a file changes: the app ended, or the code did not build. The build
    /// that follows then begins with no line of its own to say so.
    /// </summary>
    public static bool AwaitsChange(string line) =>
        Classify(line) is WatchEvent.Waiting ||
        Message(line) is { } message && message.StartsWith("Fix the error to continue", StringComparison.Ordinal);

    /// <summary>The message after "dotnet watch", its emoji and any "[project]" before it; null for another line.</summary>
    private static string? Message(string line)
    {
        if (!line.StartsWith(Prefix, StringComparison.Ordinal) || line.Length == Prefix.Length || line[Prefix.Length] != ' ') {
            return null;
        }

        int at = Prefix.Length;
        while (at < line.Length && !char.IsAsciiLetterOrDigit(line[at]) && line[at] != '[') {
            at++;   // the emoji (or a colon when emojis are off) and the spaces around it
        }

        string message = line[at..];
        while (message.StartsWith('[') && message.IndexOf(']', StringComparison.Ordinal) is var end and > 0) {
            message = message[(end + 1)..].TrimStart();   // "[Shop.Web (net10.0)] Exited"
        }

        return message;
    }

    private static bool StartsWithAny(string message, string[] starts) =>
        starts.Any(start => message.StartsWith(start, StringComparison.Ordinal));
}

/// <summary>
/// Tells, line by line through a host's output, where a <c>dotnet watch</c> rebuild begins: at a line that says a file
/// changed or the app restarts, and at the first line of build output after it waited for a change, since that build
/// begins without a line of its own. Not thread-safe: one caller at a time.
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

        if (!_awaitingChange || line.Length == 0) {
            return false;
        }

        _awaitingChange = false;
        return true;
    }
}
