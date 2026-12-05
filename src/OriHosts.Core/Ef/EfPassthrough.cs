using System.Text.Json;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Io;
using OriHosts.Lifecycle;
using OriHosts.Tools;

namespace OriHosts.Ef;

/// <summary>One 'dotnet ef' call worked out for a host.</summary>
public sealed record EfInvocation(IReadOnlyList<string> Arguments, string WorkingDirectory, bool TouchesDatabase)
{
    public string Display => $"dotnet {string.Join(' ', Arguments)}";
}

/// <summary>
/// Runs Entity Framework Core's own tool for a host, with the project, startup project and context filled in from
/// its orihosts.json. Anything that changes a database first passes the guards: the tool never lets an update land
/// on a database other than the one the file names, and never lets one create a database by accident.
/// </summary>
public sealed class EfPassthrough
{
    private readonly HostWorkspace _workspace;
    private readonly string _dotnet;

    public EfPassthrough(HostWorkspace workspace, string dotnet)
    {
        _workspace = workspace;
        _dotnet = dotnet;
    }

    public const string Usage =
        "Use: orihosts ef <host> migrations add <name> | migrations list | migrations remove | update [migration]. " +
        "Options for dotnet ef go after '--'.";

    /// <summary>Turns the words after the host's name into a 'dotnet ef' call. Runs nothing.</summary>
    public static EfInvocation Plan(CatalogEntry entry, IReadOnlyList<string> words)
    {
        List<string> verb;
        bool touches = false;
        IEnumerable<string> rest = words.Skip(2);
        switch (words) {
            case ["migrations", "add", var name, ..] when !name.StartsWith('-'):
                verb = ["migrations", "add", name];
                rest = words.Skip(3);
                break;
            case ["migrations", "list", ..]:
                verb = ["migrations", "list"];
                break;
            case ["migrations", "remove", ..]:
                verb = ["migrations", "remove"];
                touches = true;   // it looks at the database, and with --force reverts the migration there
                break;
            case ["update", ..]:
                verb = ["database", "update"];
                rest = words.Skip(1);
                touches = true;
                break;
            default:
                throw new UsageException(Usage);
        }

        var passed = rest.ToList();
        if (touches) {
            EnsureKeepsItsTarget(passed);
        }

        RepoEf? ef = entry.Settings?.Ef;
        string folder = entry.Settings is { } settings ? Path.GetDirectoryName(settings.ConfigFile)! : entry.ProjectDir;

        // The tool's own options come first: after a second '--' everything belongs to the app, not to dotnet ef.
        List<string> arguments = ["ef", .. verb, "--startup-project", entry.ProjectFile];
        if (ef?.MigrationsProject is { Length: > 0 } migrations) {
            arguments.AddRange(["--project", Path.GetFullPath(Path.Combine(folder, migrations))]);
        }
        else {
            arguments.AddRange(["--project", entry.ProjectFile]);
        }

        if (ef?.Context is { Length: > 0 } context) {
            arguments.AddRange(["--context", context]);
        }

        arguments.AddRange(passed);
        return new EfInvocation(arguments, entry.ProjectDir, touches);
    }

    /// <summary>Options that would point a guarded command at another database than the one the guard checks.</summary>
    private static readonly string[] Retargeting =
        ["--connection", "--context", "-c", "--project", "-p", "--startup-project", "-s"];

    /// <summary>
    /// The guard asks EF which database the host's context uses. An option that swaps the connection, the context or
    /// the project, or arguments handed to the app itself, would make the command run against something the guard
    /// never saw, so a command that changes a database does not take them.
    /// </summary>
    private static void EnsureKeepsItsTarget(IReadOnlyList<string> passed)
    {
        foreach (string word in passed) {
            if (word == "--") {
                throw new HostRefusedException(
                    "Not run: arguments for the app itself (after a second '--') can change which database it uses, " +
                    "and the guard could not check that. Set them in the host's launch profile or environment instead.");
            }

            string option = word.Split('=', ':')[0];
            if (Retargeting.Contains(option, StringComparer.Ordinal)) {
                throw new HostRefusedException(
                    $"Not run: {option} would point this command at something other than what the guard checks. " +
                    "The context and projects come from orihosts.json; to use another connection, run dotnet ef yourself.");
            }
        }
    }

