using System.Globalization;
using System.Text.RegularExpressions;
using OriHosts.Logs;
using OriHosts.Security;
using OriHosts.Tools;

namespace OriHosts.Lifecycle;

/// <summary>
/// Why a host ended before it started, as one clause a person can act on, with the lines of its log it came from.
/// Read from what its supervisor captured, masked like every log shown, and the exit code the supervisor kept.
/// </summary>
/// <param name="Reason">The cause in a few words, without a full stop; null when the logs say nothing that explains it.</param>
/// <param name="ExitCode">The exit code as a person reads it: a negative one (a Windows HRESULT) in hex.</param>
/// <param name="Log">The log the lines are from: the error log when the host wrote to it, else the captured output.</param>
/// <param name="Lines">The last lines of that log, without their times.</param>
public sealed partial record StartFailure(string? Reason, string? ExitCode, string? Log, IReadOnlyList<string> Lines)
{
    /// <summary>How a reason that is a build error begins.</summary>
    public const string DidNotBuild = "it did not build: ";

    private const int Shown = 20;

    // What the dotnet muxer prints when the SDK that global.json asks for is not installed.
    private const string NoSdk = "A compatible .NET SDK was not found";

    [GeneratedRegex(@"Requested SDK version:\s*(?<version>\S+)")]
    private static partial Regex RequestedSdk();

    [GeneratedRegex(@"global\.json file:\s*(?<file>.+?)\s*$")]
    private static partial Regex GlobalJson();

    public static StartFailure Read(string? log, string? errorLog, int? exitCode)
    {
        IReadOnlyList<string> errors = ReadLines(errorLog, 400);
        IReadOnlyList<string> output = ReadLines(log, 2000);
        bool fromErrors = errors.Any(line => line.Trim().Length > 0);
        IReadOnlyList<string> source = fromErrors ? errors : output;
        return new StartFailure(
            Explain(errors, output),
            exitCode is { } code ? code < 0 ? $"0x{code:X8}" : code.ToString(CultureInfo.InvariantCulture) : null,
            fromErrors ? errorLog : output.Count > 0 ? log : null,
            [.. source.Skip(Math.Max(0, source.Count - Shown))]);
    }

    private static string? Explain(IReadOnlyList<string> errors, IReadOnlyList<string> output)
    {
        IReadOnlyList<string> all = [.. errors, .. output];
        if (all.Any(line => line.Contains(NoSdk, StringComparison.Ordinal))) {
            string? version = all.Select(line => RequestedSdk().Match(line)).FirstOrDefault(m => m.Success)?.Groups["version"].Value;
            string? file = all.Select(line => GlobalJson().Match(line)).FirstOrDefault(m => m.Success)?.Groups["file"].Value;
            return version is null ?
                "no .NET SDK it can use is installed" :
                $"the .NET SDK {version} that {file ?? "its global.json"} asks for is not installed";
        }

        if (BuildDiagnostics.Errors(output).FirstOrDefault() is { } built) {
            return DidNotBuild + built;
        }

        string? thrown = all.FirstOrDefault(line => line.TrimStart().StartsWith("Unhandled exception", StringComparison.OrdinalIgnoreCase));
        return (thrown ?? errors.LastOrDefault(line => line.Trim().Length > 0))?.Trim().TrimEnd('.');
    }

    private static IReadOnlyList<string> ReadLines(string? path, int count) =>
        path is null || !File.Exists(path) ?
            [] :
            [.. LogTailer.Tail(path, count).Select(line => Redactor.Redact(LogLine.Parse(line).Text).Value)];
}
