using System.Text;
using Spectre.Console;

namespace OriHosts.IntegrationTests;

/// <summary>
/// The two consoles of a command run in-process, captured apart: the normal one (the standard output of a real run)
/// and the error one (its standard error). Both also go to one writer in the order written, as a person sees them.
/// </summary>
internal sealed class ConsoleCapture
{
    private readonly StringWriter _both;

    public ConsoleCapture(StringWriter both) => _both = both;

    /// <summary>What went to the normal console in the last run: in JSON mode, nothing may.</summary>
    public StringWriter Normal { get; } = new();

    /// <summary>What went to the error console in the last run: warnings, errors, and progress in JSON mode.</summary>
    public StringWriter Errors { get; } = new();

    /// <summary>A normal console for the next run; what the run before wrote to it is let go.</summary>
    public IAnsiConsole Console()
    {
        Normal.GetStringBuilder().Clear();
        return Create(new Tee(_both, Normal));
    }

    /// <summary>An error console for the next run; what the run before wrote to it is let go.</summary>
    public IAnsiConsole ErrorConsole()
    {
        Errors.GetStringBuilder().Clear();
        return Create(new Tee(_both, Errors));
    }

    private static IAnsiConsole Create(TextWriter writer)
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 500;
        return console;
    }

    /// <summary>Writes everything to two writers.</summary>
    private sealed class Tee(TextWriter first, TextWriter second) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            first.Write(value);
            second.Write(value);
        }

        public override void Write(string? value)
        {
            first.Write(value);
            second.Write(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            first.Write(buffer, index, count);
            second.Write(buffer, index, count);
        }
    }
}
