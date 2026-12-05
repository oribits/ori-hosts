using System.Security.Cryptography;
using System.Text;

namespace OriHosts.Init;

/// <summary>What <see cref="AgentSection.Apply"/> did to a file's text.</summary>
public enum AgentSectionResult
{
    /// <summary>There was no file: the text is the section alone.</summary>
    Created,

    /// <summary>The file had no section: it was added at the end, after one blank line.</summary>
    Appended,

    /// <summary>The section was as written last time, and its text has changed since: it was replaced.</summary>
    Updated,

    /// <summary>The section is there and already says what it should.</summary>
    Unchanged,

    /// <summary>The section was edited by hand, or its markers are damaged: left as it is.</summary>
    Refused,
}

/// <summary>The new text of a file, and what was done to get it. A refused or unchanged file's text is as it was.</summary>
public sealed record AgentSectionEdit(AgentSectionResult Result, string Text);

/// <summary>
/// The section 'orihosts init --agent' keeps in a repository's CLAUDE.md or AGENTS.md: a body between
/// <c>&lt;!-- orihosts:begin sha=… --&gt;</c> and <c>&lt;!-- orihosts:end --&gt;</c>. The begin marker holds the first
/// 8 hex digits of the SHA-256 of the body as written, so a section someone edited by hand is told apart from one this
/// tool wrote and may replace. Pure: reads and writes no file.
/// </summary>
public static class AgentSection
{
    private const string BeginPrefix = "<!-- orihosts:begin";
    private const string End = "<!-- orihosts:end -->";
    private const char Bom = '\uFEFF';

    /// <summary>The 8 hex digits that mark a body as written by this tool. Line endings do not count.</summary>
    public static string Sha(string body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(body))))[..8];

    /// <summary>The section with its markers, lines separated by <c>\n</c> and no newline at the end.</summary>
    public static string Section(string body)
    {
        string text = Normalize(body);
        return $"{BeginPrefix} sha={Sha(text)} -->\n{text}\n{End}";
    }

    /// <summary>
    /// The text <paramref name="existing"/> (null when there is no file) should have so that it holds the section with
    /// <paramref name="body"/>. A file's line endings (CRLF or LF) and byte order mark are kept, and the text ends with
    /// exactly one newline. A section edited by hand, or with damaged markers (no end, two begins, an end before its
    /// begin), is refused unless <paramref name="force"/>; forced, everything from the first marker to the last is
    /// replaced, and nothing outside them.
    /// </summary>
    public static AgentSectionEdit Apply(string? existing, string body, bool force)
    {
        string section = Section(body);
        if (existing is null) {
            return new AgentSectionEdit(AgentSectionResult.Created, Finish(section, Environment.NewLine, bom: false));
        }

        bool bom = existing.StartsWith(Bom);
        string text = bom ? existing[1..] : existing;
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
        List<string> lines = [.. text.ReplaceLineEndings("\n").Split('\n')];

        List<int> begins = [.. Indexes(lines, line => line.TrimStart().StartsWith(BeginPrefix, StringComparison.Ordinal))];
        List<int> ends = [.. Indexes(lines, line => line.Trim() == End)];
        if (begins.Count == 0 && ends.Count == 0) {
            string before = string.Join('\n', lines).TrimEnd('\n');
            string appended = before.Length == 0 ? section : $"{before}\n\n{section}";
            return new AgentSectionEdit(AgentSectionResult.Appended, Finish(appended, newline, bom));
        }

        bool whole = begins.Count == 1 && ends.Count == 1 && ends[0] > begins[0];
        if (whole) {
            string inside = string.Join('\n', lines[(begins[0] + 1)..ends[0]]);
            bool untouched = lines[begins[0]].Trim() == $"{BeginPrefix} sha={Sha(inside)} -->";
            if (untouched && Normalize(inside) == Normalize(body)) {
                return new AgentSectionEdit(AgentSectionResult.Unchanged, existing);
            }

            if (untouched || force) {
                return new AgentSectionEdit(AgentSectionResult.Updated, Finish(Replace(lines, begins[0], ends[0], section), newline, bom));
            }

            return new AgentSectionEdit(AgentSectionResult.Refused, existing);
        }

        if (!force) {
            return new AgentSectionEdit(AgentSectionResult.Refused, existing);
        }

        int first = begins.Concat(ends).Min();
        int last = begins.Concat(ends).Max();
        return new AgentSectionEdit(AgentSectionResult.Updated, Finish(Replace(lines, first, last, section), newline, bom));
    }

    private static string Normalize(string body) => body.ReplaceLineEndings("\n").Trim('\n');

    private static IEnumerable<int> Indexes(List<string> lines, Func<string, bool> match) =>
        Enumerable.Range(0, lines.Count).Where(i => match(lines[i]));

    /// <summary>
    /// The lines with the section in place of those from <paramref name="first"/> to <paramref name="last"/>, both
    /// included.
    /// </summary>
    private static string Replace(List<string> lines, int first, int last, string section) =>
        string.Join('\n', [.. lines[..first], section, .. lines[(last + 1)..]]);

    /// <summary>The text with the file's line endings and byte order mark, ending in exactly one newline.</summary>
    private static string Finish(string text, string newline, bool bom) =>
        (bom ? Bom.ToString() : "") + text.TrimEnd('\n').Replace("\n", newline, StringComparison.Ordinal) + newline;
}
