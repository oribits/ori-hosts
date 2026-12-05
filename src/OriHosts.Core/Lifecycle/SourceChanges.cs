using System.IO.Enumeration;
using System.Text.RegularExpressions;
using OriHosts.Discovery;
using OriHosts.Io;
using OriHosts.Launch;
using OriHosts.Logs;
using OriHosts.State;

namespace OriHosts.Lifecycle;

/// <summary>
/// Finds a file saved after a time in the folders <c>dotnet watch</c> watches for a project: its own folder and those
/// of the projects it references, as their project files name them. Watch (SDK 11.0.100) reacts to a save of any item
/// of the project, a .txt or .md as much as a .cs, so every file counts except those in bin, obj, node_modules and
/// dot-folders, and dot-files. A look stops at the first file found, and after <see cref="MaxEntries"/> entries.
/// </summary>
public static partial class SourceChanges
{
    /// <summary>
    /// How long watch gets to react to a save before the save counts as one it will not react to. Measured on SDK
    /// 11.0.100: it writes its line 15 to 70 ms after a save while the app runs, and about 350 ms after it when the
    /// last build failed; this is many times that.
    /// </summary>
    public static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(3);

    /// <summary>The most files and folders one look visits: a folder larger than that is not looked through to its end.</summary>
    public const int MaxEntries = 50_000;

    /// <summary>The most projects followed through their references.</summary>
    private const int MaxProjects = 64;

    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules"];

    [GeneratedRegex("""<ProjectReference\s[^>]*?Include\s*=\s*"([^"]+)"|<ProjectReference\s[^>]*?Include\s*=\s*'([^']+)'""")]
    private static partial Regex ProjectReference();

    /// <summary>
    /// The folders to look in for a project: its own, then those of the projects it references, directly or through
    /// another, read from the project files (a reference built from MSBuild properties is not followed). A folder
    /// inside another one in the list is left out.
    /// </summary>
    public static IReadOnlyList<string> Folders(string projectFile)
    {
        var projects = new List<string> { Path.GetFullPath(projectFile) };
        for (int at = 0; at < projects.Count && projects.Count < MaxProjects; at++) {
            foreach (string reference in References(projects[at])) {
                if (!projects.Any(p => PathUtil.SamePath(p, reference))) {
                    projects.Add(reference);
                }
            }
        }

        var folders = new List<string>();
        foreach (string folder in projects.Select(p => Path.GetDirectoryName(p)!).OrderBy(f => f.Length)) {
            if (!folders.Any(f => PathUtil.IsSameOrUnder(folder, f))) {
                folders.Add(folder);
            }
        }

        return folders;
    }

    private static List<string> References(string projectFile)
    {
        string text;
        try {
            text = File.ReadAllText(projectFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return [];
        }

        string directory = Path.GetDirectoryName(projectFile)!;
        return ProjectReference().Matches(text)
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim())
            .Where(include => !include.Contains("$(", StringComparison.Ordinal))
            .Select(include => Path.GetFullPath(Path.Combine(directory, include.Replace('\\', Path.DirectorySeparatorChar))))
            .Where(File.Exists)
            .ToList();
    }

    /// <summary>
    /// The first file in the folders last written after <paramref name="since"/>; null when there is none, and when
    /// the look ran past <paramref name="maxEntries"/> entries first.
    /// </summary>
    public static string? NewerThan(IEnumerable<string> folders, DateTimeOffset since, int maxEntries = MaxEntries)
    {
        var options = new EnumerationOptions {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        int visited = 0;
        foreach (string folder in folders.Where(Directory.Exists)) {
            var entries = new FileSystemEnumerable<(string? Path, bool Newer)>(
                folder,
                (ref entry) => (entry.ToFullPath(), !entry.IsDirectory),
                options);
            entries.ShouldRecursePredicate = (ref entry) => !Skipped(entry.FileName);

            // Only what ends the look comes out: a newer file, or the entry one past the limit.
            entries.ShouldIncludePredicate = (ref entry) =>
                ++visited > maxEntries ||
                (!entry.IsDirectory && entry.FileName is not ['.', ..] && entry.LastWriteTimeUtc > since);
            foreach ((string? path, bool newer) in entries) {
                return visited > maxEntries ? null : newer ? path : null;
            }
        }

        return null;
    }

    private static bool Skipped(ReadOnlySpan<char> folder)
    {
        if (folder is ['.', ..]) {
            return true;
        }

        foreach (string skipped in SkippedFolders) {
            if (folder.Equals(skipped, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The time of the last change watch has taken in for a run: when its last rebuild began, else when it started. A
    /// record without the rebuild's time (from an older supervisor) has it read from the log's last rebuild mark.
    /// </summary>
    public static DateTimeOffset TakenIn(RunState run, bool readLog)
    {
        if (run.RebuildAt is { } rebuild) {
            return rebuild;
        }

        DateTimeOffset? marked = readLog ? LogTailer.MarkerTime(run.Log, LogMarker.Rebuild) : null;
        return marked > run.Started ? marked.Value : run.Started;
    }
}

/// <summary>
/// Over one wait for a host under dotnet watch: whether a file was saved after the last change watch took in, and so
/// whether what the host does now may be from before it. Watch gets <see cref="SourceChanges.NoticeTime"/> to react,
/// counted from when the wait first saw the host settled (running, or stopped by a failed build) with such a file;
/// after that the wait goes on without it and keeps the file in <see cref="NotTakenIn"/>. Not thread-safe.
/// </summary>
public sealed class UnseenChanges
{
    private IReadOnlyList<string>? _folders;
    private TimeSpan? _since;
    private DateTimeOffset? _logged;

    /// <summary>The file saved after the last change watch took in, which it did not react to in time; null if none.</summary>
    public string? NotTakenIn { get; private set; }

    /// <summary>
    /// True while the host should not be taken as it is yet: it is settled, a file was saved after the last change
    /// watch took in, and watch still has time to react. <paramref name="now"/> is the time into the wait.
    /// </summary>
    public bool Hold(RunningHost host, TimeSpan now)
    {
        if (host.Run is not { Watch: true, Project: { } project } run || !Settled(host)) {
            _since = null;
            NotTakenIn = null;   // watch is at work: whatever it did not react to before, it may take in now
            return false;
        }

        if (NotTakenIn is not null) {
            return false;
        }

        _folders ??= SourceChanges.Folders(project);
        string? newer = SourceChanges.NewerThan(_folders, SourceChanges.TakenIn(run, readLog: false));
        if (newer is not null && run.RebuildAt is null) {
            // No rebuild time in the record: an older supervisor's, or no rebuild yet. The log's mark says which,
            // read once for the wait.
            _logged ??= SourceChanges.TakenIn(run, readLog: true);
            newer = SourceChanges.NewerThan(_folders, _logged.Value);
        }

        if (newer is null) {
            _since = null;
            return false;
        }

        _since ??= now;
        if (now - _since.Value < SourceChanges.NoticeTime) {
            return true;
        }

        NotTakenIn = newer;
        return false;
    }

    /// <summary>Whether watch has settled: the app runs the last change, or a failed build or an ended app waits for one.</summary>
    private static bool Settled(RunningHost host) =>
        host.LastBuildFailed ||
        host.WatchPhase is WatchPhase.BuildFailed or WatchPhase.Waiting ||
        (host.WatchPhase is WatchPhase.Running && !host.Pending);
}
