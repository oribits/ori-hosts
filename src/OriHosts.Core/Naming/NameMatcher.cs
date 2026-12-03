namespace OriHosts.Naming;

/// <summary>How a name typed on the command line picks hosts or projects.</summary>
public static class NameMatcher
{
    /// <summary>
    /// Exact, then prefix, then anywhere in the name; case does not matter. A name that is exactly a known host's
    /// picks only that host, its worktree copies (name@tree) and anything that belongs to it: "shop" never reaches
    /// "shop-prod".
    /// </summary>
    public static IReadOnlyList<T> Select<T>(
        IEnumerable<T> items,
        string name,
        Func<T, string> nameOf,
        IEnumerable<string>? known = null,
        Func<T, string?>? ownerOf = null)
    {
        var all = items.ToList();
        const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;

        if (known is not null && known.Contains(name, StringComparer.OrdinalIgnoreCase)) {
            return [.. all.Where(i =>
                string.Equals(nameOf(i), name, Ignore) ||
                nameOf(i).StartsWith(name + "@", Ignore) ||
                string.Equals(ownerOf?.Invoke(i), name, Ignore))];
        }

        Func<T, bool>[] tests =
        [
            i => string.Equals(nameOf(i), name, Ignore),
            i => nameOf(i).StartsWith(name, Ignore),
            i => nameOf(i).Contains(name, Ignore),
        ];

        foreach (Func<T, bool> test in tests) {
            var found = all.Where(test).ToList();
            if (found.Count > 0) {
                return found;
            }
        }

        return [];
    }
}
