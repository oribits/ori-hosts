using System.Text.RegularExpressions;
using OriHosts.Io;

namespace OriHosts.Discovery;

/// <summary>
/// Where a coding agent keeps its copies of a repository: &lt;repo&gt;\.claude\worktrees\&lt;tree&gt;\. A path in such a copy
/// has the same path in the main checkout, and the other way round. Paths are read without regard to case, as Windows
/// reads them.
/// </summary>
public static partial class WorktreeLocation
{
    [GeneratedRegex(@"^(?<repo>.+?)[\\/]\.claude[\\/]worktrees[\\/](?<tree>[^\\/]+)(?:[\\/](?<rest>.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>
    /// True when the path is in a worktree: the main checkout's folder, the tree's name, and the path within the tree
    /// ("" for the tree's own folder).
    /// </summary>
    public static bool TryParse(string path, out string repo, out string tree, out string rest)
    {
        Match match = string.IsNullOrEmpty(path) ? Match.Empty : Pattern().Match(path);
        if (!match.Success) {
            repo = tree = rest = "";
            return false;
        }

        repo = match.Groups["repo"].Value;
        tree = match.Groups["tree"].Value;
        rest = match.Groups["rest"].Value.TrimEnd('\\', '/');
        return true;
    }

    /// <summary>The worktree's own folder.</summary>
    public static string Root(string repo, string tree) => Path.Combine(repo, ".claude", "worktrees", tree);

    /// <summary>The same path in the main checkout; null when the path is in no worktree.</summary>
    public static string? MapToMain(string path) =>
        TryParse(path, out string repo, out _, out string rest) ? (rest.Length == 0 ? repo : Path.Combine(repo, rest)) : null;

    /// <summary>A path in the main checkout as it is in one of its worktrees.</summary>
    public static string MapToTree(string mainPath, string repo, string tree)
    {
        string relative = Path.GetRelativePath(PathUtil.Normalize(repo), PathUtil.Normalize(mainPath));
        return relative == "." ? Root(repo, tree) : Path.Combine(Root(repo, tree), relative);
    }
}
