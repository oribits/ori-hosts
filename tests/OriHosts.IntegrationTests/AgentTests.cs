using System.CommandLine;
using System.Text.RegularExpressions;
using OriHosts.Cli;
using Spectre.Console;

namespace OriHosts.IntegrationTests;

/// <summary>The guide 'orihosts agent' prints: every command line in it must be one the tool takes.</summary>
public sealed partial class AgentTests : IDisposable
{
    private readonly StringWriter _screen = new();
    private readonly StringWriter _output = new();

    private IAnsiConsole Console()
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_screen),
        });
        console.Profile.Width = 500;
        return console;
    }

    /// <summary>The guide as printed. It needs nothing of the machine, so a workspace is never made.</summary>
    private async Task<string> GuideAsync()
    {
        int code = await CliApp.RunAsync(
            ["agent"],
            () => throw new InvalidOperationException("The guide needs no workspace."),
            Console(),
            _output);
        Assert.Equal(ExitCodes.Ok, code);
        return _output.ToString();
    }

    private RootCommand Tree()
    {
        var context = new CliContext(() => throw new InvalidOperationException("Only the tree is needed."), Console(), _output);
        return CliApp.Build(context);
    }

    [Fact]
    public async Task Every_command_and_option_in_the_guide_exists()
    {
        string guide = await GuideAsync();
        RootCommand root = Tree();

        List<string> lines = [.. CommandLines(guide)];

        Assert.True(lines.Count > 20, $"Only {lines.Count} command lines were found in the guide.");
        Assert.Contains(lines, line => line.StartsWith("orihosts logs <name> --since", StringComparison.Ordinal));
        Assert.Empty(GuideProblems(root, guide));
        Assert.Empty(GuideProblems(root, AgentCommands.SectionBody));
    }

    [Theory]
    [InlineData("Start it: `orihosts strat shop --json`.", "No command 'strat'")]
    [InlineData("```text\norihosts list --jsno\n```", "'list' has no option '--jsno'")]
    [InlineData("See `orihosts config shwo --user`.", "'config' has no command 'shwo'")]
    [InlineData("```text\norihosts logs <name> --since start   # its output\nnpm start\n```", "Not an orihosts command: npm start")]
    public void The_guide_check_reports_what_the_tool_does_not_have(string guide, string problem)
    {
        RootCommand root = Tree();

        Assert.Contains(GuideProblems(root, guide), p => p.StartsWith(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void The_guide_check_takes_what_the_tool_has()
    {
        const string Guide = """
            Run `orihosts config show --user`, then:

            ```text
            orihosts start <name> --json --healthy   # waits until it answers
            orihosts logs <name> --since start --until-match "Now listening"
            orihosts stop <name> --json
            ```
            """;

        Assert.Empty(GuideProblems(Tree(), Guide));
    }

    [Fact]
    public async Task The_guide_lists_every_visible_command()
    {
        string[] guide = (await GuideAsync()).Split(Environment.NewLine);

        RootCommand root = Tree();
        foreach (Command command in root.Subcommands.Where(c => !c.Hidden)) {
            Assert.Contains(guide, line => line.StartsWith($"- `{command.Name}`: ", StringComparison.Ordinal));
        }

        Assert.Contains(root.Subcommands, c => c.Hidden);
        foreach (Command hidden in root.Subcommands.Where(c => c.Hidden)) {
            Assert.DoesNotContain(guide, line => line.StartsWith($"- `{hidden.Name}`", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_guide_fits_in_150_lines_of_112_columns()
    {
        string[] lines = (await GuideAsync()).TrimEnd().Split(Environment.NewLine);

        Assert.InRange(lines.Length, 50, 150);
        Assert.All(lines, line => Assert.True(line.Length <= 112, $"Too long ({line.Length}): {line}"));
    }

    [Fact]
    public async Task The_guide_goes_to_the_standard_output_alone()
    {
        string guide = await GuideAsync();

        Assert.Equal("", _screen.ToString());
        Assert.StartsWith("# orihosts ", guide, StringComparison.Ordinal);
        Assert.EndsWith("`help`: Show the commands." + Environment.NewLine, guide, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[", guide, StringComparison.Ordinal);   // no colour
    }

    [Fact]
    public async Task The_guide_has_nothing_left_to_fill_in()
    {
        string guide = await GuideAsync();

        Assert.DoesNotContain("{{", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("}}", guide, StringComparison.Ordinal);
        Assert.Contains("| `4` | Still starting", guide, StringComparison.Ordinal);
    }

    /// <summary>
    /// The command lines of a Markdown text: every line of a fenced block (each must be an orihosts command, its
    /// comment after " # " left out), and every code span that starts with "orihosts ".
    /// </summary>
    private static IEnumerable<string> CommandLines(string markdown)
    {
        bool fenced = false;
        foreach (string line in markdown.Split('\n').Select(l => l.TrimEnd('\r'))) {
            if (line.StartsWith("```", StringComparison.Ordinal)) {
                fenced = !fenced;
                continue;
            }

            if (fenced) {
                if (line.Length > 0) {
                    yield return Comment().Replace(line, "");
                }

                continue;
            }

            foreach (string span in CodeSpans(line)) {
                yield return span;
            }
        }
    }

    private static IEnumerable<string> CodeSpans(string text) =>
        CodeSpan().Matches(text).Select(m => m.Groups[1].Value);

    /// <summary>What is wrong with the command lines of a Markdown text, one sentence each; none when all are right.</summary>
    private static List<string> GuideProblems(RootCommand root, string markdown) =>
        [.. CommandLines(markdown).SelectMany(line => Problems(root, line))];

    /// <summary>What is wrong with one command line: a command, subcommand or option the tool does not have.</summary>
    private static IEnumerable<string> Problems(RootCommand root, string line)
    {
        List<string> tokens = [.. Token().Matches(line).Select(m => m.Value)];
        if (tokens[0] != "orihosts") {
            yield return $"Not an orihosts command: {line}";
            yield break;
        }

        Command command = root;
        List<Command> path = [root];
        for (int i = 1; i < tokens.Count; i++) {
            string token = tokens[i];
            if (token.StartsWith('"') || token.StartsWith('<')) {
                continue;   // a value or a placeholder
            }

            if (i == path.Count && !token.StartsWith('-')) {
                // The word after the command (or a group of commands) names a command under it, when it has any.
                Command? next = command.Subcommands.FirstOrDefault(c => c.Name == token || c.Aliases.Contains(token));
                if (next is null && command == root) {
                    yield return $"No command '{token}': {line}";
                    yield break;
                }

                // A group of commands that takes no value of its own (config) has nothing else a word could be.
                if (next is null && command.Subcommands.Count > 0 && command.Arguments.Count == 0) {
                    yield return $"'{command.Name}' has no command '{token}': {line}";
                    yield break;
                }

                if (next is not null) {
                    command = next;
                    path.Add(next);
                }

                continue;
            }

            foreach (string part in token.Trim('[', ']', '(', ')', ',').Split('|')) {
                string name = part.Split('=')[0];
                if (!name.StartsWith('-') || name == "--") {
                    continue;
                }

                bool known = command.Options.Any(o => o.Name == name || o.Aliases.Contains(name)) ||
                    path.SelectMany(c => c.Options).Any(o => o.Recursive && (o.Name == name || o.Aliases.Contains(name)));
                if (!known) {
                    yield return $"'{command.Name}' has no option '{name}': {line}";
                }
            }
        }
    }

    public void Dispose()
    {
        _screen.Dispose();
        _output.Dispose();
    }

    [GeneratedRegex(@"\s+#\s.*$")]
    private static partial Regex Comment();

    [GeneratedRegex(@"`(orihosts(?: [^`]*)?)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex("\"[^\"]*\"|\\S+")]
    private static partial Regex Token();
}
