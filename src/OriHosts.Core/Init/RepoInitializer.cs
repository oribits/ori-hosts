using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Io;
using OriHosts.Platform;
using OriHosts.Ports;
using OriHosts.Tools;

namespace OriHosts.Init;

/// <summary>What init proposes for a repository: the file, and what it could not decide for you.</summary>
public sealed record InitProposal(string File, string? Solution, RepoConfig Config, IReadOnlyList<string> Notes)
{
    /// <summary>The file's text: only what was decided, with nothing empty or default written out.</summary>
    public string ToJson(string? schema)
    {
        var hosts = new JsonObject();
        foreach ((string? key, RepoHost? host) in Config.Hosts) {
            var node = new JsonObject { ["project"] = host.Project };
            if (host.Health?.Type is { } type) {
                node["health"] = new JsonObject { ["type"] = type };
            }

            if (host.Ef?.Context is { } context) {
                node["ef"] = new JsonObject { ["context"] = context };
            }

            hosts[key] = node;
        }

        var root = new JsonObject();
        if (schema is not null) {
            root["$schema"] = schema;
        }

        root["version"] = RepoConfig.CurrentVersion;
        root["hosts"] = hosts;
        return root.ToJsonString(Indented) + Environment.NewLine;
    }

    private static readonly JsonSerializerOptions Indented = new() {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>
/// Reads a repository the way the .NET CLI sees it (the solution's projects, evaluated by MSBuild without building)
/// and proposes an orihosts.json. Reads only; never changes the repository.
/// </summary>
public sealed partial class RepoInitializer
{
    private const string Properties = "OutputType,IsTestProject,UsingMicrosoftNETSdkWeb";

    private readonly ICommandRunner _runner;
    private readonly string _dotnet;

    public RepoInitializer(ICommandRunner runner, string dotnet)
    {
        _runner = runner;
        _dotnet = dotnet;
    }

    [GeneratedRegex(@"class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*[\w.<>, ]*?\b\w*DbContext\b")]
    private static partial Regex DbContextClass();

    [GeneratedRegex(@"localhost:(\d{2,5})")]
    private static partial Regex LocalAddress();

    private sealed record Candidate(string File, bool Web, bool EfCore, CatalogEntry Entry)
    {
        public string Name => Entry.Project;
    }

    public InitProposal Propose(
        string directory,
        string? solution,
        UserConfig config,
        IReadOnlyList<Listener> listeners,
        IReadOnlyList<CatalogEntry> catalog)
    {
        directory = Path.GetFullPath(directory);
        solution = solution is null ? FindSolution(ref directory) : Path.GetFullPath(solution);
        if (solution is not null) {
            directory = Path.GetDirectoryName(solution)!;
        }

        var notes = new List<string>();
        List<string> projects = solution is null ? ProjectsUnder(directory, config) : ProjectsOf(solution);
        if (projects.Count == 0) {
            throw new ConfigException(solution is null ?
                $"No solution and no project under {directory}. Run init in a repository, or name one with --solution." :
                $"{solution} lists no project.");
        }

        // orihosts.json names only projects inside its own folder; one the solution reaches outside it is left out.
        foreach (string outside in projects.Where(p => !PathUtil.IsUnder(p, directory)).ToList()) {
            notes.Add($"{Relative(directory, outside)} is outside {directory}, so it was left out.");
            projects.Remove(outside);
        }

        var candidates = new List<Candidate>();
        int libraries = 0, tests = 0;
        var evaluated = new (string File, CommandResult Result)[projects.Count];
        Parallel.For(
            0,
            projects.Count,
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            i =>
                evaluated[i] = (
                    projects[i],
                    _runner.Run(
                        _dotnet,
                        ["msbuild", projects[i], "-nologo", $"-getProperty:{Properties}", "-getItem:PackageReference"],
                        Path.GetDirectoryName(projects[i]),
                        TimeSpan.FromMinutes(2))));

        foreach ((string? file, CommandResult? result) in evaluated) {
            if (!result.Succeeded || Evaluation.Parse(result.Output) is not { } evaluation) {
                notes.Add($"{Relative(directory, file)} could not be evaluated by MSBuild, so it was left out. 'dotnet build' says why.");
                continue;
            }

            if (evaluation.IsTest) {
                tests++;
            }
            else if (!evaluation.Runnable) {
                libraries++;
            }
            else {
                candidates.Add(new Candidate(file, evaluation.Web, evaluation.EfCore, ProjectReader.Read(file)));
            }
        }

        if (candidates.Count == 0) {
            throw new ConfigException($"Nothing to run under {directory}: {libraries} libraries and {tests} test projects, but no app.");
        }

        var repo = new RepoConfig();
        IReadOnlyList<string> keys = Keys([.. candidates.Select(c => c.Name)]);
        var needPorts = candidates.Where(c => c.Web && c.Entry.Ports.Count == 0).ToList();
        var blocks = new Queue<PortBlock>(PortAllocator.FindFree(
            config,
            listeners,
            [.. catalog, .. candidates.Select(c => c.Entry)],
            count: needPorts.Count));
        for (int i = 0; i < candidates.Count; i++) {
            Candidate candidate = candidates[i];
            string key = keys[i];
            var host = new RepoHost { Project = Relative(directory, candidate.File) };
            if (candidate.Entry.Ports.Count == 0) {
                if (!candidate.Web) {
                    host.Health = new RepoHealth { Type = RepoHealth.Process };   // a worker or a console app: nothing to request
                }
                else if (blocks.TryDequeue(out PortBlock? block)) {
                    notes.Add(
                        $"{key} is a web app with no address in its launch settings. " +
                        $"A free block on this machine: \"applicationUrl\": \"{block.ApplicationUrl}\".");
                }
            }

            if (candidate.EfCore) {
                List<string> contexts = DbContextsIn(candidate.Entry.ProjectDir, config);
                if (contexts.Count == 1) {
                    host.Ef = new RepoEf { Context = contexts[0] };
                }

                notes.Add(contexts.Count switch {
                    0 => $"{key} uses EF Core, but its DbContext is in another project: " +
                        $"add \"ef\": {{ \"context\": \"…\" }} to use 'orihosts ef {key}'.",
                    1 => $"{key} uses EF Core ({contexts[0]}). Add \"guard\": {{ \"database\": \"…\" }} under \"ef\" " +
                        $"to name the only database 'orihosts ef {key} update' may touch.",
                    _ => $"{key} has several DbContexts ({string.Join(", ", contexts)}): name one under \"ef\": {{ \"context\": \"…\" }}.",
                });
            }

            repo.Hosts[key] = host;
        }

        // A host whose settings mention another host's address probably needs it up first: say so, do not decide.
        for (int i = 0; i < candidates.Count; i++) {
            HashSet<int> mentioned = PortsMentionedIn(candidates[i].Entry.ProjectDir);
            for (int j = 0; j < candidates.Count; j++) {
                if (i != j && candidates[j].Entry.Ports.Any(mentioned.Contains)) {
                    notes.Add(
                        $"{keys[i]}'s appsettings mention {keys[j]}'s address: " +
                        $"if {keys[i]} needs it running first, add \"dependsOn\": [ \"{keys[j]}\" ] to {keys[i]}.");
                }
            }
        }

        if (libraries + tests > 0) {
            notes.Add($"Left out: {libraries} libraries and {tests} test projects.");
        }

        return new InitProposal(Path.Combine(directory, RepoConfig.FileName), solution, repo, notes);
    }

    /// <summary>The solution in the folder, or in the nearest folder above it inside the same repository.</summary>
    private static string? FindSolution(ref string directory)
    {
        string top = PathUtil.FindRepoRoot(directory);
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent) {
            string[] found = [.. Directory.GetFiles(current.FullName, "*.slnx"), .. Directory.GetFiles(current.FullName, "*.sln")];
            if (found.Length == 1) {
                directory = current.FullName;
                return found[0];
            }

            if (found.Length > 1) {
                throw new ConfigException(
                    $"{current.FullName} holds several solutions ({string.Join(", ", found.Select(Path.GetFileName))}): " +
                    "name one with --solution.");
            }

            if (PathUtil.SamePath(current.FullName, top)) {
                break;
            }
        }

        return null;
    }

    private List<string> ProjectsOf(string solution)
    {
        CommandResult result = _runner.Run(_dotnet, ["sln", solution, "list"], Path.GetDirectoryName(solution), TimeSpan.FromMinutes(1));
        if (!result.Succeeded) {
            throw new ConfigException(
                $"'dotnet sln {solution} list' failed: {(result.Error.Length > 0 ? result.Error : result.Output).Trim()}");
        }

        string folder = Path.GetDirectoryName(solution)!;
        return [.. result.Lines
            .Where(l => l.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
            .Select(l => Path.GetFullPath(Path.Combine(folder, l)))
            .Where(File.Exists)
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    private static List<string> ProjectsUnder(string directory, UserConfig config)
    {
        var found = new List<string>();
        new DirectoryWalker(config.SkipDirs, []).Walk(
            [directory],
            folder => {
                found.AddRange(ProjectReader.ProjectFilesIn(folder));
                return true;
            });
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    private static List<string> DbContextsIn(string projectDir, UserConfig config)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        new DirectoryWalker(config.SkipDirs, []).Walk(
            [projectDir],
            folder => {
                foreach (string file in Directory.GetFiles(folder, "*.cs")) {
                    foreach (Match match in DbContextClass().Matches(File.ReadAllText(file))) {
                        found.Add(match.Groups[1].Value);
                    }
                }

                return true;
            });
        return [.. found];
    }

    private static HashSet<int> PortsMentionedIn(string projectDir)
    {
        var ports = new HashSet<int>();
        foreach (string file in Directory.GetFiles(projectDir, "appsettings*.json")) {
            foreach (Match match in LocalAddress().Matches(File.ReadAllText(file))) {
                ports.Add(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return ports;
    }

    private static string Relative(string directory, string file) =>
        Path.GetRelativePath(directory, file).Replace('\\', '/');

    /// <summary>
    /// Short names from project names: the last part when that tells them apart (Shop.Api, Shop.Web → api, web);
    /// otherwise the name without what they all start with.
    /// </summary>
    public static IReadOnlyList<string> Keys(IReadOnlyList<string> projects)
    {
        var parts = projects
            .Select(p => p.Split('.', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } split ? split : ["host"])
            .ToList();
        if (parts.Select(p => p[^1]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parts.Count) {
            return [.. parts.Select(p => Clean(p[^1]))];
        }

        int shared = 0;
        while (parts.All(p => p.Length > shared + 1) &&
            parts.All(p => string.Equals(p[shared], parts[0][shared], StringComparison.OrdinalIgnoreCase))) {
            shared++;
        }

        var keys = new List<string>();
        foreach (string[]? p in parts) {
            string key = Clean(string.Join('.', p.Skip(shared)));
            string unique = key;
            for (int n = 2; keys.Contains(unique); n++) {
                unique = $"{key}{n}";
            }

            keys.Add(unique);
        }

        return keys;
    }

    private static string Clean(string name)
    {
        string key = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9._-]", "-").TrimStart('.', '-', '_');
        return key.Length == 0 ? "host" : key;
    }

    private sealed record Evaluation(bool Runnable, bool IsTest, bool Web, bool EfCore)
    {
        /// <summary>Reads the JSON 'dotnet msbuild -getProperty -getItem' prints; null when it is something else.</summary>
        public static Evaluation? Parse(string output)
        {
            int start = output.IndexOf('{', StringComparison.Ordinal);
            if (start < 0) {
                return null;
            }

            try {
                using var document = JsonDocument.Parse(output[start..]);
                JsonElement root = document.RootElement;
                string Property(string name) =>
                    root.TryGetProperty("Properties", out JsonElement properties) &&
                    properties.TryGetProperty(name, out JsonElement value) ?
                        value.GetString() ?? "" :
                        "";

                var packages = new List<string>();
                if (root.TryGetProperty("Items", out JsonElement items) &&
                    items.TryGetProperty("PackageReference", out JsonElement references)) {
                    packages.AddRange(references.EnumerateArray()
                        .Select(r => r.TryGetProperty("Identity", out JsonElement id) ? id.GetString() ?? "" : ""));
                }

                bool Has(string prefix) => packages.Any(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                string output_ = Property("OutputType");
                return new Evaluation(
                    Runnable: output_.Equals("Exe", StringComparison.OrdinalIgnoreCase) ||
                        output_.Equals("WinExe", StringComparison.OrdinalIgnoreCase),
                    IsTest: Property("IsTestProject").Equals("true", StringComparison.OrdinalIgnoreCase) ||
                        Has("Microsoft.NET.Test.Sdk") ||
                        Has("xunit") ||
                        Has("NUnit") ||
                        Has("MSTest"),
                    Web: Property("UsingMicrosoftNETSdkWeb").Equals("true", StringComparison.OrdinalIgnoreCase),
                    EfCore: Has("Microsoft.EntityFrameworkCore") || Has("Npgsql.EntityFrameworkCore") || Has("Pomelo.EntityFrameworkCore"));
            }
            catch (JsonException) {
                return null;
            }
        }
    }
}
