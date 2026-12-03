using System.Text.RegularExpressions;
using OriHosts.Config;

namespace OriHosts.Lifecycle;

/// <summary>
/// Fills ${NAME} in a host's environment values from the environment the command runs in, so a secret stays out of
/// orihosts.json.
/// </summary>
public static partial class EnvironmentInterpolation
{
    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Reference();

    /// <summary>The names a value refers to.</summary>
    public static IReadOnlyList<string> ReferencesIn(string value) =>
        [.. Reference().Matches(value).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    public static Dictionary<string, string> Resolve(
        IReadOnlyDictionary<string, string> environment,
        string host,
        Func<string, string?>? lookup = null)
    {
        lookup ??= Environment.GetEnvironmentVariable;
        var resolved = new Dictionary<string, string>();
        var missing = new List<string>();
        foreach ((string? name, string? value) in environment) {
            resolved[name] = Reference().Replace(
                value,
                match => {
                    string wanted = match.Groups[1].Value;
                    if (lookup(wanted) is { } found) {
                        return found;
                    }

                    missing.Add($"{name} needs ${{{wanted}}}");
                    return "";
                });
        }

        return missing.Count == 0 ?
            resolved :
            throw new ConfigException(
                $"{host} cannot start: {string.Join("; ", missing)}, " +
                $"which {(missing.Count == 1 ? "is" : "are")} not set in this environment.");
    }
}
