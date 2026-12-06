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

/// <summary>
/// One line of what the dashboard did or was told, newest last. A host that did not start brings the log that says
/// why and its last lines.
/// </summary>
public sealed record ActivityJson(DateTime At, string Level, string Message, string? Log = null, IReadOnlyList<string>? Lines = null);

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

/// <summary>A port listened on. DotNet: a host, the dotnet muxer (watch's browser refresh, the SDK), a .NET app, or IIS Express.</summary>
public sealed record ListenerJson(int Port, string Address, int Pid, string Process, string? Host, bool Exposed, bool DotNet);

/// <summary>A host's log: the file shown, its last lines, and which kinds of log the host has (output, errors, app).</summary>
public sealed record LogJson(string? File, IReadOnlyList<string> Lines, IReadOnlyList<string> Sources);

/// <summary>A catalog project with what 'orihosts info' tells about it.</summary>
public sealed record ProjectJson(
    string Name,
    string Project,
    string Framework,
    string Repo,
    GitJson? Git,
    IReadOnlyList<ProfileJson> Profiles,
    IReadOnlyList<int> Ports,
    IReadOnlyList<DatabaseJson> Databases,
    IReadOnlyList<LogFileJson> Logs,
    string? Key,
    string? RepoFile,
    IReadOnlyList<int> RunningPids,
    bool Protected);

public sealed record GitJson(string Branch, int Changes, string Last);

public sealed record ProfileJson(string Name, IReadOnlyList<string> Urls, string? Environment);

public sealed record DatabaseJson(string Tenant, string? Provider, string Database);

public sealed record LogFileJson(string Path, string Source, DateTime LastWrite);

/// <summary>A free block of ports for a new project, as 'orihosts newport' gives it.</summary>
public sealed record PortBlockJson(int First, int Last, string HttpUrl, string HttpsUrl, string ApplicationUrl);

public sealed record ConfigFileJson(string File, bool Exists, string? Text, IReadOnlyList<string> Problems);

public sealed record ConfigJson(ConfigFileJson User, IReadOnlyList<ConfigFileJson> Repos);

public sealed record MessageJson(string Message);

public sealed record ErrorJson(string Error);

public sealed record StartRequest(string? Name, string? Profile, bool? Watch, bool Force);

/// <param name="Now">End it at once.</param>
/// <param name="Force">Act on a protected host (needs dashboard.allowForce).</param>
/// <param name="Name">The host the page showed for this pid; when the pid is now another host, nothing is done.</param>
public sealed record StopRequest(bool Now, bool Force, string? Name = null);

public sealed record StopAllRequest(bool Force);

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
[JsonSerializable(typeof(StopAllRequest))]
[JsonSerializable(typeof(ProjectJson))]
[JsonSerializable(typeof(IReadOnlyList<PortBlockJson>))]
[JsonSerializable(typeof(string))]
internal sealed partial class DashboardJsonContext : JsonSerializerContext;
