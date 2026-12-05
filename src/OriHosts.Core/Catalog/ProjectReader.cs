using System.Text.Json;
using System.Text.RegularExpressions;
using OriHosts.Discovery;
using OriHosts.Io;
using OriHosts.Net;

namespace OriHosts.Catalog;

/// <summary>Reads what the catalog needs from a project file and its launch settings, without building anything.</summary>
public static partial class ProjectReader
{
    public static readonly string LaunchSettingsRelativePath = Path.Combine("Properties", "launchSettings.json");

    private static readonly JsonDocumentOptions JsonOptions = new() {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [GeneratedRegex(@"<TargetFrameworks?>\s*([^<]+?)\s*<")]
    private static partial Regex TargetFramework();

    public static CatalogEntry Read(string projectFile)
    {
        string file = Path.GetFullPath(projectFile);
        string dir = Path.GetDirectoryName(file)!;
        string repo = PathUtil.FindRepoRoot(dir);
        string repoName = Path.GetFileName(repo);
        string? tree = null;
        if (WorktreeLocation.TryParse(file, out string mainRepo, out string treeName, out _)) {
            // A worktree copy belongs to its tree, and goes by the main checkout's name.
            tree = treeName;
            repo = PathUtil.Normalize(WorktreeLocation.Root(mainRepo, treeName));
            repoName = Path.GetFileName(PathUtil.Normalize(mainRepo));
        }

        IReadOnlyList<LaunchProfile> profiles = ReadProfiles(Path.Combine(dir, LaunchSettingsRelativePath));
        return new CatalogEntry {
            Project = Path.GetFileNameWithoutExtension(file),
            ProjectFile = file,
            ProjectDir = dir,
            Repo = repo,
            RepoName = repoName,
            Worktree = tree,
            Framework = ReadFramework(file, dir, repo),
            Profiles = profiles,
            Ports = UrlPorts.PortsOf(profiles.SelectMany(p => p.Urls)),
        };
    }

    /// <summary>The project files in a folder, in name order.</summary>
    public static IReadOnlyList<string> ProjectFilesIn(string directory) =>
        [.. Directory.GetFiles(directory, "*.csproj")
            .Concat(Directory.GetFiles(directory, "*.fsproj"))
            .Concat(Directory.GetFiles(directory, "*.vbproj"))
            .Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The profiles that run the project (commandName "Project"); other kinds such as IIS Express are left out.</summary>
    public static IReadOnlyList<LaunchProfile> ReadProfiles(string launchSettingsFile)
    {
        if (!File.Exists(launchSettingsFile)) {
            return [];
        }

        try {
            using var document = JsonDocument.Parse(File.ReadAllText(launchSettingsFile), JsonOptions);
            if (!document.RootElement.TryGetProperty("profiles", out JsonElement profiles) || profiles.ValueKind != JsonValueKind.Object) {
                return [];
            }

            var result = new List<LaunchProfile>();
            foreach (JsonProperty profile in profiles.EnumerateObject()) {
                JsonElement value = profile.Value;
                if (value.ValueKind != JsonValueKind.Object ||
                    Text(value, "commandName") != "Project") {
                    continue;
                }

                IReadOnlyList<string> urls = UrlPorts.Split(Text(value, "applicationUrl"));
                string? environment = null;
                if (value.TryGetProperty("environmentVariables", out JsonElement variables) &&
                    variables.ValueKind == JsonValueKind.Object) {
                    environment = Text(variables, "ASPNETCORE_ENVIRONMENT") ?? Text(variables, "DOTNET_ENVIRONMENT");
                }

                result.Add(new LaunchProfile(profile.Name, urls, environment));
            }

            return result;
        }
        catch (JsonException) {
            return [];
        }
        catch (IOException) {
            return [];
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string ReadFramework(string projectFile, string projectDir, string repo)
    {
        string framework = Match(projectFile);
        string? dir = projectDir;
        while (framework.Length == 0 && dir is not null && PathUtil.IsSameOrUnder(dir, repo)) {
            framework = Match(Path.Combine(dir, "Directory.Build.props"));
            dir = Path.GetDirectoryName(dir);
        }

        return framework;
    }

    private static string Match(string file)
    {
        try {
            return File.Exists(file) ? TargetFramework().Match(File.ReadAllText(file)).Groups[1].Value : "";
        }
        catch (IOException) {
            return "";
        }
    }
}
