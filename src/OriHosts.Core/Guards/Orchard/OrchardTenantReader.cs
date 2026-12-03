using System.Text.Json;
using System.Text.RegularExpressions;

namespace OriHosts.Guards.Orchard;

/// <summary>Which database a tenant is on. Never the connection string: that can hold a password.</summary>
public sealed record DatabaseInfo(string Tenant, string? Provider, string Database);

/// <summary>Reads the tenants of an Orchard Core app from App_Data/Sites/&lt;tenant&gt;/appsettings.json.</summary>
public static partial class OrchardTenantReader
{
    private static readonly JsonDocumentOptions JsonOptions = new() {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [GeneratedRegex(@"(?i)(Database|Initial Catalog)\s*=\s*([^;]+)")]
    private static partial Regex DatabaseName();

    public static IReadOnlyList<DatabaseInfo> Read(string appFolder)
    {
        string sites = Path.Combine(appFolder, "App_Data", "Sites");
        if (!Directory.Exists(sites)) {
            return [];
        }

        var result = new List<DatabaseInfo>();
        foreach (string tenant in Directory.GetDirectories(sites)) {
            string file = Path.Combine(tenant, "appsettings.json");
            if (!File.Exists(file)) {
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
                result.Add(new DatabaseInfo(Path.GetFileName(tenant), provider, database));
            }
            catch (JsonException) {
                // An unreadable tenant is reported as no tenant; the guard then refuses to start.
            }
            catch (IOException) {
            }
        }

        return result;
    }
}
