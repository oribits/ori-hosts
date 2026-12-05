using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Io;

namespace OriHosts.Catalog;

/// <summary>Finds every startable project under the configured roots, and every repository's orihosts.json.</summary>
public static class CatalogScanner
{
    public static CatalogSnapshot Scan(UserConfig config)
    {
        IEnumerable<string> protectedPaths = config.Protected.Select(p => p.Path).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);
        var walker = new DirectoryWalker(config.SkipDirs, protectedPaths);
        var entries = new List<CatalogEntry>();
        var repoFiles = new List<string>();
        walker.Walk(
            config.Roots,
            dir => {
                if (File.Exists(Path.Combine(dir, ProjectReader.LaunchSettingsRelativePath))) {
                    entries.AddRange(ProjectReader.ProjectFilesIn(dir).Select(ProjectReader.Read));
                }

                string repoFile = Path.Combine(dir, RepoConfig.FileName);
                if (File.Exists(repoFile)) {
                    repoFiles.Add(repoFile);
                }

                return true;
            });

        return new CatalogSnapshot(DateTimeOffset.Now, Name(entries, config.Roots)) { RepoFiles = repoFiles, Roots = [.. config.Roots] };
    }

    /// <summary>
    /// Names each entry: the repository, or repository/host when it has several (the host's short name from
    /// orihosts.json, else its project); on a clash, the repository's path under its root takes the place of the
    /// repository name. A worktree copy is named after the main checkout's project, plus @tree.
    /// </summary>
    public static IReadOnlyList<CatalogEntry> Name(IReadOnlyList<CatalogEntry> entries, IReadOnlyList<string> roots)
    {
        var main = entries.Where(e => e.Worktree is null).ToList();
        var copies = entries.Where(e => e.Worktree is not null).ToList();
        IReadOnlyList<CatalogEntry> named = NameMain(main, roots);
        IEnumerable<CatalogEntry> all = named.Concat(copies.Select(c => c with { Name = WorktreeName(c, [.. named, .. copies]) }));
        return [.. all.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The one name of a worktree copy: &lt;main name&gt;@&lt;tree&gt;, where the main name is that of the same project in the
    /// main checkout among <paramref name="others"/>. Failing that, the name the main checkout would give it: its
    /// repository, or repository/host when the repository has several.
    /// </summary>
    public static string WorktreeName(CatalogEntry copy, IReadOnlyCollection<CatalogEntry> others)
    {
        string tree = copy.Worktree ?? throw new ArgumentException($"{copy.ProjectFile} is in no worktree.", nameof(copy));
        string? mainFile = WorktreeLocation.MapToMain(copy.ProjectFile);
        CatalogEntry? counterpart = mainFile is null ?
            null :
            others.FirstOrDefault(e => e.Worktree is null && e.Name.Length > 0 && PathUtil.SamePath(e.ProjectFile, mainFile));
        if (counterpart is not null) {
            return $"{counterpart.Name}@{tree}";
        }

        string repo = WorktreeLocation.TryParse(copy.ProjectFile, out string mainRepo, out _, out _) ? mainRepo : copy.Repo;
        int projects = others
            .Where(e => e.Worktree is null ?
                PathUtil.IsUnder(e.ProjectFile, repo) :
                e.Worktree == tree && PathUtil.SamePath(e.Repo, copy.Repo))
            .Select(e => WorktreeLocation.MapToMain(e.ProjectFile) ?? e.ProjectFile)
            .Append(mainFile ?? copy.ProjectFile)
            .Distinct(PathUtil.Comparer)
            .Count();
        return projects > 1 ? $"{copy.RepoName}/{copy.Settings?.Key ?? copy.Project}@{tree}" : $"{copy.RepoName}@{tree}";
    }

    private static List<CatalogEntry> NameMain(List<CatalogEntry> entries, IReadOnlyList<string> roots)
    {
        static string Label(CatalogEntry e) => e.Settings?.Key ?? e.Project;

        var named = new List<CatalogEntry>(entries.Count);
        foreach (IGrouping<string, CatalogEntry> group in entries.GroupBy(e => e.Repo, PathUtil.Comparer)) {
            bool several = group.Count() > 1;
            named.AddRange(group.Select(e => e with { Name = several ? $"{e.RepoName}/{Label(e)}" : e.RepoName }));
        }

        var clashes = named.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToHashSet(ReferenceEqualityComparer.Instance);

        return [.. named.Select(e => {
            if (!clashes.Contains(e)) {
                return e;
            }

            string? root = roots.FirstOrDefault(r => PathUtil.IsSameOrUnder(e.Repo, r));
            string relative = root is null ? e.Repo : Path.GetRelativePath(PathUtil.Normalize(root), e.Repo).Replace('\\', '/');
            return e with { Name = e.Name.Contains('/') ? $"{relative}/{Label(e)}" : relative };
        })];
    }
}
