using System.Globalization;

namespace OriHosts.Logs;

/// <summary>A line the supervisor wrote about the host, not one the host wrote: where a start or a rebuild began.</summary>
public enum LogMarker
{
    None,

    /// <summary>The supervisor started the host: "orihosts: start shop".</summary>
    Start,

    /// <summary><c>dotnet watch</c> began to rebuild after a change: "orihosts: rebuild".</summary>
    Rebuild,
}

/// <summary>
/// One line of a captured log, with the time the supervisor put before it. A line with no stamp (a log an older
/// supervisor wrote, or an app's own log) has no time and keeps its whole text.
/// </summary>
public readonly record struct LogLine(DateTimeOffset? Time, string Text, LogMarker Marker)
{
    /// <summary>How the time is written before each line: UTC, always this wide, then one space.</summary>
    public const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    private const int TimeLength = 24;
    private const string StartText = "orihosts: start ";
    private const string RebuildText = "orihosts: rebuild";

    /// <summary>What goes before a line written at this time.</summary>
    public static string Stamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture) + " ";

    /// <summary>The text of the marker line for this kind of mark; <paramref name="name"/> names the host for a start.</summary>
    public static string MarkerText(LogMarker marker, string? name = null) => marker switch {
        LogMarker.Start => StartText + name,
        LogMarker.Rebuild => RebuildText,
        _ => throw new ArgumentOutOfRangeException(nameof(marker)),
    };

    /// <summary>Splits a line as written into its time, its text and its mark. Every reader of a log goes through this.</summary>
    public static LogLine Parse(string line)
    {
        if (line.Length >= TimeLength &&
            line[TimeLength - 1] == 'Z' &&
            (line.Length == TimeLength || line[TimeLength] == ' ') &&
            DateTime.TryParseExact(
                line.AsSpan(0, TimeLength),
                TimeFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime time)) {
            string text = line.Length == TimeLength ? "" : line[(TimeLength + 1)..];
            LogMarker marker = text == RebuildText ? LogMarker.Rebuild :
                text.StartsWith(StartText, StringComparison.Ordinal) ? LogMarker.Start :
                LogMarker.None;
            return new LogLine(new DateTimeOffset(time, TimeSpan.Zero), text, marker);
        }

        return new LogLine(null, line, LogMarker.None);
    }

    /// <summary>
    /// A line of a log of this source. Only a captured log has the supervisor's stamps; an app's own log is the app's,
    /// and a time at the start of its line, even one written the way the supervisor writes it, is part of its text.
    /// </summary>
    public static LogLine Parse(string line, LogSource source) =>
        source == LogSource.App ? new LogLine(null, line, LogMarker.None) : Parse(line);

    /// <summary>
    /// The lines in order, a line with no stamp of its own taking the time of the stamped line before it. The
    /// supervisor stamps every line, but a log an older one began may go on with stamped lines when a reader kept it
    /// from being moved aside.
    /// </summary>
    public static IEnumerable<LogLine> ParseAll(IEnumerable<string> lines)
    {
        DateTimeOffset? last = null;
        foreach (string raw in lines) {
            LogLine line = Parse(raw);
            if (line.Time is { } time) {
                last = time;
                yield return line;
            }
            else {
                yield return line with { Time = last };
            }
        }
    }
}
