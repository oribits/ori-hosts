using System.IO.Enumeration;
using System.Text.RegularExpressions;
using OriHosts.Discovery;
using OriHosts.Io;
using OriHosts.Launch;
using OriHosts.State;

namespace OriHosts.Lifecycle;

/// <summary>
/// Finds a source file saved after a time in the folders <c>dotnet watch</c> watches for a project: its own folder and
/// those of the projects it references, as their project files name them. A source file is one a build or hot reload
/// takes the app's code from, by its extension (<see cref="SourceExtensions"/>): code, Razor, styles and scripts,
/// resources, project and MSBuild files. Watch on SDK 11.0.100 reacts to any file in those folders, a log or a
/// database the app writes as much as a .cs; older SDKs watch only the project's items. Neither changes what the app
/// runs unless it is a source file, and an app may write its own files there all the time: those never count.
/// Skipped too: bin, obj, App_Data, node_modules, bower_components, jspm_packages and dot-folders, dot-files, and a
/// file whose time is ahead of the clock. A look stops at the first file found, and after <see cref="MaxEntries"/>
/// entries.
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

    private const string Sources =
        ".cs .vb .fs .fsi .razor .cshtml .vbhtml .css .scss .sass .less .js .mjs .cjs .ts .tsx .jsx .html .htm .resx .xaml " +
        ".csproj .vbproj .fsproj .props .targets";

    /// <summary>The extensions of the files that count as a save of the app's code.</summary>
    public static readonly IReadOnlySet<string> SourceExtensions =
        new HashSet<string>(Sources.Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>How far ahead of the clock a file's time may be and still count (a file system that rounds it up).</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);

    private static readonly string[] SkippedFolders = ["bin", "obj", "App_Data", "node_modules", "bower_components", "jspm_packages"];

    // Without backtracking: a project file with many unclosed tags is read in time in proportion to its length.
    [GeneratedRegex(
        """<ProjectReference\s[^>]*?Include\s*=\s*"([^"]+)"|<ProjectReference\s[^>]*?Include\s*=\s*'([^']+)'""",
        RegexOptions.NonBacktracking)]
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
    /// The first source file in the folders last written after <paramref name="since"/> and not ahead of
    /// <paramref name="now"/> (the clock when not given); null when there is none, and when the look ran past
    /// <paramref name="maxEntries"/> entries first.
    /// </summary>
    public static string? NewerThan(
        IEnumerable<string> folders,
        DateTimeOffset since,
        int maxEntries = MaxEntries,
        DateTimeOffset? now = null)
    {
        DateTimeOffset latest = (now ?? DateTimeOffset.UtcNow) + ClockTolerance;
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
                (!entry.IsDirectory &&
                    entry.FileName is not ['.', ..] &&
                    entry.LastWriteTimeUtc > since &&
                    entry.LastWriteTimeUtc <= latest &&
                    SourceExtensions.Contains(Path.GetExtension(entry.FileName).ToString()));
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

    /// <summary>The time of the last change watch has taken in for a run: when its last rebuild began, else when it started.</summary>
    public static DateTimeOffset TakenIn(RunState run) => run.RebuildAt ?? run.Started;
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

    /// <summary>The file saved after the last change watch took in, which it did not react to in time; null if none.</summary>
    public string? NotTakenIn { get; private set; }

    /// <summary>
    /// True while the host should not be taken as it is yet: it is settled, a file was saved after the last change
    /// watch took in, and watch still has time to react. <paramref name="now"/> is the time into the wait.
    /// <para>
    /// Only a run whose record keeps the watch phase is looked at: a supervisor that keeps no phase (orihosts 0.1.0)
    /// keeps no time of the last rebuild either, and its host is waited for as it always was, with no look at the files.
    /// </para>
    /// </summary>
    public bool Hold(RunningHost host, TimeSpan now)
    {
        if (host.Run is not { Watch: true, Phase: not null, Project: { } project } run || !Settled(host)) {
            _since = null;
            NotTakenIn = null;   // watch is at work: whatever it did not react to before, it may take in now
            return false;
        }

        if (NotTakenIn is not null) {
            return false;
        }

        _folders ??= SourceChanges.Folders(project);
        string? newer = SourceChanges.NewerThan(_folders, SourceChanges.TakenIn(run));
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
