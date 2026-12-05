using System.Diagnostics;
using OriHosts.Discovery;
using OriHosts.Net;

namespace OriHosts.Health;

public interface IHealthProbe
{
    /// <summary>
    /// Sets Status, Health and (when a guessed address answered) Url on each host; a pending host (no app yet) is left
    /// as it is.
    /// </summary>
    Task CheckAsync(IReadOnlyList<RunningHost> hosts, TimeSpan timeout, CancellationToken cancellation = default);
}

/// <summary>
/// One GET per host, all at once; any HTTP answer below 500 means it is serving. Requests only ever go to this
/// machine: the address is rebuilt as localhost with the host's own port.
/// </summary>
public sealed class HttpHealthProbe : IHealthProbe, IDisposable
{
    private readonly HttpClient _client;

    public HttpHealthProbe()
    {
        var handler = new SocketsHttpHandler {
            AllowAutoRedirect = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };

        // Local development certificates are self-signed, and the request never leaves this machine.
#pragma warning disable CA5359
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// The localhost address to ask for a host: its known address's scheme, or https on its first port, with the
    /// health path its repository file names (else the address's own path).
    /// </summary>
    public static Uri? ProbeAddress(RunningHost host, string scheme = "https")
    {
        if (host.Ports.Count == 0) {
            return null;
        }

        Uri? known = UrlPorts.ToLocalUri(host.Url);
        string? path = host.Entry?.Settings?.HealthPath;
        return known is null ?
            new Uri($"{scheme}://localhost:{host.Ports[0]}{path ?? "/"}") :
            new UriBuilder(known.Scheme, "localhost", known.Port, path ?? known.AbsolutePath).Uri;
    }

    public async Task CheckAsync(IReadOnlyList<RunningHost> hosts, TimeSpan timeout, CancellationToken cancellation = default)
    {
        TimeSpan Limit(RunningHost host) =>
            host.Entry?.Settings?.HealthTimeoutMs is { } ms ? TimeSpan.FromMilliseconds(ms) : timeout;

        var first = new List<(RunningHost Host, Uri Address)>();
        foreach (RunningHost host in hosts) {
            if (host.Pending) {
                continue;   // no app to ask: its status (building, build failed, waiting) came from its record
            }

            if (host.Entry?.Settings?.ProcessHealth == true) {
                host.Status = HostStatus.Running;   // nothing to request: it is healthy while it runs
            }
            else if (ProbeAddress(host) is { } address) {
                first.Add((host, address));
            }
            else {
                host.Status = HostStatus.NoPort;
            }
        }

        await Task.WhenAll(first.Select(t => AskAsync(t.Host, t.Address, Limit(t.Host), cancellation))).ConfigureAwait(false);

        // A guess at https that found plain http: try http on the same port.
        IEnumerable<(RunningHost Host, Uri Address)> second = first
            .Where(t => t.Host.Status == HostStatus.NoAnswer && t.Host.Urls.Count == 0)
            .Select(t => (t.Host, Address: ProbeAddress(t.Host, "http")!));
        await Task.WhenAll(second.Select(t => AskAsync(t.Host, t.Address, Limit(t.Host), cancellation))).ConfigureAwait(false);
    }

    private async Task AskAsync(RunningHost host, Uri address, TimeSpan timeout, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        var clock = Stopwatch.StartNew();
        try {
            using HttpResponseMessage response = await _client
                .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            int code = (int)response.StatusCode;
            host.Health = new HealthResult(code, clock.ElapsedMilliseconds, null);
            host.Status = code >= 500 ? HostStatus.Error : HostStatus.Up;
            host.Url ??= address.ToString();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) {
            host.Health = new HealthResult(null, null, "No answer in time.");
            host.Status = HostStatus.Slow;
        }
        catch (HttpRequestException e) {
            host.Health = new HealthResult(null, null, e.GetBaseException().Message);
            host.Status = HostStatus.NoAnswer;
        }
    }

    public void Dispose() => _client.Dispose();
}
