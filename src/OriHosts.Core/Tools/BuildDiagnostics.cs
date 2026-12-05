using System.Globalization;
using System.Text.RegularExpressions;
using OriHosts.Launch;

namespace OriHosts.Tools;

/// <summary>
/// One error or warning from a build: where it is (no file for a tool's own message, such as MSBUILD's), what it says,
/// and the project that reported it.
/// </summary>
public sealed record BuildDiagnostic(
    string? File,
    int? Line,
    int? Column,
    string Severity,
    string Code,
    string Message,
    string? Project)
{
    /// <summary>
    /// The line as MSBuild writes it, <c>File(12,34): error CS1002: ; expected [Shop.Web.csproj]</c>; with no file,
    /// from the severity on.
    /// </summary>
    public override string ToString()
    {
        string position = (Line, Column) switch {
            (int line, int column) => string.Create(CultureInfo.InvariantCulture, $"({line},{column})"),
            (int line, null) => string.Create(CultureInfo.InvariantCulture, $"({line})"),
            _ => "",
        };
        string origin = File is null ? "" : $"{File}{position}: ";
        string code = Code.Length > 0 ? $" {Code}" : "";
        string project = Project is null ? "" : $" [{Project}]";
        return $"{origin}{Severity}{code}: {Message}{project}";
    }
}

/// <summary>Reads the errors and warnings out of what <c>dotnet build</c> printed.</summary>
public static partial class BuildDiagnostics
{
    public const string Error = "error";
    public const string Warning = "warning";

    // MSBuild's canonical form: "origin(line,column): error CODE: message [project]". The origin is a file, or a tool
    // (MSBUILD, CSC) for a message about no file. Lines may be indented or carry a node number ("1>").
    [GeneratedRegex(
        """^\s*(?:\d+>)?(?<origin>.*?)(?:\((?<line>\d+)(?:,(?<column>\d+))?(?:,\d+,\d+)?\))?\s*:\s*""" +
        """(?<severity>error|warning)(?:\s+(?<code>[A-Za-z]+\d+))?\s*:\s*(?<message>.*?)""" +
        """(?:\s+\[(?<project>[^\[\]]+\.(?:\w*proj|slnx?))\])?\s*$""")]
    private static partial Regex Diagnostic();

    // A tool's name in the origin, not a file: "MSBUILD", "CSC", "EXEC".
    [GeneratedRegex(@"^[A-Za-z]+$")]
    private static partial Regex ToolName();

    /// <summary>
    /// The errors and warnings in the lines, each once (MSBuild repeats them in its summary), in the order first seen.
    /// Lines that are no diagnostic are skipped.
    /// </summary>
    public static IReadOnlyList<BuildDiagnostic> Parse(IEnumerable<string> lines)
    {
        var found = new List<BuildDiagnostic>();
        var seen = new HashSet<BuildDiagnostic>();
        foreach (string line in lines) {
            if (Read(line) is { } diagnostic && seen.Add(diagnostic)) {
                found.Add(diagnostic);
            }
        }

        return found;
    }

    /// <summary>The errors only, each once, in the order first seen.</summary>
    public static IReadOnlyList<BuildDiagnostic> Errors(IEnumerable<string> lines) =>
        [.. Parse(lines).Where(d => d.Severity == Error)];

    private static BuildDiagnostic? Read(string line)
    {
        // dotnet watch reports the errors of a change it could not apply itself: "dotnet watch ❌ <the error>".
        Match match = Diagnostic().Match((WatchOutput.Message(line) ?? line).TrimEnd('\r'));
        if (!match.Success) {
            return null;
        }

        string origin = match.Groups["origin"].Value.Trim();
        bool hasPosition = match.Groups["line"].Success;
        bool sentence = !hasPosition && origin.Contains(' ', StringComparison.Ordinal) && origin.IndexOfAny(['\\', '/']) < 0;
        if (origin.Length == 0 || sentence) {
            // Neither a file nor a tool: a sentence that happens to hold ": error X:".
            return null;
        }

        string? file = !hasPosition && ToolName().IsMatch(origin) ? null : origin;
        return new BuildDiagnostic(
            file,
            hasPosition ? int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture) : null,
            match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture) : null,
            match.Groups["severity"].Value,
            match.Groups["code"].Value,
            match.Groups["message"].Value,
            match.Groups["project"].Success ? match.Groups["project"].Value : null);
    }
}
