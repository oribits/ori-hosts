using OriHosts.Config;

namespace OriHosts.Groups;

/// <summary>Works out which hosts of a repository file 'up' and 'down' act on, and in what order.</summary>
public static class GroupPlanner
{
    /// <summary>True when the word is a host or a group in the file.</summary>
    public static bool Knows(RepoConfig config, string target) =>
        Find(config.Hosts.Keys, target) is not null || Find(config.Groups.Keys, target) is not null;

    /// <summary>
    /// The hosts to start, each after everything it depends on. No targets means every host. A dependency comes
    /// along even when it was not named.
    /// </summary>
    public static IReadOnlyList<string> Up(RepoConfig config, IReadOnlyList<string> targets)
    {
        var order = new List<string>();
        var seen = new HashSet<string>();

        void Visit(string key)
        {
            if (!seen.Add(key)) {
                return;
            }

            foreach (string dependency in config.Hosts[key].DependsOn) {
                Visit(dependency);
            }

            order.Add(key);
        }

        foreach (string key in Expand(config, targets)) {
            Visit(key);
        }

        return order;
    }

    /// <summary>
    /// The hosts to stop: those named and no others, each before anything it depends on. No targets means every host.
    /// </summary>
    public static IReadOnlyList<string> Down(RepoConfig config, IReadOnlyList<string> targets)
    {
        var wanted = Expand(config, targets).ToHashSet();
        return [.. Up(config, []).Where(wanted.Contains).Reverse()];
    }

    /// <summary>
    /// The hosts named (groups opened up) and no others, in the order up starts them: what 'wait' waits for. No targets
    /// means every host.
    /// </summary>
    public static IReadOnlyList<string> Named(RepoConfig config, IReadOnlyList<string> targets)
    {
        var wanted = Expand(config, targets).ToHashSet();
        return [.. Up(config, []).Where(wanted.Contains)];
    }

    private static List<string> Expand(RepoConfig config, IReadOnlyList<string> targets)
    {
        if (targets.Count == 0) {
            return [.. config.Hosts.Keys];
        }

        var keys = new List<string>();
        foreach (string target in targets) {
            if (Find(config.Groups.Keys, target) is { } group) {
                keys.AddRange(config.Groups[group]);
            }
            else if (Find(config.Hosts.Keys, target) is { } host) {
                keys.Add(host);
            }
            else {
                IEnumerable<string> known = config.Groups.Keys.Concat(config.Hosts.Keys);
                throw new HostNotFoundException(
                    $"'{target}' is not a host or a group in this repository's {RepoConfig.FileName}. " +
                    $"It has: {string.Join(", ", known)}.");
            }
        }

        return [.. keys.Distinct()];
    }

    private static string? Find(IEnumerable<string> keys, string word) =>
        keys.FirstOrDefault(k => string.Equals(k, word, StringComparison.OrdinalIgnoreCase));
}
