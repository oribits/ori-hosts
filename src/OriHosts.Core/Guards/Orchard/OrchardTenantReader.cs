using System.Text.Json;
using System.Text.RegularExpressions;

namespace OriHosts.Guards.Orchard;

/// <summary>Which database a tenant is on. Never the connection string: that can hold a password.</summary>
public sealed record DatabaseInfo(string Tenant, string? Provider, string Database, string? Server = null);

/// <summary>Reads the tenants of an Orchard Core app from App_Data/Sites/&lt;tenant&gt;/appsettings.json.</summary>
public static partial class OrchardTenantReader
{
    private static readonly JsonDocumentOptions JsonOptions = new() {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [GeneratedRegex(@"(?i)(Database|Initial Catalog)\s*=\s*([^;]+)")]
    private static partial Regex DatabaseName();

    [GeneratedRegex(@"(?i)(?:^|;)\s*(Server|Data Source|Host|Addr|Address|Network Address)\s*=\s*([^;]+)")]
    private static partial Regex ServerName();

    public static IReadOnlyList<DatabaseInfo> Read(string appFolder) => Read(appFolder, out _);

    /// <summary>
    /// The same, and the tenants whose settings are missing or cannot be read: a guard must refuse on those, since
    /// nobody knows which database they are on.
    /// </summary>
    public static IReadOnlyList<DatabaseInfo> Read(string appFolder, out IReadOnlyList<string> unreadable)
    {
        var unknown = new List<string>();
        unreadable = unknown;
        string sites = Path.Combine(appFolder, "App_Data", "Sites");
        if (!Directory.Exists(sites)) {
            return [];
        }

        var result = new List<DatabaseInfo>();
        foreach (string tenant in Directory.GetDirectories(sites)) {
            string file = Path.Combine(tenant, "appsettings.json");
            if (!File.Exists(file)) {
                unknown.Add(Path.GetFileName(tenant));
                continue;
            }

            try {
                using var document = JsonDocument.Parse(File.ReadAllText(file), JsonOptions);
                JsonElement root = document.RootElement;

                // The connection string is read here and goes no further than this method.
                string? connection = root.TryGetProperty("ConnectionString", out JsonElement c) && c.ValueKind == JsonValueKind.String ?
                    c.GetString() :
                    null;
                string? provider = root.TryGetProperty("DatabaseProvider", out JsonElement p) && p.ValueKind == JsonValueKind.String ?
                    p.GetString() :
                    null;
                string database = DatabaseName().Match(connection ?? "").Groups[2].Value.Trim();
                string server = ServerName().Match(connection ?? "").Groups[2].Value.Trim();
                result.Add(new DatabaseInfo(Path.GetFileName(tenant), provider, database, server.Length > 0 ? server : null));
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) {
                // Reported apart from the tenants that could be read, so the guard refuses to start.
                unknown.Add(Path.GetFileName(tenant));
            }
        }

        return result;
    }
}
