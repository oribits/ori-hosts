using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.State;

namespace OriHosts.Logs;

public enum LogSource
{
    /// <summary>Output the tool captured when it started the host.</summary>
    Captured,

    /// <summary>The error stream the tool captured.</summary>
    CapturedErrors,

    /// <summary>The app's own newest log file (App_Data/logs).</summary>
    App,
}

public static class LogSources
{
    /// <summary>How a source is named to a person and in JSON: output, errors or app.</summary>
    public static string Name(this LogSource source) => source switch {
        LogSource.CapturedErrors => "errors",
        LogSource.App => "app",
        _ => "output",
    };
}

public sealed record LogFile(string Path, LogSource Source, DateTime LastWrite);

/// <summary>Finds the log files of a host: what the tool captured, and what the app writes itself.</summary>
public sealed class LogLocator
{
    private readonly string _logDirectory;

    public LogLocator(string logDirectory) => _logDirectory = logDirectory;

    public string CapturedLog(string name) => Path.Combine(_logDirectory, RunStateStore.IdFor(name) + ".log");

    public string CapturedErrorLog(string name) => Path.Combine(_logDirectory, RunStateStore.IdFor(name) + ".err.log");

    /// <summary>
    /// The output and error logs captured for a run: those its record names, which stay with the run whatever the
    /// host is called since; without a record, those that go by the name.
    /// </summary>
    public (string Log, string ErrorLog) Captured(string name, RunState? run) =>
        run is null ? (CapturedLog(name), CapturedErrorLog(name)) : (run.Log, run.ErrorLog);

    /// <summary>
    /// The non-empty log files of a host, captured ones first. The captured ones are those of the host's run (its own,
    /// or <paramref name="run"/>), else those that go by the name, so a worktree copy (shop@fix-cart) has its own,
    /// apart from the main checkout's.
    /// </summary>
    public IReadOnlyList<LogFile> Find(string name, CatalogEntry? entry, RunningHost? host, RunState? run = null)
    {
        var files = new List<LogFile>();
        (string log, string errorLog) = Captured(name, run ?? host?.Run);
        Add(files, log, LogSource.Captured);
        Add(files, errorLog, LogSource.CapturedErrors);

        var folders = new List<string>();
        if (entry is not null) {
            folders.Add(Path.Combine(entry.ProjectDir, "App_Data", "logs"));
        }

        if (host?.Guard?.Path is { Length: > 0 } guarded) {
            folders.Add(Path.Combine(guarded, "App_Data", "logs"));
        }
        else if (host is not null &&
            host.Kind is not (HostKind.Dev or HostKind.Worktree) &&
            Path.GetDirectoryName(host.App) is { } appFolder) {
            folders.Add(Path.Combine(appFolder, "App_Data", "logs"));
        }

        foreach (string? folder in folders.Where(Directory.Exists)) {
            FileInfo? newest = new DirectoryInfo(folder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
            if (newest is { Length: > 0 }) {
                files.Add(new LogFile(newest.FullName, LogSource.App, newest.LastWriteTime));
            }
        }

        return files;
    }

    private static void Add(List<LogFile> files, string path, LogSource source)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > 0) {
            files.Add(new LogFile(info.FullName, source, info.LastWriteTime));
        }
    }
}
