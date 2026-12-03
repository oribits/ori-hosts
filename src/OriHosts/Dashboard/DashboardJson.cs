using System.Text.Json.Serialization;
using OriHosts.Cli;
using OriHosts.Doctor;

namespace OriHosts.Dashboard;

/// <summary>A project that can be started, as the dashboard shows it.</summary>
public sealed record CatalogItemJson(
    string Name,
    string Project,
    string Framework,
    IReadOnlyList<int> Ports,
    IReadOnlyList<string> Profiles,
    string? Key,
    string? RepoFile,
    bool Running,
    bool Protected);

public sealed record RepoJson(
    string File,
    string Root,
    IReadOnlyList<string> Hosts,
    IReadOnlyDictionary<string, List<string>> Groups,
    IReadOnlyList<string> Problems);

/// <summary>One line of what the dashboard did or was told, newest last.</summary>
public sealed record ActivityJson(DateTime At, string Level, string Message);

/// <summary>Everything the hosts page shows, sent whole each time.</summary>
public sealed record StateJson(
    DateTime At,
    IReadOnlyList<HostJson> Hosts,
    IReadOnlyList<CatalogItemJson> Catalog,
    IReadOnlyList<RepoJson> Repos,
    IReadOnlyList<ActivityJson> Activity,
    DateTimeOffset? ScannedAt,
    bool AllowForce);

public sealed record VersionJson(string Version);

public sealed record ListenerJson(int Port, string Address, int Pid, string Process, string? Host, bool Exposed);

public sealed record LogJson(string? File, IReadOnlyList<string> Lines);

public sealed record ConfigFileJson(string File, bool Exists, string? Text, IReadOnlyList<string> Problems);

public sealed record ConfigJson(ConfigFileJson User, IReadOnlyList<ConfigFileJson> Repos);

public sealed record MessageJson(string Message);

public sealed record ErrorJson(string Error);

public sealed record StartRequest(string? Name, string? Profile, bool? Watch, bool Force);

public sealed record StopRequest(bool Now, bool Force);

public sealed record RepoRequest(string? File, List<string>? Targets);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(StateJson))]
[JsonSerializable(typeof(HostJson))]
[JsonSerializable(typeof(IReadOnlyList<HostJson>))]
[JsonSerializable(typeof(IReadOnlyList<CatalogItemJson>))]
[JsonSerializable(typeof(IReadOnlyList<Finding>))]
[JsonSerializable(typeof(IReadOnlyList<ListenerJson>))]
[JsonSerializable(typeof(VersionJson))]
[JsonSerializable(typeof(LogJson))]
[JsonSerializable(typeof(ConfigJson))]
[JsonSerializable(typeof(MessageJson))]
[JsonSerializable(typeof(ErrorJson))]
[JsonSerializable(typeof(StartRequest))]
[JsonSerializable(typeof(StopRequest))]
[JsonSerializable(typeof(RepoRequest))]
[JsonSerializable(typeof(string))]
internal sealed partial class DashboardJsonContext : JsonSerializerContext;
