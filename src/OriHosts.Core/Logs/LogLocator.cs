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

public sealed record LogFile(string Path, LogSource Source, DateTime LastWrite);

/// <summary>Finds the log files of a host: what the tool captured, and what the app writes itself.</summary>
public sealed class LogLocator
{
    private readonly string _logDirectory;

    public LogLocator(string logDirectory) => _logDirectory = logDirectory;

    public string CapturedLog(string name) => Path.Combine(_logDirectory, RunStateStore.IdFor(name) + ".log");

    public string CapturedErrorLog(string name) => Path.Combine(_logDirectory, RunStateStore.IdFor(name) + ".err.log");

    /// <summary>The non-empty log files of a host, captured ones first.</summary>
    public IReadOnlyList<LogFile> Find(string name, CatalogEntry? entry, RunningHost? host)
    {
        var files = new List<LogFile>();
        string logName = entry?.Name ?? name;
        Add(files, CapturedLog(logName), LogSource.Captured);
        Add(files, CapturedErrorLog(logName), LogSource.CapturedErrors);

        var folders = new List<string>();
        if (entry is not null) {
            folders.Add(Path.Combine(entry.ProjectDir, "App_Data", "logs"));
        }

        if (host?.Guard?.Path is { Length: > 0 } guarded) {
            folders.Add(Path.Combine(guarded, "App_Data", "logs"));
        }
        else if (host is not null && host.Kind != HostKind.Dev && Path.GetDirectoryName(host.App) is { } appFolder) {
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
