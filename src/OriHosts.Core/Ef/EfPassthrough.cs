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
                throw new HostNotFoundException(Usage);
        }

        RepoEf? ef = entry.Settings?.Ef;
        string folder = entry.Settings is { } settings ? Path.GetDirectoryName(settings.ConfigFile)! : entry.ProjectDir;
        List<string> arguments = ["ef", .. verb, .. rest, "--startup-project", entry.ProjectFile];
        if (ef?.MigrationsProject is { Length: > 0 } migrations) {
            arguments.AddRange(["--project", Path.GetFullPath(Path.Combine(folder, migrations))]);
        }
        else {
            arguments.AddRange(["--project", entry.ProjectFile]);
        }

        if (ef?.Context is { Length: > 0 } context) {
            arguments.AddRange(["--context", context]);
        }

        return new EfInvocation(arguments, entry.ProjectDir, touches);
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
    }

    /// <summary>The database name from the JSON 'dotnet ef dbcontext info --json' prints, whatever else is around it.</summary>
    public static string? DatabaseName(string output)
    {
        int start = output.IndexOf('{', StringComparison.Ordinal);
        int end = output.LastIndexOf('}');
        if (start < 0 || end <= start) {
            return null;
        }

        try {
            using var document = JsonDocument.Parse(output[start..(end + 1)]);
            foreach (JsonProperty property in document.RootElement.EnumerateObject()) {
                if (property.Name.Equals("databaseName", StringComparison.OrdinalIgnoreCase) &&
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
