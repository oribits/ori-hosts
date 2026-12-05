using System.Text.Json;
using System.Text.RegularExpressions;

namespace OriHosts.Config;

/// <summary>Reads, checks and writes a repository's orihosts.json.</summary>
public static partial class RepoConfigLoader
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex ValidKey();

    public const int MaxHealthTimeoutMs = 60_000;

    public static RepoConfig Load(string file) => Parse(File.ReadAllText(file), file);

    public static RepoConfig Parse(string json, string source)
    {
        RepoConfig? config;
        try {
            config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.RepoConfig);
        }
        catch (JsonException e) {
            string where = e.LineNumber is { } line ? $" (line {line + 1}, column {(e.BytePositionInLine ?? 0) + 1})" : "";
            string hint = MachineKeys.FirstOrDefault(k => e.Message.Contains($"'{k}'", StringComparison.Ordinal)) is { } key ?
                $" '{key}' is a machine-wide setting: it belongs in the user config ('orihosts config path --user'), not in a repository." :
                "";
            throw new ConfigException($"{source}{where}: {e.Message}{hint}", e);
        }

        if (config is null) {
            throw new ConfigException($"{source}: the file is empty.");
        }

        FillIn(config);
        IReadOnlyList<string> problems = Validate(config);
        if (problems.Count > 0) {
            throw new ConfigException($"{source}: {string.Join(" ", problems)}");
        }

        return config;
    }

    /// <summary>A key given as null reads as the key left out: an empty list or object, never a null to trip over.</summary>
    private static void FillIn(RepoConfig config)
    {
        config.Hosts = OrEmpty(config.Hosts);
        config.Groups = OrEmpty(config.Groups);
        foreach (string key in config.Hosts.Keys.ToList()) {
            RepoHost host = config.Hosts[key] ??= new RepoHost();
            host.Project ??= "";
            host.Env = OrEmpty(host.Env);
            host.DependsOn = host.DependsOn ?? [];
        }

        foreach (string group in config.Groups.Keys.ToList()) {
            config.Groups[group] ??= [];
        }

        if (config.Defaults is { } defaults) {
            defaults.Env = OrEmpty(defaults.Env);
        }
    }

    private static Dictionary<string, T> OrEmpty<T>(Dictionary<string, T>? map) => map ?? [];

    /// <summary>Settings a cloned repository must never be able to set for the machine.</summary>
    private static readonly string[] MachineKeys =
        ["roots", "skipDirs", "ignore", "protected", "instances", "ports", "dashboard", "start", "stop", "doctor"];

    public static IReadOnlyList<string> Validate(RepoConfig config)
    {
        var problems = new List<string>();
        if (config.Version > RepoConfig.CurrentVersion) {
            problems.Add(
                $"version {config.Version} is newer than this orihosts understands ({RepoConfig.CurrentVersion}); upgrade orihosts.");
        }
        else if (config.Version < 1) {
            problems.Add("version must be 1.");
        }

        CheckHealth(config.Defaults?.Health, "defaults", problems);
        foreach ((string? key, RepoHost? host) in config.Hosts) {
            if (!ValidKey().IsMatch(key)) {
                problems.Add($"host name '{key}' may hold only letters, digits, '.', '_' and '-', and must start with a letter or digit.");
            }

            if (string.IsNullOrWhiteSpace(host.Project)) {
                problems.Add($"host '{key}' needs a project.");
            }
            else if (Path.IsPathRooted(host.Project) || host.Project.Split('/', '\\').Contains("..")) {
                problems.Add($"host '{key}': the project must be a path inside the repository, relative to this file.");
            }

            CheckHealth(host.Health, $"host '{key}'", problems);
            foreach (string dependency in host.DependsOn) {
                if (!config.Hosts.ContainsKey(dependency)) {
                    problems.Add($"host '{key}' depends on '{dependency}', which is not a host in this file.");
                }
                else if (dependency == key) {
                    problems.Add($"host '{key}' depends on itself.");
                }
            }
        }

        foreach ((string? group, List<string>? members) in config.Groups) {
            if (config.Hosts.ContainsKey(group)) {
                problems.Add($"'{group}' is both a host and a group; rename one.");
            }

            problems.AddRange(members.Where(m => !config.Hosts.ContainsKey(m))
                .Select(m => $"group '{group}' names '{m}', which is not a host in this file."));
        }

        if (problems.Count == 0 && FindCycle(config) is { } cycle) {
            problems.Add($"hosts depend on each other in a circle: {string.Join(" → ", cycle)}.");
        }

        return problems;
    }

    private static void CheckHealth(RepoHealth? health, string owner, List<string> problems)
    {
        if (health is null) {
            return;
        }

        if (health.Type is not (null or RepoHealth.Http or RepoHealth.Process)) {
            problems.Add($"{owner}: health.type must be \"{RepoHealth.Http}\" or \"{RepoHealth.Process}\".");
        }

        if (health.Path is { } path && (!path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal))) {
            problems.Add($"{owner}: health.path must be a path on the host itself, starting with '/'.");
        }

        // Every list waits this long for a host that does not answer, so a repository may not ask for more than a minute.
        if (health.TimeoutMs is <= 0 or > MaxHealthTimeoutMs) {
            problems.Add($"{owner}: health.timeoutMs must be between 1 and {MaxHealthTimeoutMs}.");
        }
    }

    private static List<string>? FindCycle(RepoConfig config)
    {
        var done = new HashSet<string>();
        var path = new List<string>();

        List<string>? Visit(string key)
        {
            int at = path.IndexOf(key);
            if (at >= 0) {
                return [.. path[at..], key];
            }

            if (!done.Add(key)) {
                return null;
            }

            path.Add(key);
            foreach (string dependency in config.Hosts[key].DependsOn) {
                if (Visit(dependency) is { } cycle) {
                    return cycle;
                }
            }

            path.RemoveAt(path.Count - 1);
            return null;
        }

        return config.Hosts.Keys.Select(Visit).FirstOrDefault(c => c is not null);
    }

    public static string Serialize(RepoConfig config) =>
        JsonSerializer.Serialize(config, ConfigJsonContext.Default.RepoConfig);

    /// <summary>The nearest orihosts.json at or above a folder, or null.</summary>
    public static string? FindFrom(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent) {
            string file = Path.Combine(current.FullName, RepoConfig.FileName);
            if (File.Exists(file)) {
                return file;
            }
        }

        return null;
    }
}
