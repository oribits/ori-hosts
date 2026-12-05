using OriHosts.Config;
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
    /// repository name.
    /// </summary>
    public static IReadOnlyList<CatalogEntry> Name(IReadOnlyList<CatalogEntry> entries, IReadOnlyList<string> roots)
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

        IEnumerable<CatalogEntry> result = named.Select(e => {
            if (!clashes.Contains(e)) {
                return e;
            }

            string? root = roots.FirstOrDefault(r => PathUtil.IsSameOrUnder(e.Repo, r));
            string relative = root is null ? e.Repo : Path.GetRelativePath(PathUtil.Normalize(root), e.Repo).Replace('\\', '/');
            return e with { Name = e.Name.Contains('/') ? $"{relative}/{Label(e)}" : relative };
        });

        return [.. result.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
