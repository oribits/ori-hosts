namespace OriHosts.Platform;

/// <summary>What the tool knows about one process at the moment of the snapshot.</summary>
public sealed record ProcessInfo
{
    public required int Pid { get; init; }

    public int ParentPid { get; init; }

    /// <summary>The executable's file name, such as dotnet.exe.</summary>
    public required string Name { get; init; }

    /// <summary>The executable's full path; null when the process would not say.</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>
    /// The command line as the process was started. It may hold secrets, so it stays inside the library:
    /// anything shown to a person goes through the redactor first.
    /// </summary>
    internal string? RawCommandLine { get; init; }

    public DateTime? Started { get; init; }

    public long WorkingSetBytes { get; init; }

    public int Threads { get; init; }

    public int Handles { get; init; }

    public TimeSpan? CpuTime { get; init; }
}

/// <summary>A TCP port a process listens on, and on which address.</summary>
public sealed record Listener(int Pid, int Port, string Address)
{
    /// <summary>True when the port is open to other machines, not only this one.</summary>
    public bool IsExposed => Address is "0.0.0.0" or "::";
}

public interface IProcessInspector
{
    /// <summary>Every process, by pid.</summary>
    IReadOnlyDictionary<int, ProcessInfo> Snapshot();
}

public interface IPortInspector
{
    /// <summary>Every listening TCP port with the process that owns it.</summary>
    IReadOnlyList<Listener> Listeners();
}

public interface IProcessKiller
{
    /// <summary>Ends the process and everything it started. True when the process is gone afterwards.</summary>
    bool KillTree(int pid, TimeSpan wait);

    /// <summary>
    /// The same, but only when the process is still the one that started at <paramref name="started"/>: a pid is
    /// given to another process once its owner ends, and that one must not be ended in its place.
    /// </summary>
    bool KillTree(int pid, TimeSpan wait, DateTime? started) => KillTree(pid, wait);

    bool IsRunning(int pid);
}
