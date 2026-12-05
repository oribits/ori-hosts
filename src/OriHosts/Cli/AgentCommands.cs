using System.CommandLine;
using System.Reflection;
using System.Text;

namespace OriHosts.Cli;

/// <summary>
/// agent: the guide for an AI coding agent. The text is written by hand (Agent/guide.md, embedded); the version, the
/// command list and the exit codes are filled in from the tool itself, so they cannot drift from it.
/// </summary>
public static class AgentCommands
{
    /// <summary>
    /// What 'orihosts init --agent' writes into a repository's CLAUDE.md and AGENTS.md. Every session of an agent loads
    /// it, so it only says where the guide is.
    /// </summary>
    public const string SectionBody = """
        ## Running the .NET apps

        This repository's .NET apps are run with orihosts, which starts, stops and checks them in the background and
        keeps each one's log. Run `orihosts agent` once before you start, stop or check an app here, and use orihosts
        in place of `dotnet run` and `dotnet watch`. Most used:

        - `orihosts start <name> --json --healthy` starts an app and waits until it answers.
        - `orihosts logs <name> --since start` shows its output since it started.
        - `orihosts stop <name> --json` stops it.
        """;

    private const int Width = 112;

    public static void AddTo(RootCommand root, CliContext context)
    {
        var command = new Command("agent", "Print a guide for an AI coding agent: how to start, check and stop hosts with orihosts.");
        command.SetAction(_ => {
            context.Output.Write(Guide(root));
            return ExitCodes.Ok;
        });
        root.Subcommands.Add(command);
    }

    /// <summary>The guide as printed: plain Markdown, the placeholders filled in, ending in one newline.</summary>
    internal static string Guide(RootCommand root)
    {
        using Stream stream = typeof(AgentCommands).Assembly.GetManifestResourceStream("agent/guide.md") ??
            throw new InvalidOperationException("The agent guide is missing from this build.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string text = reader.ReadToEnd().ReplaceLineEndings("\n")
            .Replace("{{version}}", Version(), StringComparison.Ordinal)
            .Replace("{{commands}}", Commands(root), StringComparison.Ordinal)
            .Replace("{{exit-codes}}", ExitCodeTable(), StringComparison.Ordinal);
        return text.TrimEnd('\n').ReplaceLineEndings() + Environment.NewLine;
    }

    private static string Version() =>
        typeof(AgentCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ??
        "0.0.0";

    /// <summary>One item per command a person can see, as its help names and describes it, wrapped to the guide's width.</summary>
    private static string Commands(RootCommand root) =>
        string.Join('\n', root.Subcommands.Where(c => !c.Hidden).Select(c => Wrap($"- `{c.Name}`: {c.Description}")));

    private static string ExitCodeTable() =>
        string.Join('\n', ["| Code | Meaning |", "|---|---|", .. ExitCodes.Meanings.Select(m => $"| `{m.Code}` | {m.Meaning} |")]);

    /// <summary>A list item broken at spaces to fit the width, its later lines indented under its text.</summary>
    private static string Wrap(string item)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in item.Split(' ')) {
            if (line.Length > 0 && line.Length + 1 + word.Length > Width) {
                lines.Add(line);
                line = "  " + word;
            }
            else {
                line = line.Length == 0 ? word : $"{line} {word}";
            }
        }

        lines.Add(line);
        return string.Join('\n', lines);
    }
}
