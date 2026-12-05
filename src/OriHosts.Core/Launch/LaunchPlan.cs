using System.Text.Json;
using System.Text.Json.Serialization;

namespace OriHosts.Launch;

/// <summary>Everything a supervisor needs to run one host: written by the command, read by the supervisor.</summary>
public sealed record LaunchPlan
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>The program to run: dotnet, or a protected host's executable.</summary>
    public required string File { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public required string WorkingDirectory { get; init; }

    /// <summary>Variables added to the host's environment.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    public string? Project { get; init; }
    public string? Profile { get; init; }
    public bool Watch { get; init; }
    public required string Log { get; init; }
    public required string ErrorLog { get; init; }

    /// <summary>The folder for the supervisor's state file; it does not work this out for itself.</summary>
    public required string StateDirectory { get; init; }
    public int GraceSeconds { get; init; } = 10;

    /// <summary>The command as a person would type it, for messages.</summary>
    public string Display =>
        string.Join(' ', new[] { Path.GetFileNameWithoutExtension(File) }.Concat(Arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(LaunchPlan))]
internal sealed partial class LaunchJsonContext : JsonSerializerContext;

public static class LaunchPlanFile
{
    private const string Extension = ".plan";

    public static string PathFor(LaunchPlan plan) => PathFor(plan.StateDirectory, plan.Id);

    /// <summary>Where the plan of the run with this record id waits for its supervisor.</summary>
    public static string PathFor(string stateDirectory, string id) => Path.Combine(stateDirectory, id + Extension);

    /// <summary>
    /// The plans that wait for their supervisor: runs started a moment ago, not hosts yet. A plan taken while it is read
    /// is left out.
    /// </summary>
    public static IReadOnlyList<LaunchPlan> Waiting(string stateDirectory)
    {
        if (!Directory.Exists(stateDirectory)) {
            return [];
        }

        var plans = new List<LaunchPlan>();
        foreach (string file in Directory.EnumerateFiles(stateDirectory, "*" + Extension)) {
            try {
                plans.Add(Read(file));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
                // Taken by its supervisor, or half written: the record says the rest.
            }
        }

        return plans;
    }

    public static string Write(LaunchPlan plan)
    {
        Directory.CreateDirectory(plan.StateDirectory);
        string file = PathFor(plan);
        System.IO.File.WriteAllText(file, JsonSerializer.Serialize(plan, LaunchJsonContext.Default.LaunchPlan));
        return file;
    }

    /// <summary>
    /// Reads the plan and removes its file: the plan holds the environment with every ${NAME} filled in, and nothing
    /// needs it on disk once the supervisor has it.
    /// </summary>
    public static LaunchPlan Take(string file)
    {
        LaunchPlan plan = Read(file);
        Delete(file);
        return plan;
    }

    public static void Delete(string file)
    {
        try {
            System.IO.File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Held by something else for a moment; the next prune takes it.
        }
    }

    public static LaunchPlan Read(string file) =>
        JsonSerializer.Deserialize(System.IO.File.ReadAllText(file), LaunchJsonContext.Default.LaunchPlan) ??
        throw new InvalidDataException($"{file} holds no launch plan.");
}
