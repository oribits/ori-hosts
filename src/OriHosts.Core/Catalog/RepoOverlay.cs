using OriHosts.Config;
using OriHosts.Io;

namespace OriHosts.Catalog;

/// <summary>
/// Lays every repository's orihosts.json over the scanned projects: a host in a file enriches the project the scan
/// found, or adds one the scan could not see (a worker with no launch settings).
/// </summary>
public static class RepoOverlay
{
    public static (IReadOnlyList<CatalogEntry> Entries, IReadOnlyList<RepoView> Repos) Apply(
        IReadOnlyList<CatalogEntry> scanned,
        IEnumerable<string> repoFiles,
        IReadOnlyList<string> roots)
    {
        var entries = scanned.ToList();
        var repos = new List<RepoView>();
        foreach (string? file in repoFiles.Distinct(PathUtil.Comparer).Where(File.Exists)) {
            string root = Path.GetDirectoryName(Path.GetFullPath(file))!;
            RepoConfig config;
            try {
                config = RepoConfigLoader.Load(file);
            }
            catch (ConfigException e) {
                repos.Add(new RepoView(file, root, null, [e.Message]));
                continue;
            }
            catch (IOException e) {
                repos.Add(new RepoView(file, root, null, [$"{file}: {e.Message}"]));
                continue;
            }

            var problems = new List<string>();
            foreach ((string? key, RepoHost? host) in config.Hosts) {
                string? projectFile = FindProject(root, host.Project);
                if (projectFile is null) {
                    problems.Add($"{file}: host '{key}': no project file at '{host.Project}'.");
                    continue;
                }

                HostSettings settings = Settings(key, host, config.Defaults, file);
                int at = entries.FindIndex(e => e.Settings is null && PathUtil.SamePath(e.ProjectFile, projectFile));
                if (at >= 0) {
                    entries[at] = entries[at] with { Settings = settings };
                }
                else {
                    entries.Add(ProjectReader.Read(projectFile) with { Settings = settings });
                }
            }

            repos.Add(new RepoView(file, root, config, problems));
        }

        return (CatalogScanner.Name(entries, roots), repos);
    }

    private static string? FindProject(string root, string project)
    {
        string path = Path.GetFullPath(Path.Combine(root, project));
        if (File.Exists(path)) {
            return path;
        }

        return Directory.Exists(path) ? ProjectReader.ProjectFilesIn(path).FirstOrDefault() : null;
    }

    private static HostSettings Settings(string key, RepoHost host, RepoDefaults? defaults, string file)
    {
        var env = new Dictionary<string, string>(defaults?.Env ?? []);
        foreach ((string? name, string? value) in host.Env) {
            env[name] = value;
        }

        string? type = host.Health?.Type ?? defaults?.Health?.Type;
        return new HostSettings {
            Key = key,
            ConfigFile = file,
            Profile = host.Profile,
            Watch = host.Watch,
            Env = env,
            ProcessHealth = type == RepoHealth.Process,
            HealthPath = host.Health?.Path ?? defaults?.Health?.Path,
            HealthTimeoutMs = host.Health?.TimeoutMs ?? defaults?.Health?.TimeoutMs,
            DependsOn = host.DependsOn,
            Ef = host.Ef,
        };
    }
}
