using OriHosts.Discovery;

namespace OriHosts.Monitoring;

public enum HostEventKind
{
    Started,
    Stopped,
    StatusChanged,
}

/// <summary>Something that happened to a host between two looks.</summary>
public sealed record HostEvent(DateTime At, HostEventKind Kind, string Name, int Pid, HostStatus? From = null, HostStatus? To = null);

/// <summary>Compares each list of running hosts with the one before: the live view and the dashboard share it.</summary>
public sealed class SnapshotDiffer
{
    private Dictionary<int, RunningHost>? _previous;

    /// <summary>What changed since the last call; nothing on the first.</summary>
    public IReadOnlyList<HostEvent> Next(IReadOnlyList<RunningHost> hosts, DateTime at)
    {
        var now = hosts.ToDictionary(h => h.Pid);
        var events = new List<HostEvent>();
        if (_previous is not null) {
            events.AddRange(now.Values
                .Where(h => !_previous.ContainsKey(h.Pid))
                .Select(h => new HostEvent(at, HostEventKind.Started, h.Name, h.Pid)));
            events.AddRange(_previous.Values
                .Where(h => !now.ContainsKey(h.Pid))
                .Select(h => new HostEvent(at, HostEventKind.Stopped, h.Name, h.Pid)));
            events.AddRange(now.Values
                .Where(h => _previous.TryGetValue(h.Pid, out RunningHost? before) && before.Status != h.Status)
                .Select(h => new HostEvent(at, HostEventKind.StatusChanged, h.Name, h.Pid, _previous[h.Pid].Status, h.Status)));
        }

        _previous = now;
        return events;
    }
}
