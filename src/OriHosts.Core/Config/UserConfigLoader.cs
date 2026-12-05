using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OriHosts.Net;

namespace OriHosts.Config;

/// <summary>A configuration file that cannot be used, with where and why.</summary>
public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }

    public ConfigException(string message, Exception inner) : base(message, inner) { }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(UserConfig))]
[JsonSerializable(typeof(RepoConfig))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;

/// <summary>Reads, checks and writes the user-level config file.</summary>
public static class UserConfigLoader
{
    public const string OrchardTenantsGuard = "orchard-tenants";

    /// <summary>The config from the file, or the built-in defaults when there is no file.</summary>
    public static UserConfig Load(string file)
    {
        if (!File.Exists(file)) {
            return new UserConfig();
        }

        return Parse(File.ReadAllText(file), file);
    }

    public static UserConfig Parse(string json, string source)
    {
        UserConfig? config;
        try {
            config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.UserConfig);
        }
        catch (JsonException e) {
            string where = e.LineNumber is { } line ? $" (line {line + 1}, column {(e.BytePositionInLine ?? 0) + 1})" : "";
            throw new ConfigException($"{source}{where}: {e.Message}", e);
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

    /// <summary>A key given as null reads as the key left out: its default, never a null to trip over.</summary>
    private static void FillIn(UserConfig config)
    {
        config.Roots = config.Roots ?? [];
        config.SkipDirs = config.SkipDirs ?? [];
        config.Ignore = config.Ignore ?? [];
        config.Ports = config.Ports ?? new PortsConfig();
        config.Health = config.Health ?? new HealthConfig();
        config.Start = config.Start ?? new StartConfig();
        config.Stop = config.Stop ?? new StopConfig();
        config.Doctor = config.Doctor ?? new DoctorConfig();
        config.Dashboard = config.Dashboard ?? new DashboardConfig();
        config.Protected = [.. (config.Protected ?? []).Select(p => p ?? new ProtectedHostConfig())];
        config.Instances = [.. (config.Instances ?? []).Select(i => i ?? new InstanceConfig())];
        foreach (ProtectedHostConfig guard in config.Protected) {
            guard.Name = guard.Name ?? "";
            guard.Ports = guard.Ports ?? [];
            guard.Urls = guard.Urls ?? [];
            guard.Guards = [.. (guard.Guards ?? []).Select(g => g ?? new GuardConfig())];
            if (guard.Start is { } start) {
                start.Exe = start.Exe ?? "";
                start.Env = start.Env ?? [];
            }
        }

        foreach (InstanceConfig instance in config.Instances) {
            instance.Name = instance.Name ?? "";
            instance.Ports = instance.Ports ?? [];
        }
    }

    public static IReadOnlyList<string> Validate(UserConfig config)
    {
        var problems = new List<string>();
        if (config.Version > UserConfig.CurrentVersion) {
            problems.Add(
                $"version {config.Version} is newer than this orihosts understands ({UserConfig.CurrentVersion}); upgrade orihosts.");
        }
        else if (config.Version < 1) {
            problems.Add("version must be 1.");
        }

        foreach (string pattern in config.Ignore) {
            try {
                _ = new Regex(pattern);
            }
            catch (ArgumentException e) {
                problems.Add($"ignore pattern '{pattern}' is not a valid regular expression: {e.Message}");
            }
        }

        if (config.Health.TimeoutMs < 1) {
            problems.Add("health.timeoutMs must be more than 0.");
        }

        if (config.Ports.BlockSize < 1 || config.Ports.From < 1 || config.Ports.From > 65535) {
            problems.Add("ports.from must be a port number and ports.blockSize at least 1.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProtectedHostConfig guard in config.Protected) {
            if (string.IsNullOrWhiteSpace(guard.Name)) {
                problems.Add("every protected host needs a name.");
                continue;
            }

            if (!names.Add(guard.Name)) {
                problems.Add($"the name '{guard.Name}' is used twice.");
            }

            if (string.IsNullOrWhiteSpace(guard.Path) && guard.Ports.Count == 0) {
                problems.Add($"protected host '{guard.Name}' needs a path or ports to be recognised by.");
            }

            foreach (string? url in guard.Urls.Where(u => !UrlPorts.IsLoopback(u))) {
                problems.Add($"protected host '{guard.Name}': '{url}' is not a localhost address.");
            }

            foreach (GuardConfig check in guard.Guards) {
                if (check.Type != OrchardTenantsGuard) {
                    problems.Add($"protected host '{guard.Name}': unknown guard type '{check.Type}' (known: {OrchardTenantsGuard}).");
                }
                else if (string.IsNullOrWhiteSpace(check.Database)) {
                    problems.Add($"protected host '{guard.Name}': the {OrchardTenantsGuard} guard needs a database.");
                }
            }
        }

        foreach (InstanceConfig instance in config.Instances) {
            if (string.IsNullOrWhiteSpace(instance.Name)) {
                problems.Add("every instance needs a name.");
            }
            else if (!names.Add(instance.Name)) {
                problems.Add($"the name '{instance.Name}' is used twice.");
            }

            if (instance.Ports.Count == 0) {
                problems.Add($"instance '{instance.Name}' needs at least one port to be recognised by.");
            }
        }

        return problems;
    }

    public static string Serialize(UserConfig config) =>
        JsonSerializer.Serialize(config, ConfigJsonContext.Default.UserConfig);

    public static void Save(UserConfig config, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Serialize(config) + Environment.NewLine);
    }
}
