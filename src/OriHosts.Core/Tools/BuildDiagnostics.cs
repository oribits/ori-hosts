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
    // (MSBUILD, CSC) for a message about no file. Lines may be indented or carry a node number ("1>"). The lines come
    // from a host's output, of any length: the origin ends in a non-space and the runs of white space are atomic, so no
    // run is tried in more than one way and a line takes time in proportion to its length. The project at the end is
    // taken off the message in code (see SplitProject).
    [GeneratedRegex(
        """^(?>\s*)(?:\d+>)?(?<origin>.*?\S)(?:\((?<line>\d+)(?:,(?<column>\d+))?(?:,\d+,\d+)?\))?(?>\s*):(?>\s*)""" +
        """(?<severity>error|warning)(?:\s+(?<code>[A-Za-z]+\d+))?(?>\s*):(?>\s*)(?<message>.*)$""")]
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
        string text = (WatchOutput.Message(line) ?? line).TrimEnd('\r');
        if (!text.Contains(Error, StringComparison.Ordinal) && !text.Contains(Warning, StringComparison.Ordinal)) {
            return null;
        }

        Match match = Diagnostic().Match(text);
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
        (string message, string? project) = SplitProject(match.Groups["message"].Value.TrimEnd());
        return new BuildDiagnostic(
            file,
            hasPosition ? int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture) : null,
            match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture) : null,
            match.Groups["severity"].Value,
            match.Groups["code"].Value,
            message,
            project);
    }

    /// <summary>
    /// The message without the project MSBuild ends it with in brackets ("; expected [D:\x\Shop.Web.csproj]"), and that
    /// project; the message as it is when it ends otherwise.
    /// </summary>
    private static (string Message, string? Project) SplitProject(string message)
    {
        int open = message.LastIndexOf('[');
        if (open < 1 || !message.EndsWith(']') || !char.IsWhiteSpace(message[open - 1])) {
            return (message, null);
        }

        string project = message[(open + 1)..^1];
        int dot = project.LastIndexOf('.');
        string extension = dot < 1 ? "" : project[(dot + 1)..];
        bool known = extension is "sln" or "slnx" ||
            (extension.EndsWith("proj", StringComparison.Ordinal) && extension.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'));
        return known && !project.Contains(']', StringComparison.Ordinal) ? (message[..open].TrimEnd(), project) : (message, null);
    }
}
