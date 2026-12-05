using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OriHosts.State;

/// <summary>What the tool recorded about a host it started.</summary>
public sealed record RunState
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>The project file, or null for a protected host started from its executable.</summary>
    public string? Project { get; init; }
    public required string WorkingDirectory { get; init; }
    public string? Profile { get; init; }
    public bool Watch { get; init; }
    public required string Log { get; init; }
    public required string ErrorLog { get; init; }
    public DateTimeOffset Started { get; init; }

    /// <summary>The supervisor that owns the host's process and takes the stop request.</summary>
    public int SupervisorPid { get; init; }
    public int ChildPid { get; init; }
    public string? Pipe { get; init; }
    public bool Exited { get; init; }
    public int? ExitCode { get; init; }

    /// <summary>
    /// Under dotnet watch, what watch last said of the host (see <see cref="OriHosts.Launch.WatchPhase"/>): building, running,
    /// build-failed or waiting. Null without watch, and in a record from a supervisor that did not keep it: a reader
    /// takes that as building, never as failed.
    /// </summary>
    public string? Phase { get; init; }

    /// <summary>When <see cref="Phase"/> last changed, or a rebuild began.</summary>
    public DateTimeOffset? PhaseAt { get; init; }

    /// <summary>
    /// Under dotnet watch: the phase is running because watch said nothing for a while during a change it applied to
    /// the running app (<see cref="OriHosts.Launch.WatchPhaseTracker.QuietTime"/>), not because a line of its said so;
    /// a sign of a message this tool does not know. Cleared by the next line that says what phase it is.
    /// </summary>
    public bool PhaseAssumed { get; init; }

    /// <summary>
    /// Under dotnet watch, when the last rebuild began: the time of the log's last rebuild mark, and so the time of the
    /// last change watch has taken in. Null before the first rebuild, and in a record from a supervisor that did not
    /// keep it.
    /// </summary>
    public DateTimeOffset? RebuildAt { get; init; }

    /// <summary>
    /// Under dotnet watch: the last change did not build, and the app goes on running the code from before it. Cleared
    /// by the next change that builds.
    /// </summary>
    public bool LastBuildFailed { get; init; }
}

/// <summary>Whether a record's run goes on, told apart from a record whose supervisor's pid another process has taken since.</summary>
public static class RunLiveness
{
    // A supervisor writes the record's start time just after its process started.
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

    /// <summary>
    /// True when the run has not ended and its supervisor's pid runs (<paramref name="isRunning"/>), as a process that
    /// started before the record did: a process that started after it took the pid of a supervisor that is gone. With
    /// no start time for the process, or none in the record, the pid alone decides.
    /// </summary>
    public static bool Runs(RunState state, Func<int, bool> isRunning, IReadOnlyDictionary<int, Platform.ProcessInfo> processes)
    {
        if (state.Exited || !isRunning(state.SupervisorPid)) {
            return false;
        }

        return state.Started == default ||
            !processes.TryGetValue(state.SupervisorPid, out Platform.ProcessInfo? supervisor) ||
            supervisor.Started is not { } started ||
            started.ToUniversalTime() <= state.Started.UtcDateTime + Tolerance;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(RunState))]
internal sealed partial class StateJsonContext : JsonSerializerContext;

/// <summary>One small file per started host.</summary>
public sealed partial class RunStateStore
{
    private readonly string _directory;

    public RunStateStore(string directory) => _directory = directory;

    [GeneratedRegex("""[\\/:*?"<>|@ ]""")]
    private static partial Regex Unsafe();

    /// <summary>A host name made safe for a file name.</summary>
    public static string IdFor(string name) => Unsafe().Replace(name, "_");

    public string FileFor(string id) => Path.Combine(_directory, id + ".json");

    public IReadOnlyList<RunState> All()
    {
        if (!Directory.Exists(_directory)) {
            return [];
        }

        var states = new List<RunState>();
        foreach (string file in Directory.GetFiles(_directory, "*.json")) {
            if (Read(file) is { } state) {
                states.Add(state);
            }
        }

        return states;
    }

    public RunState? Get(string id) => Read(FileFor(id));

    public void Save(RunState state)
    {
        Directory.CreateDirectory(_directory);
        string file = FileFor(state.Id);
        string temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, StateJsonContext.Default.RunState));

        // A reader (another command, the dashboard) may hold the file for a moment.
        for (int attempt = 1; ; attempt++) {
            try {
                File.Move(temp, file, overwrite: true);
                return;
            }
            catch (Exception e) when (attempt < 5 && e is IOException or UnauthorizedAccessException) {
                Thread.Sleep(40 * attempt);
            }
        }
    }

    public void Delete(string id)
    {
        try {
            File.Delete(FileFor(id));
        }
        catch (IOException) {
            // Being rewritten by its supervisor; the next prune takes it.
        }
    }

    private static RunState? Read(string file)
    {
        try {
            return File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllText(file), StateJsonContext.Default.RunState) : null;
        }
        catch (JsonException) {
            return null;
        }
        catch (IOException) {
            return null;
        }
        catch (UnauthorizedAccessException) {
            // Another process holds it in a way that denies reading, or its permissions do: no record, as for a locked one.
            return null;
        }
    }
}
