namespace OriHosts.Io;

/// <summary>The one place that answers "is this path inside that folder".</summary>
public static class PathUtil
{
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="directory"/>.</summary>
    public static bool IsUnder(string path, string directory)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory)) {
            return false;
        }

        string full = Normalize(path);
        string dir = Normalize(directory);
        return full.Length > dir.Length &&
            full.StartsWith(dir, Comparison) &&
            (full[dir.Length] == Path.DirectorySeparatorChar || full[dir.Length] == Path.AltDirectorySeparatorChar);
    }

    /// <summary>True when the path is the directory itself or inside it.</summary>
    public static bool IsSameOrUnder(string path, string directory) =>
        SamePath(path, directory) || IsUnder(path, directory);

    public static bool SamePath(string a, string b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(Normalize(a), Normalize(b), Comparison);

    /// <summary>The nearest folder at or above <paramref name="directory"/> that holds a .git entry, or the folder itself.</summary>
    public static string FindRepoRoot(string directory)
    {
        var current = new DirectoryInfo(directory);
        while (current is not null) {
            string git = Path.Combine(current.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Normalize(directory);
    }
}
