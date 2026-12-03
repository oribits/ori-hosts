using System.Text.Json;

namespace OriHosts.Config;

/// <summary>Turns the PowerShell module's hosts.json into a user config.</summary>
public static class HostsJsonImporter
{
    private static readonly JsonDocumentOptions Options = new() {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static UserConfig Import(string json, string source)
    {
        JsonDocument document;
        try {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException e) {
            throw new ConfigException($"{source}: {e.Message}", e);
        }

        using (document) {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) {
                throw new ConfigException($"{source}: expected a JSON object.");
            }

            var config = new UserConfig();
            foreach (JsonProperty property in root.EnumerateObject()) {
                // Keys starting with '$' were comments in the old file.
                if (property.Name.StartsWith('$')) {
                    continue;
                }

                JsonElement value = property.Value;
                switch (property.Name) {
                    case "roots": config.Roots = Strings(value); break;
                    case "skipDirs": config.SkipDirs = Strings(value); break;
                    case "ignore": config.Ignore = Strings(value); break;
                    case "healthTimeoutMs": config.Health.TimeoutMs = value.GetInt32(); break;
                    case "startTimeoutSec": config.Start.TimeoutSec = value.GetInt32(); break;
                    case "protected": config.Protected = [.. value.EnumerateArray().Select(Protected)]; break;
                    case "instances": config.Instances = [.. value.EnumerateArray().Select(Instance)]; break;
                    default: throw new ConfigException($"{source}: unknown key '{property.Name}'.");
                }
            }

            IReadOnlyList<string> problems = UserConfigLoader.Validate(config);
            if (problems.Count > 0) {
                throw new ConfigException($"{source}: {string.Join(" ", problems)}");
            }

            return config;
        }
    }

    private static ProtectedHostConfig Protected(JsonElement e)
    {
        var host = new ProtectedHostConfig {
            Name = Text(e, "name") ?? "",
            Path = Text(e, "path"),
            Note = Text(e, "note"),
        };
        if (e.TryGetProperty("ports", out JsonElement ports)) {
            host.Ports = [.. ports.EnumerateArray().Select(p => p.GetInt32())];
        }

        if (e.TryGetProperty("urls", out JsonElement urls)) {
            host.Urls = Strings(urls);
        }

        if (e.TryGetProperty("start", out JsonElement start) && start.ValueKind == JsonValueKind.Object) {
            host.Start = new ProtectedStartConfig { Exe = Text(start, "exe") ?? "" };
            if (start.TryGetProperty("env", out JsonElement env) && env.ValueKind == JsonValueKind.Object) {
                foreach (JsonProperty variable in env.EnumerateObject()) {
                    host.Start.Env[variable.Name] = variable.Value.ToString();
                }
            }
        }

        // The old "database" key meant: every Orchard tenant must be on this database before the host may start.
        if (Text(e, "database") is { Length: > 0 } database) {
            host.Guards.Add(new GuardConfig { Type = UserConfigLoader.OrchardTenantsGuard, Database = database });
        }

        return host;
    }

    private static InstanceConfig Instance(JsonElement e)
    {
        var instance = new InstanceConfig { Name = Text(e, "name") ?? "", Project = Text(e, "project"), Note = Text(e, "note") };
        if (e.TryGetProperty("ports", out JsonElement ports)) {
            instance.Ports = [.. ports.EnumerateArray().Select(p => p.GetInt32())];
        }

        return instance;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string> Strings(JsonElement e) =>
        [.. e.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!)];
}
