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

        List<string> lines = [.. CommandLines(guide), .. CodeSpans(AgentCommands.SectionBody)];
        List<string> problems = [.. lines.SelectMany(line => Problems(root, line))];

        Assert.True(lines.Count > 20, $"Only {lines.Count} command lines were found in the guide.");
        Assert.Contains(lines, line => line.StartsWith("orihosts logs <name> --since", StringComparison.Ordinal));
        Assert.Empty(problems);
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