    /// <summary>
    /// Refuses unless the database the host's context points at is the one its orihosts.json names. Asks EF itself
    /// which database that is ('dotnet ef dbcontext info'); when that cannot be read, the answer is no.
    /// </summary>
    public void EnsureMayTouchDatabase(CatalogEntry entry)
    {
        string name = entry.Settings?.Key ?? entry.Name;
        if (_workspace.Config.Protected.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p.Path) && PathUtil.IsSameOrUnder(entry.ProjectDir, p.Path!)) is { } guard) {
            throw new HostRefusedException(
                ($"{entry.Name} is inside protected {guard.Name}: orihosts never changes a protected host's database. " +
                    $"{guard.Note}")
                    .TrimEnd());
        }

        string? wanted = entry.Settings?.Ef?.Guard?.Database;
        if (string.IsNullOrWhiteSpace(wanted)) {
            throw new HostRefusedException(
                $"{name} names no database it may change. " +
                $"Add \"ef\": {{ \"guard\": {{ \"database\": \"<name>\" }} }} to it in orihosts.json: " +
                "the update then runs only against that database.");
        }

        RepoEf ef = entry.Settings!.Ef!;
        if (ef.Guard!.RequireFile is { Length: > 0 } required) {
            string file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(entry.Settings.ConfigFile)!, required));
            if (!File.Exists(file)) {
                throw new HostRefusedException(
                    $"Not updated: {file} does not exist, and orihosts does not let an update create a database. " +
                    "Create the database yourself first, where it belongs.");
            }
        }

        List<string> arguments =
            ["ef", "dbcontext", "info", "--json", "--startup-project", entry.ProjectFile, "--project", entry.ProjectFile];
        if (ef.Context is { Length: > 0 } context) {
            arguments.AddRange(["--context", context]);
        }

        CommandResult result = _workspace.Runner.Run(_dotnet, arguments, entry.ProjectDir, TimeSpan.FromMinutes(5));
        if (!result.Succeeded) {
            string said = (result.Error.Length > 0 ? result.Error : result.Output).Trim();
            throw new HostRefusedException(
                "Not updated: 'dotnet ef dbcontext info' failed, so the database could not be checked. " +
                (said.Length > 0 ? said.Split('\n')[^1].Trim() : "Is dotnet-ef installed ('dotnet tool install --global dotnet-ef')?"));
        }

        string? actual = DatabaseName(result.Output);
        if (actual is null) {
            throw new HostRefusedException(
                "Not updated: 'dotnet ef dbcontext info' did not say which database the context uses, so it could not be checked.");
        }

        if (!string.Equals(actual, wanted, StringComparison.OrdinalIgnoreCase)) {
            throw new HostRefusedException(
                $"Not updated: {name}'s context points at database '{actual}', and orihosts.json allows only '{wanted}'.");
        }

        if (ef.Guard.Server is { Length: > 0 } server) {
            string? source = Value(result.Output, "dataSource");
            if (!string.Equals(source, server, StringComparison.OrdinalIgnoreCase)) {
                throw new HostRefusedException(
                    $"Not updated: {name}'s context points at server '{source ?? "(not reported)"}', " +
                    $"and orihosts.json allows only '{server}'.");
            }
        }
    }

    /// <summary>The database name from the JSON 'dotnet ef dbcontext info --json' prints, whatever else is around it.</summary>
    public static string? DatabaseName(string output) => Value(output, "databaseName");

    private static string? Value(string output, string key)
    {
        int start = output.IndexOf('{', StringComparison.Ordinal);
        int end = output.LastIndexOf('}');
        if (start < 0 || end <= start) {
            return null;
        }

        try {
            using var document = JsonDocument.Parse(output[start..(end + 1)]);
            foreach (JsonProperty property in document.RootElement.EnumerateObject()) {
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String) {
                    return property.Value.GetString() is { Length: > 0 } name ? name : null;
                }
            }
        }
        catch (JsonException) {
        }

        return null;
    }

    /// <summary>Runs the call with this console as its own. Returns dotnet ef's exit code.</summary>
    public int Run(EfInvocation invocation) =>
        _workspace.Runner.RunAttached(_dotnet, invocation.Arguments, invocation.WorkingDirectory);
}
