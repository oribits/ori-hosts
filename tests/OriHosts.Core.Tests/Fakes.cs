using OriHosts.Catalog;
using OriHosts.Discovery;
using OriHosts.Platform;
using OriHosts.Tools;

namespace OriHosts.Core.Tests;

public sealed class FakeProcessInspector : IProcessInspector
{
    public Dictionary<int, ProcessInfo> Processes { get; } = [];

    public IReadOnlyDictionary<int, ProcessInfo> Snapshot() => Processes;

    public void Add(int pid, string exe, string commandLine = "", int parent = 1, DateTime? started = null, long memoryMb = 100) =>
        Processes[pid] = new ProcessInfo {
            Pid = pid,
            ParentPid = parent,
            Name = Path.GetFileName(exe),
            ExecutablePath = exe,
            RawCommandLine = commandLine,
            Started = started ?? new DateTime(2026, 1, 5, 9, 0, 0),
            WorkingSetBytes = memoryMb * 1048576L,
        };
}

public sealed class FakePortInspector : IPortInspector
{
    public List<Listener> Open { get; } = [];

    public IReadOnlyList<Listener> Listeners() => Open;
}

public sealed class FakeCommandRunner : ICommandRunner
{
    public List<string> Calls { get; } = [];

    public Func<string, CommandResult> Answer { get; set; } = _ => new CommandResult(0, "", "");

    public CommandResult Run(string file, IEnumerable<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null)
    {
        string call = $"{file} {string.Join(' ', arguments)}";
        lock (Calls) {
            Calls.Add(call);
        }

        return Answer(call);
    }

    public int AttachedExitCode { get; set; }

    public int RunAttached(string file, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        Calls.Add($"{file} {string.Join(' ', arguments)}");
        return AttachedExitCode;
    }
}

public sealed class FakeProcessKiller : IProcessKiller
{
    public HashSet<int> Running { get; } = [];

    public List<int> Killed { get; } = [];

    public bool IsRunning(int pid) => Running.Contains(pid);

    public bool KillTree(int pid, TimeSpan wait)
    {
        Killed.Add(pid);
        Running.Remove(pid);
        return true;
    }
}

/// <summary>Starts nothing: says what a real start would leave behind (an app, a log) and returns a made-up pid.</summary>
public sealed class FakeDetachedSpawner : Launch.IDetachedSpawner
{
    public int Pid { get; set; } = 90;

    /// <summary>What the start does, if anything: add the app's process, write the log.</summary>
    public Action? OnSpawn { get; set; }

    public int Spawn(string file, IReadOnlyList<string> arguments, string workingDirectory, bool userEnvironment)
    {
        OnSpawn?.Invoke();
        return Pid;
    }
}

/// <summary>Answers every host with the same code, without a request.</summary>
public sealed class FakeHealthProbe : Health.IHealthProbe
{
    public int Code { get; set; } = 200;

    public Task CheckAsync(IReadOnlyList<RunningHost> hosts, TimeSpan timeout, CancellationToken cancellation = default)
    {
        foreach (RunningHost host in hosts.Where(h => !h.Pending)) {
            host.Status = Code < 500 ? HostStatus.Up : HostStatus.Error;
            host.Health = new HealthResult(Code, 5, null);
            host.Url ??= host.Urls.FirstOrDefault();
        }

        return Task.CompletedTask;
    }
}

public static class Make
{
    public static CatalogEntry Entry(string name, string projectDir, params int[] ports) => new() {
        Name = name,
        Project = Path.GetFileName(projectDir),
        ProjectFile = Path.Combine(projectDir, Path.GetFileName(projectDir) + ".csproj"),
        ProjectDir = projectDir,
        Repo = projectDir,
        RepoName = name,
        Ports = ports,
        Profiles = [new LaunchProfile("http", [.. ports.Select(p => $"http://localhost:{p}")], "Development")],
    };

    public static RunningHost Host(
        string name,
        int pid,
        HostKind kind = HostKind.Dev,
        string? app = null,
        CatalogEntry? entry = null,
        params int[] ports) => new() {
            Name = name,
            Pid = pid,
            Kind = kind,
            App = app ?? $@"C:\Code\{name}\bin\Debug\net10.0\{name}.exe",
            Entry = entry,
            Listed = entry is not null,
            Ports = ports,
            Launcher = new Launcher(null, "-"),
            Started = new DateTime(2026, 1, 5, 9, 0, 0),
    };
}
