using System.Runtime.CompilerServices;
using System.Text;

namespace OriHosts.Logs;

/// <summary>Reads the end of a log, and keeps reading as it grows. Never locks the file against its writer.</summary>
public static class LogTailer
{
    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The last lines of a file; empty when there is no file.</summary>
    public static IReadOnlyList<string> Tail(string path, int lines) => Tail(path, lines, out _);

    private static List<string> Tail(string path, int lines, out long end)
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

    /// <summary>The last lines, then every new line as it is written, until cancelled.</summary>
    public static async IAsyncEnumerable<string> FollowAsync(
        string path,
        int lines,
        [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        List<string> tail = Tail(path, lines, out long position);
        foreach (string line in tail) {
            yield return line;
        }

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
