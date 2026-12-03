using System.Text.Json;
using System.Text.Json.Serialization;
using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Doctor;
using OriHosts.Ports;

namespace OriHosts.Cli;

/// <summary>A running host as other programs see it. Every text field is already redacted.</summary>
public sealed record HostJson(
    string Name,
    int Pid,
    string Kind,
    string Status,
    string? Url,
    IReadOnlyList<string> Urls,
    IReadOnlyList<int> Ports,
    bool Exposed,
    bool Protected,
    bool Listed,
    string? Profile,
    string? Project,
    string App,
    string Launcher,
    int? LauncherPid,
    DateTime? Started,
    long MemoryMb,
    int Threads,
    HealthResult? Health,
    string CommandLine)
{
    public static HostJson From(RunningHost h) => new(
        h.Name,
        h.Pid,
        Render.KindName(h.Kind),
        Render.StatusName(h.Status),
        h.Url,
        h.Urls,
        h.Ports,
        h.Exposed,
        h.Protected,
        h.Listed,
        h.Profile,
        h.Entry?.ProjectFile,
        h.App,
        h.Launcher.Kind,
        h.Launcher.Pid,
        h.Started,
        h.MemoryMb,
        h.Threads,
        h.Health,
        h.CommandLine.Value);
}

public sealed record PortHolderJson(
    int Pid,
    string Process,
    string? Host,
    bool Protected,
    IReadOnlyList<string> Addresses,
    string? Path,
    string CommandLine);

public sealed record PortClaimJson(string Name, IReadOnlyList<string> Profiles);

public sealed record PortJson(int Port, bool Free, IReadOnlyList<PortHolderJson> Holders, IReadOnlyList<PortClaimJson> Claims);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(IReadOnlyList<HostJson>))]
[JsonSerializable(typeof(IReadOnlyList<CatalogEntry>))]
[JsonSerializable(typeof(IReadOnlyList<PortBlock>))]
[JsonSerializable(typeof(PortJson))]
[JsonSerializable(typeof(IReadOnlyList<Finding>))]
internal sealed partial class OutputJsonContext : JsonSerializerContext;

public static class JsonOutput
{
    public static void Write(TextWriter writer, IEnumerable<RunningHost> hosts) =>
        writer.WriteLine(JsonSerializer.Serialize([.. hosts.Select(HostJson.From)], OutputJsonContext.Default.IReadOnlyListHostJson));

    public static void Write(TextWriter writer, IReadOnlyList<CatalogEntry> entries) =>
        writer.WriteLine(JsonSerializer.Serialize(entries, OutputJsonContext.Default.IReadOnlyListCatalogEntry));

    public static void Write(TextWriter writer, IReadOnlyList<PortBlock> blocks) =>
        writer.WriteLine(JsonSerializer.Serialize(blocks, OutputJsonContext.Default.IReadOnlyListPortBlock));

    public static void Write(TextWriter writer, PortJson port) =>
        writer.WriteLine(JsonSerializer.Serialize(port, OutputJsonContext.Default.PortJson));
}
