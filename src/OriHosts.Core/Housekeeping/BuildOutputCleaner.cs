using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Io;
using OriHosts.Lifecycle;

namespace OriHosts.Housekeeping;

public sealed record CleanTarget(string Path, long Bytes);

public sealed record KeptFolder(string Path, string HostName, int Pid);

public sealed record CleanPlan(string Root, IReadOnlyList<CleanTarget> Targets, IReadOnlyList<KeptFolder> Kept)
{
    public long TotalBytes => Targets.Sum(t => t.Bytes);
}

/// <summary>
/// Deletes the bin and obj folders of the .NET projects under a folder. Only bin/obj beside a project file go;
/// a folder a running host runs from, and the protected paths, are left alone.
/// </summary>
public static class BuildOutputCleaner
{
    private static readonly string[] NeverEntered = [".git", "node_modules", ".vs"];
    private static readonly string[] Output = ["bin", "obj"];

    public static CleanPlan Plan(string path, UserConfig config, IReadOnlyList<RunningHost> hosts, bool force)
    {
        string root = PathUtil.Normalize(path);
        if (!Directory.Exists(root)) {
            throw new DirectoryNotFoundException($"{root} is not a folder.");
        }

        List<string> guards = force ?
            [] :
            config.Protected
                .Select(p => p.Path)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .ToList();
        if (guards.Any(g => PathUtil.IsSameOrUnder(root, g))) {
            throw new HostRefusedException($"{root} is protected: add --force to clean it anyway.");
        }

        var targets = new List<CleanTarget>();
        var kept = new List<KeptFolder>();

        // bin and obj are judged here and never walked into; dot-folders other than the three above may hold projects.
        var walker = new DirectoryWalker(NeverEntered.Concat(Output), guards, skipDotFolders: false);
        walker.Walk(
            [root],
            dir => {
                // Only beside a .NET project file: a bin folder next to another kind of project can hold source.
                if (ProjectReader.ProjectFilesIn(dir).Count == 0) {
                    return true;
                }

                foreach (string? output in Output.Select(name => Path.Combine(dir, name)).Where(Directory.Exists)) {
                    if (File.GetAttributes(output).HasFlag(FileAttributes.ReparsePoint)) {
                        continue;
                    }

                    // A host still building (pending) writes to its project's own bin and obj.
                    if (hosts.FirstOrDefault(h => PathUtil.IsUnder(h.App, output) ||
                        (h.Pending && h.Entry is not null && PathUtil.SamePath(h.Entry.ProjectDir, dir))) is { } busy) {
                        kept.Add(new KeptFolder(output, busy.Name, busy.Pid));
                    }
                    else {
                        targets.Add(new CleanTarget(output, SizeOf(output)));
                    }
                }

                return true;
            });

        return new CleanPlan(root, [.. targets.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)], kept);
    }

    /// <summary>Deletes one folder. Null on success, or why it could not be deleted.</summary>
    public static string? Delete(CleanTarget target)
    {
        try {
            Directory.Delete(target.Path, recursive: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return e.Message;
        }
    }

    private static long SizeOf(string folder)
    {
        try {
            var options = new EnumerationOptions {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            return new DirectoryInfo(folder)
                .EnumerateFiles("*", options)
                .Sum(f => f.Length);
        }
        catch (IOException) {
            return 0;
        }
    }
}
