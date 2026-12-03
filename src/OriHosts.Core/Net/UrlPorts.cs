namespace OriHosts.Net;

/// <summary>The one parser for launch-settings style addresses such as https://*:7462 or http://0.0.0.0:5000.</summary>
public static class UrlPorts
{
    private static readonly string[] Wildcards = ["://*", "://+", "://0.0.0.0", "://[::]"];

    /// <summary>The address with any wildcard host replaced by localhost, or null when it is not an http(s) address.</summary>
    public static Uri? ToLocalUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) {
            return null;
        }

        string text = url.Trim();
        foreach (string wildcard in Wildcards) {
            int at = text.IndexOf(wildcard, StringComparison.Ordinal);
            if (at >= 0) {
                text = string.Concat(text.AsSpan(0, at), "://localhost", text.AsSpan(at + wildcard.Length));
                break;
            }
        }

        return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ?
            uri :
            null;
    }

    public static int? PortOf(string? url) => ToLocalUri(url)?.Port;

    public static IReadOnlyList<int> PortsOf(IEnumerable<string> urls) =>
        [.. urls.Select(PortOf).Where(p => p is not null).Select(p => p!.Value).Distinct()];

    /// <summary>True when the address names this machine only.</summary>
    public static bool IsLoopback(string? url)
    {
        Uri? uri = ToLocalUri(url);
        return uri is not null && uri.IsLoopback;
    }

    /// <summary>A semicolon-separated applicationUrl value split into its addresses.</summary>
    public static IReadOnlyList<string> Split(string? applicationUrl) =>
        string.IsNullOrWhiteSpace(applicationUrl) ?
            [] :
            applicationUrl.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
