using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Platform;

namespace OriHosts.Ports;

/// <summary>A free block of ports for a new project.</summary>
public sealed record PortBlock(int First, int Last, int Http, int Https)
{
    public string HttpUrl => $"http://localhost:{Http}";
    public string HttpsUrl => $"https://localhost:{Https}";

    /// <summary>The value to paste into a launch profile's applicationUrl.</summary>
    public string ApplicationUrl => $"{HttpsUrl};{HttpUrl}";
}

/// <summary>Hands out port blocks nobody listens on and no project, protected host or instance claims.</summary>
public static class PortAllocator
{
    public static IReadOnlyList<PortBlock> FindFree(
        UserConfig config,
        IEnumerable<Listener> listeners,
        IEnumerable<CatalogEntry> catalog,
        int? from = null,
        int count = 1)
    {
        HashSet<int> used = UsedPorts(config, listeners, catalog);
        int size = config.Ports.BlockSize;
        int block = (from ?? config.Ports.From) / size * size;
        var found = new List<PortBlock>();
        while (found.Count < count && block + size - 1 <= 65535) {
            if (block > 0 && !Enumerable.Range(block, size).Any(used.Contains)) {
                found.Add(new PortBlock(block, block + size - 1, block + config.Ports.HttpOffset, block + config.Ports.HttpsOffset));
            }

            block += size;
        }

        return found;
    }

    public static HashSet<int> UsedPorts(UserConfig config, IEnumerable<Listener> listeners, IEnumerable<CatalogEntry> catalog)
    {
        var used = new HashSet<int>(listeners.Select(l => l.Port));
        used.UnionWith(catalog.SelectMany(c => c.Ports));
        used.UnionWith(config.Protected.SelectMany(p => p.Ports));
        used.UnionWith(config.Instances.SelectMany(i => i.Ports));
        return used;
    }

    /// <summary>The first process listening on a port, or null when it is free.</summary>
    public static Listener? Holder(IEnumerable<Listener> listeners, int port) =>
        listeners.FirstOrDefault(l => l.Port == port);
}
