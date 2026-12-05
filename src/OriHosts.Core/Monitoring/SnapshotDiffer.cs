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
            // A pending host (no app yet, or none any more under watch) that turns into its app, or an app that turns
            // back into a pending host, is the same host going on: neither a start nor a stop of its own.
            static bool Carries(IEnumerable<RunningHost> other, RunningHost host) =>
                other.Any(o => o.Pending != host.Pending && string.Equals(o.Name, host.Name, StringComparison.OrdinalIgnoreCase));

            events.AddRange(now.Values
                .Where(h => !_previous.ContainsKey(h.Pid) && !(h.Pending && Carries(_previous.Values, h)))
                .Select(h => new HostEvent(at, HostEventKind.Started, h.Name, h.Pid)));
            events.AddRange(_previous.Values
                .Where(h => !now.ContainsKey(h.Pid) && !(h.Pending && Carries(now.Values, h)))
                .Select(h => new HostEvent(at, HostEventKind.Stopped, h.Name, h.Pid)));
            events.AddRange(now.Values
                .Where(h => _previous.TryGetValue(h.Pid, out RunningHost? before) && before.Status != h.Status)
                .Select(h => new HostEvent(at, HostEventKind.StatusChanged, h.Name, h.Pid, _previous[h.Pid].Status, h.Status)));
        }

        _previous = now;
        return events;
    }
}
