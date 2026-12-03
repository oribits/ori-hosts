using System.Text;
using System.Text.RegularExpressions;

namespace OriHosts.Cli;

/// <summary>
/// Accepts the PowerShell module's spellings (-Force, -WhatIf, -LaunchProfile dev, -Tail:20) and turns them into
/// this tool's (--force, --dry-run, --launch-profile dev, --tail 20).
/// </summary>
public static partial class LegacyArgs
{
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase) {
        ["WhatIf"] = "dry-run",
        ["TimeoutSec"] = "timeout",
    };

    [GeneratedRegex(@"^-(?<name>[A-Z][A-Za-z]+)(?::(?<value>.+))?$")]
    private static partial Regex PowerShellParameter();

    public static string[] Normalize(string[] args)
    {
        var result = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++) {
            if (args[i] == "--") {
                result.AddRange(args[i..]);
                break;
            }

            Match match = PowerShellParameter().Match(args[i]);
            if (!match.Success) {
                result.Add(args[i]);
                continue;
            }

            string name = match.Groups["name"].Value;
            result.Add("--" + (Renamed.TryGetValue(name, out string? renamed) ? renamed : Kebab(name)));
            if (match.Groups["value"].Success) {
                result.Add(match.Groups["value"].Value);
            }
        }

        return [.. result];
    }

    private static string Kebab(string pascal)
    {
        var text = new StringBuilder();
        foreach (char c in pascal) {
            if (char.IsUpper(c) && text.Length > 0) {
                text.Append('-');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }
}
