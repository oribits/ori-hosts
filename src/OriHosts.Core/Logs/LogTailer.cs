using System.Runtime.CompilerServices;
using System.Text;
using OriHosts.Launch;

namespace OriHosts.Logs;

/// <summary>
/// Reads the end of a log, the part of it since a time or a mark, and keeps reading as it grows. Never locks the file
/// against its writer. <see cref="Tail(string, int)"/> and the follows give lines as written, stamps and all;
/// <see cref="LogLine.Parse"/> takes them apart.
/// </summary>
public static class LogTailer
{
    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The last lines of a file; empty when there is no file.</summary>
    public static IReadOnlyList<string> Tail(string path, int lines) => Tail(path, lines, out _);

    /// <summary>The last lines of a file, and where the file ended: where a follow goes on from.</summary>
    public static IReadOnlyList<string> Tail(string path, int lines, out long end)
    {
        end = 0;
        if (lines <= 0 || !File.Exists(path)) {
            if (File.Exists(path)) {
                end = new FileInfo(path).Length;
            }

            return [];
        }

        using FileStream stream = Open(path);

        // Far more than enough for the lines asked for, without reading a large log from its start.
        long window = Math.Min(stream.Length, Math.Max(64 * 1024, lines * 2048L));
        stream.Seek(-window, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var all = new List<string>();
        while (reader.ReadLine() is { } line) {
            all.Add(line);
        }

        end = stream.Length;
        if (window < stream.Length && all.Count > 0) {
            all.RemoveAt(0);   // the window most likely began in the middle of a line
        }

        return all.Count > lines ? all.GetRange(all.Count - lines, lines) : all;
    }

    /// <summary>True when the end of the log has times: written by a supervisor that stamps its lines.</summary>
    public static bool IsTimed(string path) => Tail(path, 200).Any(line => LogLine.Parse(line).Time is not null);

    /// <summary>
    /// The lines written at or after <paramref name="since"/>, read from the start of the log, and from the log it
    /// replaced first when the log itself begins later. A line with no stamp takes the time of the one before it. When
    /// more than <paramref name="max"/> lines qualify, the newest are kept and <paramref name="truncated"/> says so.
    /// </summary>
    public static IReadOnlyList<LogLine> Since(string path, DateTimeOffset since, int max, out bool truncated) =>
        Since(path, since, max, out truncated, out _);

    /// <inheritdoc cref="Since(string, DateTimeOffset, int, out bool)"/>
    public static IReadOnlyList<LogLine> Since(string path, DateTimeOffset since, int max, out bool truncated, out long end)
    {
        List<string> current = ReadAll(path, out end);
        IEnumerable<string> lines = current;
        if (current.Select(LogLine.Parse).FirstOrDefault(l => l.Time is not null).Time is not { } first || first > since) {
            lines = ReadAll(LogNames.Previous(path), out _).Concat(current);
        }

        return Newest(LogLine.ParseAll(lines).Where(line => line.Time >= since), max, out truncated);
    }

    /// <summary>
    /// The lines from the last mark of this kind to the end, the mark first; looked for in the log it replaced too.
    /// Null when there is no such mark. When more than <paramref name="max"/> lines follow it, the newest are kept and
    /// <paramref name="truncated"/> says so.
    /// </summary>
    public static IReadOnlyList<LogLine>? SinceMarker(string path, LogMarker marker, int max, out bool truncated) =>
        SinceMarker(path, marker, max, out truncated, out _);

    /// <inheritdoc cref="SinceMarker(string, LogMarker, int, out bool)"/>
    public static IReadOnlyList<LogLine>? SinceMarker(string path, LogMarker marker, int max, out bool truncated, out long end)
    {
        truncated = false;
        List<string> current = ReadAll(path, out end);
        int at = LastMarker(current, marker);
        IEnumerable<string> lines;
        if (at >= 0) {
            lines = current.Skip(at);
        }
        else {
            List<string> previous = ReadAll(LogNames.Previous(path), out _);
            at = LastMarker(previous, marker);
            if (at < 0) {
                return null;
            }

            lines = previous.Skip(at).Concat(current);
        }

        return Newest(LogLine.ParseAll(lines), max, out truncated);
    }

    /// <summary>When the last mark of this kind was written, in this log or the one it replaced; null when there is none.</summary>
    public static DateTimeOffset? MarkerTime(string path, LogMarker marker)
    {
        foreach (string file in new[] { path, LogNames.Previous(path) }) {
            List<string> lines = ReadAll(file, out _);
            int at = LastMarker(lines, marker);
            if (at >= 0) {
                return LogLine.Parse(lines[at]).Time;
            }
        }

        return null;
    }

    private static int LastMarker(List<string> lines, LogMarker marker) =>
        lines.FindLastIndex(line => LogLine.Parse(line).Marker == marker);

    /// <summary>Every line of a file, read from its start; empty when there is no file.</summary>
    private static List<string> ReadAll(string path, out long end)
    {
        end = 0;
        var lines = new List<string>();
        if (!File.Exists(path)) {
            return lines;
        }

        using FileStream stream = Open(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line) {
            lines.Add(line);
        }

        end = stream.Position;
        return lines;
    }

    private static List<LogLine> Newest(IEnumerable<LogLine> lines, int max, out bool truncated)
    {
        truncated = false;
        var kept = new Queue<LogLine>();
        foreach (LogLine line in lines) {
            kept.Enqueue(line);
            if (kept.Count > Math.Max(0, max)) {
                kept.Dequeue();
                truncated = true;
            }
        }

        return [.. kept];
    }

    /// <summary>The last lines, then every new line as it is written, until cancelled.</summary>
    public static async IAsyncEnumerable<string> FollowAsync(
        string path,
        int lines,
        [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        IReadOnlyList<string> tail = Tail(path, lines, out long position);
        foreach (string line in tail) {
            yield return line;
        }

        await foreach (string line in FollowFromAsync(path, position, cancellation).ConfigureAwait(false)) {
            yield return line;
        }
    }

    /// <summary>Every line written after <paramref name="position"/> (where an earlier read ended), until cancelled.</summary>
    public static async IAsyncEnumerable<string> FollowFromAsync(
        string path,
        long position,
        [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var pending = new StringBuilder();
        char[] buffer = new char[8192];
        while (!cancellation.IsCancellationRequested) {
            if (File.Exists(path)) {
                using FileStream stream = Open(path);
                if (stream.Length < position) {
                    position = 0;   // a new log took the old one's place
                }

                stream.Seek(position, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                int read;
                while ((read = await reader.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0) {
                    pending.Append(buffer, 0, read);
                }

                position = stream.Length;
                string text = pending.ToString();
                int last = text.LastIndexOf('\n');
                if (last >= 0) {
                    pending.Clear().Append(text, last + 1, text.Length - last - 1);
                    foreach (string line in text[..last].Split('\n')) {
                        yield return line.TrimEnd('\r');
                    }
                }
            }

            try {
                await Task.Delay(400, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) {
                yield break;
            }
        }
    }
}
