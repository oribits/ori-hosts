namespace OriHosts;

/// <summary>Where the tool keeps its files. Nothing is stored beside the binaries.</summary>
public sealed class AppPaths
{
    public const string HomeVariable = "ORIHOSTS_HOME";

    public AppPaths(string configDir, string stateDir, string logDir, string cacheDir)
    {
        ConfigDir = configDir;
        StateDir = stateDir;
        LogDir = logDir;
        CacheDir = cacheDir;
    }

    public string ConfigDir { get; }
    public string StateDir { get; }
    public string LogDir { get; }
    public string CacheDir { get; }

    public string UserConfigFile => Path.Combine(ConfigDir, "config.json");
    public string CatalogFile => Path.Combine(CacheDir, "catalog.json");

    /// <summary>All four folders under one home: used by ORIHOSTS_HOME and by tests.</summary>
    public static AppPaths UnderHome(string home) => new(
        Path.Combine(home, "config"),
        Path.Combine(home, "state"),
        Path.Combine(home, "logs"),
        Path.Combine(home, "cache"));

    public static AppPaths Resolve() => Resolve(Environment.GetEnvironmentVariable, OperatingSystem.IsWindows());

    public static AppPaths Resolve(Func<string, string?> env, bool windows)
    {
        string? home = env(HomeVariable);
        if (!string.IsNullOrWhiteSpace(home)) {
            return UnderHome(Path.GetFullPath(home));
        }

        if (windows) {
            string roaming = env("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = env("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string localHome = Path.Combine(local, "orihosts");
            return new AppPaths(
                Path.Combine(roaming, "orihosts"),
                Path.Combine(localHome, "state"),
                Path.Combine(localHome, "logs"),
                Path.Combine(localHome, "cache"));
        }

        string user = env("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string config = env("XDG_CONFIG_HOME") ?? Path.Combine(user, ".config");
        string state = env("XDG_STATE_HOME") ?? Path.Combine(user, ".local", "state");
        string cache = env("XDG_CACHE_HOME") ?? Path.Combine(user, ".cache");
        return new AppPaths(
            Path.Combine(config, "orihosts"),
            Path.Combine(state, "orihosts", "state"),
            Path.Combine(state, "orihosts", "logs"),
            Path.Combine(cache, "orihosts"));
    }
}
