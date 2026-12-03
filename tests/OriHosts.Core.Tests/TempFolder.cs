namespace OriHosts.Core.Tests;

/// <summary>A folder that exists for one test. Every file a test writes goes in one of these.</summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "orihosts-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathTo(params string[] parts) => Path.Combine([Root, .. parts]);

    public string Write(string relativePath, string content)
    {
        string file = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    public string CreateFolder(string relativePath)
    {
        string folder = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A project folder with a project file and one launch profile per given address list.</summary>
    public string WriteProject(string relativeFolder, string project, params string[] applicationUrls)
    {
        IEnumerable<string> profiles = applicationUrls.Select((url, i) =>
            $$"""
            "profile{{i + 1}}": { "commandName": "Project", "applicationUrl": "{{url}}", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } }
            """);
        Write(
            Path.Combine(relativeFolder, "Properties", "launchSettings.json"),
            $$"""
            {
              // comments are allowed here
              "profiles": {
                "IIS Express": { "commandName": "IISExpress" },
                {{string.Join(",\n", profiles)}}
              }
            }
            """);
        return Write(
            Path.Combine(relativeFolder, project + ".csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
    }

    public void Dispose()
    {
        try {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) {
        }
        catch (UnauthorizedAccessException) {
        }
    }
}
