namespace OriHosts.Io;

/// <summary>Walks folders with the skip rules shared by the catalog scan and the build-output cleaner.</summary>
public sealed class DirectoryWalker
{
    private readonly HashSet<string> _skipNames;
    private readonly IReadOnlyList<string> _excludedPaths;
    private readonly bool _skipDotFolders;

    public DirectoryWalker(IEnumerable<string> skipNames, IEnumerable<string> excludedPaths, bool skipDotFolders = true)
    {
        _skipNames = new HashSet<string>(skipNames, StringComparer.OrdinalIgnoreCase);
        _excludedPaths = [.. excludedPaths.Where(p => !string.IsNullOrWhiteSpace(p))];
        _skipDotFolders = skipDotFolders;
    }

    /// <summary>
    /// Every folder from the roots down, each root first. A folder the visitor answers false for is not descended into.
    /// </summary>
    public void Walk(IEnumerable<string> roots, Func<string, bool> visit)
    {
        var stack = new Stack<string>();
        foreach (string root in roots) {
            if (Directory.Exists(root)) {
                stack.Push(PathUtil.Normalize(root));
            }
        }

        while (stack.Count > 0) {
            string dir = stack.Pop();
            if (_excludedPaths.Any(x => PathUtil.IsSameOrUnder(dir, x))) {
                continue;
            }

            try {
                if (!visit(dir)) {
                    continue;
                }

                foreach (string sub in Directory.GetDirectories(dir)) {
                    string leaf = Path.GetFileName(sub);
                    if ((_skipDotFolders && leaf.StartsWith('.')) || _skipNames.Contains(leaf)) {
                        continue;
                    }

                    if (File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint)) {
                        continue;
                    }

                    stack.Push(sub);
                }
            }
            catch (UnauthorizedAccessException) {
                // A folder we may not read is not ours to manage.
            }
            catch (IOException) {
                // Removed or locked while walking.
            }
        }
    }
}
